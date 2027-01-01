using System.Security.Authentication;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public enum DiagnosticKind
{
    ChunkRetry,
    RateLimited,
    Http11Fallback,
    SingleStreamFallback,
    HttpsDowngrade,
    HtmlContentDetected,
    ChunkFailed,
    FatalHttp,
    TlsError,
    StallTimeout,
    DiskOrPermission,
    HedgedRaceWon,
    StragglerEvicted,
    StrategyChanged,
    Other
}

public sealed record DiagnosticEvent(
    DateTimeOffset Time,
    DiagnosticSeverity Severity,
    DiagnosticKind Kind,
    string Message,
    Exception? Exception = null,
    int? HttpStatusCode = null,
    int? ChunkIndex = null);

public sealed record ChunkResponseInfo(
    int ChunkIndex,
    int StatusCode,
    string? ContentRange,
    Version Version);

public sealed record TlsConnectionInfo(
    bool IsTls,
    SslProtocols Protocol,
    string? CipherSuiteName);

public sealed record DownloadTelemetrySnapshot(
    double RttMs,
    double JitterMs,
    long NewConnections,
    long TotalRequests,
    double ConnectionReuseRate,
    string? RemoteIp,
    string? ServerOrCdnHint,
    string RouteLabel,
    int Retry429Count,
    int Retry503Count,
    int RetryTimeoutCount,
    int RetryResetCount,
    int RetryOtherCount,
    int TotalRetryCount,
    double DiskWriteLatencyMs,
    string? IntegrityBadge,
    string? ServerLocation = null);

public sealed class DownloadDiagnostics
{
    private const double RttEmaAlpha = 0.2;
    private const double JitterEmaAlpha = 0.2;
    private const double DiskLatencyEmaAlpha = 0.15;

    private readonly object _lock = new();
    private readonly object _netTelemetryLock = new();
    private readonly object _diskTelemetryLock = new();
    private readonly List<DiagnosticEvent> _events = [];
    private int _warningCount;
    private int _errorCount;
    private int _lastHttpStatusCode = -1;
    private Version? _lastHttpVersion;
    private TlsConnectionInfo? _lastTlsInfo;

    private bool _hasRttSample;
    private double _rttEmaMs;
    private double _jitterEmaMs;
    private bool _hasReusedHeaderLatencySample;
    private double _reusedHeaderLatencyEmaMs;
    private long _newConnections;
    private long _totalRequests;
    private string? _remoteIp;
    private string? _serverOrCdnHint;
    private string _routeLabel = "Direct";

    private int _retry429Count;
    private int _retry503Count;
    private int _retryTimeoutCount;
    private int _retryResetCount;
    private int _retryOtherCount;

    private bool _hasDiskLatencySample;
    private double _diskWriteLatencyEmaMs;
    private string? _integrityBadge;
    private string? _serverLocation;

    public int WarningCount => Volatile.Read(ref _warningCount);
    public int ErrorCount => Volatile.Read(ref _errorCount);
    public int? LastHttpStatusCode
    {
        get
        {
            int code = Volatile.Read(ref _lastHttpStatusCode);
            return code >= 0 ? code : null;
        }
    }

    public Version? LastHttpVersion => Volatile.Read(ref _lastHttpVersion);
    public TlsConnectionInfo? LastTlsInfo => Volatile.Read(ref _lastTlsInfo);
    public long NewConnections => Interlocked.Read(ref _newConnections);
    public bool IsViaProxy => string.Equals(Volatile.Read(ref _routeLabel), "Proxy", StringComparison.OrdinalIgnoreCase);

    public double ReusedHeaderLatencyMs
    {
        get
        {
            lock (_netTelemetryLock)
            {
                return _hasReusedHeaderLatencySample ? _reusedHeaderLatencyEmaMs : 0.0;
            }
        }
    }

    public event EventHandler<DiagnosticEvent>? Raised;
    public event EventHandler<ChunkResponseInfo>? ChunkFirstResponse;

    public IReadOnlyList<DiagnosticEvent> Snapshot()
    {
        lock (_lock)
        {
            return [.. _events];
        }
    }

    public void Report(
        DiagnosticSeverity severity,
        DiagnosticKind kind,
        string message,
        Exception? ex = null,
        int? httpStatusCode = null,
        int? chunkIndex = null)
    {
        if (severity == DiagnosticSeverity.Warning)
        {
            Interlocked.Increment(ref _warningCount);
        }
        else if (severity == DiagnosticSeverity.Error)
        {
            Interlocked.Increment(ref _errorCount);
        }

        if (httpStatusCode.HasValue)
        {
            ObserveStatus(httpStatusCode.Value);
        }

        if (kind is DiagnosticKind.ChunkRetry or DiagnosticKind.RateLimited or DiagnosticKind.Http11Fallback)
        {
            CategorizeRetry(kind, ex, httpStatusCode);
        }

        var diagnosticEvent = new DiagnosticEvent(
            DateTimeOffset.Now,
            severity,
            kind,
            message,
            ex,
            httpStatusCode,
            chunkIndex);

        lock (_lock)
        {
            _events.Add(diagnosticEvent);
        }

        Raised?.Invoke(this, diagnosticEvent);
    }

