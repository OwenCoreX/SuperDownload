using System.Security.Authentication;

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
    ChunkFailed,
    FatalHttp,
    TlsError,
    StallTimeout,
    DiskOrPermission,
    HedgedRaceWon,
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

public sealed class DownloadDiagnostics
{
    private readonly object _lock = new();
    private readonly List<DiagnosticEvent> _events = [];
    private int _warningCount;
    private int _errorCount;
    private int _lastHttpStatusCode = -1;
    private Version? _lastHttpVersion;
    private TlsConnectionInfo? _lastTlsInfo;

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

    public void Reset()
    {
        lock (_lock)
        {
            _events.Clear();
        }

        Interlocked.Exchange(ref _warningCount, 0);
        Interlocked.Exchange(ref _errorCount, 0);
        Interlocked.Exchange(ref _lastHttpStatusCode, -1);
        Volatile.Write(ref _lastHttpVersion, null);
        Volatile.Write(ref _lastTlsInfo, null);
    }
}