    public void ObserveStatus(int statusCode)
    {
        Interlocked.Exchange(ref _lastHttpStatusCode, statusCode);
    }

    public void ObserveResponse(int statusCode, Version? httpVersion)
    {
        Interlocked.Exchange(ref _lastHttpStatusCode, statusCode);
        if (httpVersion != null)
        {
            Volatile.Write(ref _lastHttpVersion, httpVersion);
        }
    }

    public void ObserveTls(SslProtocols protocol, string? cipherSuiteName)
    {
        Volatile.Write(ref _lastTlsInfo, new TlsConnectionInfo(true, protocol, cipherSuiteName));
    }

    public void ObservePlaintext()
    {
        Volatile.Write(ref _lastTlsInfo, new TlsConnectionInfo(false, SslProtocols.None, null));
    }

    public void ReportChunkFirstResponse(int chunkIndex, int statusCode, string? contentRange, Version version)
    {
        var info = new ChunkResponseInfo(chunkIndex, statusCode, contentRange, version);
        ChunkFirstResponse?.Invoke(this, info);
    }

    public void ObserveNewConnection()
    {
        Interlocked.Increment(ref _newConnections);
    }

    public void ObserveConnectLatency(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0)
        {
            return;
        }

        Interlocked.Increment(ref _newConnections);

        lock (_netTelemetryLock)
        {
            if (!_hasRttSample)
            {
                _rttEmaMs = ms;
                _jitterEmaMs = 0.0;
                _hasRttSample = true;
            }
            else
            {
                double deviation = Math.Abs(ms - _rttEmaMs);
                _rttEmaMs = RttEmaAlpha * ms + (1.0 - RttEmaAlpha) * _rttEmaMs;
                _jitterEmaMs = JitterEmaAlpha * deviation + (1.0 - JitterEmaAlpha) * _jitterEmaMs;
            }
        }
    }

    public void ObserveRequestDispatched()
    {
        Interlocked.Increment(ref _totalRequests);
    }

    public void ObserveReusedHeaderLatency(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0)
        {
            return;
        }

        lock (_netTelemetryLock)
        {
            if (!_hasReusedHeaderLatencySample)
            {
                _reusedHeaderLatencyEmaMs = ms;
                _hasReusedHeaderLatencySample = true;
            }
            else
            {
                _reusedHeaderLatencyEmaMs = RttEmaAlpha * ms + (1.0 - RttEmaAlpha) * _reusedHeaderLatencyEmaMs;
            }
        }
    }

    public void ObserveRemoteEndpoint(string? ip, string? serverOrCdnHint, bool viaProxy)
    {
        if (viaProxy)
        {
            Volatile.Write(ref _remoteIp, null);
        }
        else if (!string.IsNullOrWhiteSpace(ip))
        {
            Volatile.Write(ref _remoteIp, ip.Trim());
        }

        if (!string.IsNullOrWhiteSpace(serverOrCdnHint))
        {
            Volatile.Write(ref _serverOrCdnHint, serverOrCdnHint.Trim());
        }

        Volatile.Write(ref _routeLabel, viaProxy ? "Proxy" : "Direct");
    }

    public void ObserveServerHint(string? serverOrCdnHint)
    {
        if (!string.IsNullOrWhiteSpace(serverOrCdnHint))
        {
            Volatile.Write(ref _serverOrCdnHint, serverOrCdnHint.Trim());
        }
    }

    public void ObserveDiskWriteLatency(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0)
        {
            return;
        }

        lock (_diskTelemetryLock)
        {
            if (!_hasDiskLatencySample)
            {
                _diskWriteLatencyEmaMs = ms;
                _hasDiskLatencySample = true;
            }
            else
            {
                _diskWriteLatencyEmaMs = DiskLatencyEmaAlpha * ms + (1.0 - DiskLatencyEmaAlpha) * _diskWriteLatencyEmaMs;
            }
        }
    }

    public void ObserveIntegrityBadge(string? badge)
    {
        Volatile.Write(ref _integrityBadge, string.IsNullOrWhiteSpace(badge) ? null : badge.Trim());
    }

    public void ObserveServerLocation(string? location)
    {
        if (!string.IsNullOrWhiteSpace(location))
        {
            Volatile.Write(ref _serverLocation, location.Trim());
        }
    }

    public DownloadTelemetrySnapshot GetTelemetrySnapshot()
    {
        double rttMs;
        double jitterMs;
        lock (_netTelemetryLock)
        {
            if (_hasRttSample)
            {
                rttMs = _rttEmaMs;
                jitterMs = _jitterEmaMs;
            }
            else if (_hasReusedHeaderLatencySample)
            {
                rttMs = _reusedHeaderLatencyEmaMs;
                jitterMs = 0.0;
            }
            else
            {
                rttMs = 0.0;
                jitterMs = 0.0;
            }
        }

        double diskWriteLatencyMs;
        lock (_diskTelemetryLock)
        {
            diskWriteLatencyMs = _hasDiskLatencySample ? _diskWriteLatencyEmaMs : 0.0;
        }

        long newConnections = Interlocked.Read(ref _newConnections);
        long totalRequests = Interlocked.Read(ref _totalRequests);
        double reuseRate = totalRequests > 0
            ? Math.Clamp((double)Math.Max(0L, totalRequests - newConnections) / totalRequests * 100.0, 0.0, 100.0)
            : 0.0;

        int retry429 = Volatile.Read(ref _retry429Count);
        int retry503 = Volatile.Read(ref _retry503Count);
        int retryTimeout = Volatile.Read(ref _retryTimeoutCount);
        int retryReset = Volatile.Read(ref _retryResetCount);
        int retryOther = Volatile.Read(ref _retryOtherCount);
        int totalRetries = retry429 + retry503 + retryTimeout + retryReset + retryOther;

        return new DownloadTelemetrySnapshot(
            RttMs: rttMs,
            JitterMs: jitterMs,
            NewConnections: newConnections,
            TotalRequests: totalRequests,
            ConnectionReuseRate: reuseRate,
            RemoteIp: Volatile.Read(ref _remoteIp),
            ServerOrCdnHint: Volatile.Read(ref _serverOrCdnHint),
            RouteLabel: Volatile.Read(ref _routeLabel),
            Retry429Count: retry429,
            Retry503Count: retry503,
            RetryTimeoutCount: retryTimeout,
            RetryResetCount: retryReset,
            RetryOtherCount: retryOther,
            TotalRetryCount: totalRetries,
            DiskWriteLatencyMs: diskWriteLatencyMs,
            IntegrityBadge: Volatile.Read(ref _integrityBadge),
            ServerLocation: Volatile.Read(ref _serverLocation));
    }

    private void CategorizeRetry(DiagnosticKind kind, Exception? ex, int? httpStatusCode)
    {
        if (httpStatusCode == 429 ||
            kind == DiagnosticKind.RateLimited ||
            ex is RateLimitedException ||
            (ex != null && RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex)))
        {
            Interlocked.Increment(ref _retry429Count);
            return;
        }

        if (httpStatusCode == 503)
        {
            Interlocked.Increment(ref _retry503Count);
            return;
        }

        if (ex is TimeoutException || httpStatusCode is 408 or 504)
        {
            Interlocked.Increment(ref _retryTimeoutCount);
            return;
        }

        if (ex != null && RetryPolicyHelper.IsConnectionResetOrAbort(ex))
        {
            Interlocked.Increment(ref _retryResetCount);
            return;
        }

        Interlocked.Increment(ref _retryOtherCount);
    }

    public void Reset()
    {
        lock (_lock)
        {
            _events.Clear();
        }

        lock (_netTelemetryLock)
        {
            _hasRttSample = false;
            _rttEmaMs = 0.0;
            _jitterEmaMs = 0.0;
            _hasReusedHeaderLatencySample = false;
            _reusedHeaderLatencyEmaMs = 0.0;
        }

        lock (_diskTelemetryLock)
        {
            _hasDiskLatencySample = false;
            _diskWriteLatencyEmaMs = 0.0;
        }

        Interlocked.Exchange(ref _warningCount, 0);
        Interlocked.Exchange(ref _errorCount, 0);
        Interlocked.Exchange(ref _lastHttpStatusCode, -1);
        Volatile.Write(ref _lastHttpVersion, null);
        Volatile.Write(ref _lastTlsInfo, null);

        Interlocked.Exchange(ref _newConnections, 0);
        Interlocked.Exchange(ref _totalRequests, 0);
        Volatile.Write(ref _remoteIp, null);
        Volatile.Write(ref _serverOrCdnHint, null);
        Volatile.Write(ref _routeLabel, "Direct");

        Interlocked.Exchange(ref _retry429Count, 0);
        Interlocked.Exchange(ref _retry503Count, 0);
        Interlocked.Exchange(ref _retryTimeoutCount, 0);
        Interlocked.Exchange(ref _retryResetCount, 0);
        Interlocked.Exchange(ref _retryOtherCount, 0);
        Volatile.Write(ref _integrityBadge, null);
        Volatile.Write(ref _serverLocation, null);
    }
}
