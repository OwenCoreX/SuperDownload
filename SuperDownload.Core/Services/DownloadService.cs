using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Requests;

namespace SuperDownload.Core.Services
{
    /// <summary>
    /// Default implementation of <see cref="IDownloadService"/> orchestrating HTTP probing, chunking, scheduling, and lifecycle events.
    /// <see cref="IDownloadService"/> 的默认实现，统一编排 HTTP 探测、动态分块、调度执行与生命周期事件。
    /// </summary>
    public sealed class DownloadService : IDownloadService
    {
        private readonly HttpClient _httpClient;
        private readonly HttpClient _probeHttpClient;
        private readonly bool _ownsHttpClient;
        private readonly DownloadOption _option;
        private readonly IDynamicChunkingStrategy _chunkingStrategy;
        private readonly DownloadDiagnostics _diagnostics;
        private readonly WorkerPoolScheduler _scheduler;
        private readonly DownloadEngine _engine;
        private readonly ILogger<DownloadService> _logger;
        private bool _isDisposed;

        public DownloadTask? CurrentTask => _engine.CurrentTask;
        public DownloadState State => _engine.CurrentTask?.State ?? DownloadState.Idle;
        public int TotalWorkers => _engine.TotalWorkers;
        public int ActiveWorkers => _engine.ActiveWorkers;
        public DownloadDiagnostics Diagnostics => _diagnostics;
        public long CurrentSpeedLimitBytesPerSecond => _scheduler.CurrentSpeedLimitBytesPerSecond;

        public void SetSpeedLimit(long maxBytesPerSecond)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            _scheduler.SetSpeedLimit(maxBytesPerSecond);
        }

        public event EventHandler<DownloadStateChangedEventArgs>? StateChanged
        {
            add => _engine.StateChanged += value;
            remove => _engine.StateChanged -= value;
        }

        public event EventHandler<DownloadReport>? ProgressChanged
        {
            add => _engine.ProgressChanged += value;
            remove => _engine.ProgressChanged -= value;
        }

        public event EventHandler<WorkStealEventArgs>? WorkStolen
        {
            add => _engine.WorkStolen += value;
            remove => _engine.WorkStolen -= value;
        }

        public event EventHandler<HedgedRequestEventArgs>? HedgedRequestWon
        {
            add => _engine.HedgedRequestWon += value;
            remove => _engine.HedgedRequestWon -= value;
        }

        public DownloadService(
            DownloadOption? option = null,
            HttpClient? httpClient = null,
            IDynamicChunkingStrategy? chunkingStrategy = null,
            ILoggerFactory? loggerFactory = null)
        {
            var effectiveOption = NormalizeOption(option ?? new DownloadOption());
            _option = effectiveOption;
            var effectiveLoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

            _logger = effectiveLoggerFactory.CreateLogger<DownloadService>();
            _diagnostics = new DownloadDiagnostics();

            Action<string?, string?, double>? slowIpReporter = null;
            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = CreateHttpClient(effectiveOption, allowAutoRedirect: true, _logger, _diagnostics, out slowIpReporter);
                _ownsHttpClient = true;
            }

            // Dedicated HttpClient with AllowAutoRedirect = false for manual redirect tracing during probes.
            // 专用于探测阶段的 HttpClient（禁用自动重定向，以便手动追踪每一跳重定向与完整请求/响应头）。
            _probeHttpClient = CreateHttpClient(effectiveOption, allowAutoRedirect: false, _logger, _diagnostics, out _);

            _chunkingStrategy = chunkingStrategy ?? new AdaptiveMicroChunkingStrategy(
                effectiveOption.MinChunkSize,
                Math.Max(effectiveOption.MinChunkSize, effectiveOption.MaxChunkSize));
            _scheduler = new WorkerPoolScheduler(
                _httpClient,
                effectiveOption,
                effectiveLoggerFactory.CreateLogger<WorkerPoolScheduler>(),
                _diagnostics,
                slowIpReporter);
            _engine = new DownloadEngine(
                _scheduler,
                effectiveLoggerFactory.CreateLogger<DownloadEngine>(),
                effectiveOption,
                _diagnostics);
        }

        public async Task<HttpHeadRequestItem> ProbeAsync(
            string url,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            ArgumentException.ThrowIfNullOrWhiteSpace(url);

            _logger.LogInformation("Probing remote metadata for {Url}.", url);

            var headRequest = new HttpHeadRequest(_probeHttpClient, _option.HeaderTimeout, _option.MaxAutomaticRedirections);
            HttpHeadRequestItem headItem = await headRequest.GetHeadAsync(url, cancellationToken).ConfigureAwait(false);

            if (headItem.HasHttpsToHttpDowngrade)
            {
                _diagnostics.Report(
                    DiagnosticSeverity.Warning,
                    DiagnosticKind.HttpsDowngrade,
                    $"Redirect chain downgraded from HTTPS to HTTP while probing {url}.");
            }

            if (headItem.IsSuccess)
            {
                string effectiveUrl = !string.IsNullOrWhiteSpace(headItem.FinalUrl) ? headItem.FinalUrl : url;
                ExpectedHashInfo? detectedHash = ExpectedHashExtractor.TryExtractFromHeaders(headItem)
                    ?? ExpectedHashExtractor.TryExtractFromUrl(effectiveUrl);

                if (detectedHash == null && !string.Equals(effectiveUrl, url, StringComparison.Ordinal))
                {
                    detectedHash = ExpectedHashExtractor.TryExtractFromUrl(url);
                }

                if (detectedHash == null && _option.AutoProbeCompanionHash)
                {
                    detectedHash = await ExpectedHashExtractor.TryProbeCompanionHashAsync(
                        _probeHttpClient,
                        effectiveUrl,
                        headItem.FileName,
                        cancellationToken).ConfigureAwait(false);
                }

                headItem.DetectedExpectedHash = detectedHash;

                // Automatically discover equivalent mirrors via RFC 6249 Link headers & companion .meta4/.metalink files.
                // 通过 RFC 6249 Link 响应头与伴随 .meta4/.metalink 文件自动发现并校验等价镜像源。
                if (_option.AutoProbeMetalinkMirrors && headItem.SupportsRange && headItem.ContentLength is > 0)
                {
                    var discoveredMirrors = new List<string>();
                    var seenMirrors = new HashSet<string>(StringComparer.Ordinal) { effectiveUrl };

                    foreach (string headerMirror in MetalinkMirrorExtractor.ExtractFromHeaders(headItem))
                    {
                        if (seenMirrors.Add(headerMirror))
                        {
                            discoveredMirrors.Add(headerMirror);
                        }
                    }

                    var metalinkResult = await MetalinkMirrorExtractor.TryProbeCompanionMetalinkAsync(
                        _probeHttpClient,
                        effectiveUrl,
                        headItem.FileName,
                        cancellationToken).ConfigureAwait(false);

                    foreach (string xmlMirror in metalinkResult.MirrorUrls)
                    {
                        if (seenMirrors.Add(xmlMirror))
                        {
                            discoveredMirrors.Add(xmlMirror);
                        }
                    }

                    if (headItem.DetectedExpectedHash == null && metalinkResult.ExpectedHash != null)
                    {
                        headItem.DetectedExpectedHash = metalinkResult.ExpectedHash;
                    }

                    if (discoveredMirrors.Count > 0)
                    {
                        var topCandidates = discoveredMirrors.Take(8).ToList();
                        var probeResults = await ProbeMirrorsAsync(topCandidates, headItem, cancellationToken).ConfigureAwait(false);
                        var verifiedMirrors = probeResults
                            .Where(r => r.IsCompatible && !string.Equals(r.Url, effectiveUrl, StringComparison.Ordinal))
                            .OrderBy(r => r.LatencyMs ?? double.MaxValue)
                            .Select(r => r.Url)
                            .Distinct(StringComparer.Ordinal)
                            .ToList();

                        if (verifiedMirrors.Count > 0)
                        {
                            headItem.DetectedMirrorUrls = verifiedMirrors;
                            _logger.LogInformation(
                                "Metalink discovery verified {Count} compatible mirror(s) for {Url}.",
                                verifiedMirrors.Count,
                                effectiveUrl);
                        }
                    }
                }

                // Resolve physical server location for the confirmation screen (strictly bounded by ServerGeoLookupTimeoutMs).
                // 为下载确认页异步探测服务器物理位置（严格受 ServerGeoLookupTimeoutMs 超时约束，绝不卡死）。
                var probeTelemetry = _diagnostics.GetTelemetrySnapshot();
                headItem.RemoteIp = probeTelemetry.RemoteIp;
                if (_option.EnableServerGeoLookup)
                {
                    bool viaProxy = string.Equals(probeTelemetry.RouteLabel, "Proxy", StringComparison.OrdinalIgnoreCase);
                    string? targetHost = Uri.TryCreate(effectiveUrl, UriKind.Absolute, out Uri? effUri) ? effUri.Host : null;
                    string? location = await ServerGeoLocator.LookupHostAsync(
                        targetHost,
                        probeTelemetry.RemoteIp,
                        viaProxy,
                        _option.ServerGeoLookupTimeoutMs,
                        cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(location))
                    {
                        headItem.ServerLocation = location;
                        _diagnostics.ObserveServerLocation(location);
                    }
                }
            }

            return headItem;
        }

        public async Task<IReadOnlyList<MirrorProbeResult>> ProbeMirrorsAsync(
            IReadOnlyList<string> mirrorUrls,
            HttpHeadRequestItem primaryProbe,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            ArgumentNullException.ThrowIfNull(primaryProbe);

            if (mirrorUrls is null || mirrorUrls.Count == 0)
            {
                return [];
            }

            var tasks = new List<Task<MirrorProbeResult>>(mirrorUrls.Count);
            foreach (string rawUrl in mirrorUrls)
            {
                if (string.IsNullOrWhiteSpace(rawUrl))
                {
                    continue;
                }

                string mirrorUrl = rawUrl.Trim();
                tasks.Add(ProbeSingleMirrorAsync(mirrorUrl, primaryProbe, cancellationToken));
            }

            if (tasks.Count == 0)
            {
                return [];
            }

            return await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private async Task<MirrorProbeResult> ProbeSingleMirrorAsync(
            string mirrorUrl,
            HttpHeadRequestItem primaryProbe,
            CancellationToken cancellationToken)
        {
            try
            {
                var headRequest = new HttpHeadRequest(_probeHttpClient, _option.HeaderTimeout, _option.MaxAutomaticRedirections);
                long probeStart = Stopwatch.GetTimestamp();
                HttpHeadRequestItem probe = await headRequest.GetHeadAsync(mirrorUrl, cancellationToken).ConfigureAwait(false);
                double latencyMs = Stopwatch.GetElapsedTime(probeStart).TotalMilliseconds;

                string resolvedUrl = !string.IsNullOrWhiteSpace(probe.FinalUrl) ? probe.FinalUrl : mirrorUrl;

                if (!probe.IsSuccess)
                {
                    string reason = !string.IsNullOrWhiteSpace(probe.ErrorMessage)
                        ? probe.ErrorMessage
                        : $"HTTP {(int)probe.HttpStatusCode} {probe.HttpStatusCode}";
                    return new MirrorProbeResult(mirrorUrl, false, probe.ContentLength, probe.SupportsRange, reason, latencyMs);
                }

                if (!probe.SupportsRange)
                {
                    return new MirrorProbeResult(
                        resolvedUrl,
                        false,
                        probe.ContentLength,
                        false,
                        "Mirror server does not support Range requests.",
                        latencyMs);
                }

                if (primaryProbe.ContentLength is long primaryLength and > 0 &&
                    probe.ContentLength != primaryLength)
                {
                    return new MirrorProbeResult(
                        resolvedUrl,
                        false,
                        probe.ContentLength,
                        probe.SupportsRange,
                        $"Content-Length mismatch (mirror: {probe.ContentLength?.ToString() ?? "unknown"}, primary: {primaryLength}).",
                        latencyMs);
                }

                return new MirrorProbeResult(resolvedUrl, true, probe.ContentLength, probe.SupportsRange, null, latencyMs);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new MirrorProbeResult(mirrorUrl, false, null, false, ex.Message);
            }
        }

        public async Task<DownloadTask> PrepareTaskAsync(
            string url,
            string destinationDirectory,
            string? customFileName = null,
            CancellationToken cancellationToken = default)
        {
            HttpHeadRequestItem probe = await ProbeAsync(url, cancellationToken).ConfigureAwait(false);
            return await PrepareTaskAsync(probe, destinationDirectory, customFileName, cancellationToken).ConfigureAwait(false);
        }

        public Task<DownloadTask> PrepareTaskAsync(
            HttpHeadRequestItem probe,
            string destinationDirectory,
            string? customFileName = null,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            ArgumentNullException.ThrowIfNull(probe);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
            cancellationToken.ThrowIfCancellationRequested();

            string originalUrl = probe.Url ?? probe.FinalUrl ?? string.Empty;

            if (!probe.IsSuccess)
            {
                // Fail-fast on non-retryable fatal probe errors (400/401/403/404/407/410/451/511, TLS cert error, redirect error, protocol violation).
                // 针对不可重试的致命探测错误（400/401/403/404/407/410/451/511、TLS 证书异常、重定向异常、协议违规）立即熔断。
                if (probe.ErrorCategory is DownloadErrorCategory.FatalClientError
                    or DownloadErrorCategory.TlsCertificateError
                    or DownloadErrorCategory.RedirectError
                    or DownloadErrorCategory.ProtocolViolation)
                {
                    throw new DownloadException(
                        probe.ErrorCategory.Value,
                        probe.ErrorMessage ?? $"HTTP metadata probe failed with status {(int)probe.HttpStatusCode}.",
                        probe.HttpStatusCode != 0 ? probe.HttpStatusCode : null,
                        isRetryable: false);
                }

                _logger.LogWarning(
                    "HTTP HEAD probe failed for {Url}: {ErrorMessage}. Proceeding with fallback metadata.",
                    originalUrl,
                    probe.ErrorMessage);
            }

            if (!Directory.Exists(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            // Persist the final redirected URL on DownloadTask so chunk workers avoid repeated 3xx hops.
            // 将重定向后的最终落地 URL 写入 DownloadTask，避免后续分块请求反复经历 3xx 跳转损耗。
            string resolvedUrl = !string.IsNullOrWhiteSpace(probe.FinalUrl) ? probe.FinalUrl : originalUrl;
            string fileName = !string.IsNullOrWhiteSpace(customFileName)
                ? customFileName
                : (probe.FileName ?? "download.bin");
            string destinationPath = Path.Combine(destinationDirectory, fileName);

            List<Chunk> chunks = probe.ContentLength > 0 && probe.SupportsRange
                ? _chunkingStrategy.CreateChunksList(probe.ContentLength)
                : [];

            long initialChunkSize = 0;
            long lastChunkSize = 0;
            if (_chunkingStrategy is AdaptiveMicroChunkingStrategy adaptiveStrategy)
            {
                initialChunkSize = adaptiveStrategy.ChunkSize;
                lastChunkSize = adaptiveStrategy.LastChunkSize;
            }
            else if (chunks.Count > 0)
            {
                initialChunkSize = chunks[0].TotalBytes;
                lastChunkSize = chunks[^1].TotalBytes;
            }

            var task = new DownloadTask
            {
                Url = resolvedUrl,
                DestinationPath = destinationPath,
                FileName = fileName,
                MimeType = probe.MimeType ?? "application/octet-stream",
                Etag = probe.ETag,
                ExpectedHash = probe.DetectedExpectedHash,
                ServerLocation = probe.ServerLocation,
                LastModified = probe.LastModified?.UtcDateTime ?? default,
                ContentLength = probe.ContentLength,
                SupportsRange = probe.SupportsRange,
                Chunks = chunks,
                InitialChunkSize = initialChunkSize,
                LastChunkSize = lastChunkSize
            };

            if (probe.DetectedMirrorUrls is { Count: > 0 })
            {
                foreach (string mirrorUrl in probe.DetectedMirrorUrls)
                {
                    if (!string.IsNullOrWhiteSpace(mirrorUrl) &&
                        !string.Equals(mirrorUrl, task.Url, StringComparison.Ordinal) &&
                        !task.MirrorUrls.Contains(mirrorUrl, StringComparer.Ordinal))
                    {
                        task.MirrorUrls.Add(mirrorUrl);
                    }
                }
            }

            _logger.LogInformation(
                "Prepared task {TaskId}: {FileName} ({FileSize}), SupportsRange={SupportsRange}, Chunks={ChunkCount}.",
                task.Id,
                task.FileName,
                task.FileSize,
                task.SupportsRange,
                task.Chunks.Count);

            if (task.ExpectedHash != null)
            {
                _diagnostics.ObserveIntegrityBadge($"{task.ExpectedHash.Algorithm}: Pending");
            }

            return Task.FromResult(task);
        }

        public Task<DownloadTask> PrepareResumeTaskAsync(
            string checkpointFilePath,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            cancellationToken.ThrowIfCancellationRequested();

            // Verify HMAC-SHA256 integrity and structural validity before allowing resume.
            // 在允许断点续传前执行 HMAC-SHA256 防篡改校验与结构一致性检查。
            DownloadTask task = DownloadCheckpointManager.LoadAndVerifyTask(checkpointFilePath);
            _diagnostics.ObserveIntegrityBadge(task.ExpectedHash != null
                ? $"HMAC: OK | {task.ExpectedHash.Algorithm}: Pending"
                : "HMAC: OK");

            _logger.LogInformation(
                "Verified and loaded resumable task {TaskId}: {FileName} ({Downloaded}/{Total}).",
                task.Id,
                task.FileName,
                FileHelper.ToReadableFileSize(task.DownloadBytes),
                task.FileSize);

            return Task.FromResult(task);
        }

        public Task StartAsync(
            DownloadTask task,
            IProgress<DownloadReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.StartAsync(task, progress, cancellationToken);
        }

        public Task PauseAsync()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.PauseAsync();
        }

        public Task ResumeAsync(
            IProgress<DownloadReport>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.ResumeAsync(progress, cancellationToken);
        }

        public Task CancelAsync(bool deletePartialFiles = true)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.CancelAsync(deletePartialFiles);
        }

        public async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            string hash = await FileHelper.ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);
            var expected = CurrentTask?.ExpectedHash;
            if (expected != null && string.Equals(expected.Algorithm, "SHA256", StringComparison.OrdinalIgnoreCase))
            {
                bool ok = string.Equals(hash, expected.HexValue, StringComparison.OrdinalIgnoreCase);
                _diagnostics.ObserveIntegrityBadge(ok ? "SHA256: OK" : "SHA256: Mismatch");
            }
            else
            {
                _diagnostics.ObserveIntegrityBadge("SHA256: OK");
            }

            return hash;
        }

        public async Task<IReadOnlyList<HashResult>> ComputeHashesAsync(
            string filePath,
            IReadOnlyList<string> algorithms,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            IReadOnlyList<HashResult> results = await MultiHashCalculator.ComputeAsync(filePath, algorithms, progress, cancellationToken).ConfigureAwait(false);

            var expected = CurrentTask?.ExpectedHash;
            if (expected != null)
            {
                var matched = results.FirstOrDefault(r => string.Equals(r.Algorithm, expected.Algorithm, StringComparison.OrdinalIgnoreCase));
                if (matched != null && !string.IsNullOrEmpty(matched.Hex))
                {
                    bool ok = string.Equals(matched.Hex, expected.HexValue, StringComparison.OrdinalIgnoreCase);
                    _diagnostics.ObserveIntegrityBadge(ok ? $"{expected.Algorithm}: OK" : $"{expected.Algorithm}: Mismatch");
                }
            }
            else if (results.Count > 0)
            {
                _diagnostics.ObserveIntegrityBadge($"{results[0].Algorithm}: OK");
            }

            return results;
        }

        public (int Completed, int Total) GetChunkProgress()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            var task = CurrentTask;
            if (task == null)
            {
                return (0, 0);
            }

            var chunks = task.GetChunksSnapshot();
            int completed = 0;
            for (int i = 0; i < chunks.Count; i++)
            {
                if (chunks[i].IsCompleted)
                {
                    completed++;
                }
            }

            return (completed, chunks.Count);
        }

        public IReadOnlyList<WorkerStatistics> GetWorkerStatistics()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.GetWorkerStatistics();
        }

        public DownloadTelemetrySnapshot GetTelemetrySnapshot()
        {
            return _diagnostics.GetTelemetrySnapshot();
        }

        public SchedulerTelemetrySnapshot GetSchedulerTelemetrySnapshot()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _scheduler.GetSchedulerTelemetrySnapshot();
        }

        public byte[] GetProgressBuckets(int bucketCount)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            if (bucketCount <= 0)
            {
                return Array.Empty<byte>();
            }

            var buckets = new byte[bucketCount];
            var task = CurrentTask;
            if (task == null)
            {
                return buckets;
            }

            long totalBytes = task.TotalBytes;
            if (totalBytes <= 0)
            {
                return buckets;
            }

            var chunks = task.GetChunksSnapshot();
            if (chunks.Count > 0)
            {
                for (int i = 0; i < chunks.Count; i++)
                {
                    var chunk = chunks[i];
                    long downloaded = chunk.DownloadedBytes;
                    if (downloaded <= 0)
                    {
                        continue;
                    }

                    long startByte = Math.Clamp(chunk.StartByte, 0, totalBytes - 1);
                    long endByte = Math.Clamp(chunk.StartByte + downloaded - 1, startByte, totalBytes - 1);

                    int startBucket = (int)Math.Clamp((long)((double)startByte / totalBytes * bucketCount), 0, bucketCount - 1);
                    int endBucket = (int)Math.Clamp((long)((double)endByte / totalBytes * bucketCount), 0, bucketCount - 1);

                    int effectiveWorkerId = chunk.AssignedWorkerId > 0 ? chunk.AssignedWorkerId : chunk.Index + 1;
                    byte colorCode = (effectiveWorkerId % 2 == 0) ? (byte)2 : (byte)1;

                    for (int b = startBucket; b <= endBucket; b++)
                    {
                        buckets[b] = colorCode;
                    }
                }
            }
            else
            {
                long downloaded = Math.Clamp(task.DownloadBytes, 0, totalBytes);
                int filledBuckets = (int)Math.Clamp((long)((double)downloaded / totalBytes * bucketCount), 0, bucketCount);
                for (int b = 0; b < filledBuckets; b++)
                {
                    buckets[b] = 1;
                }
            }

            return buckets;
        }

        public async ValueTask DisposeAsync()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _engine.Dispose();

            if (_ownsHttpClient)
            {
                try
                {
                    _httpClient.CancelPendingRequests();
                }
                catch
                {
                    // Ignore cancellation errors during teardown.
                }
            }

            try
            {
                await _scheduler.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _probeHttpClient.Dispose();

                if (_ownsHttpClient)
                {
                    _httpClient.Dispose();
                }
            }
        }

        private static HttpClient CreateHttpClient(
            DownloadOption effectiveOption,
            bool allowAutoRedirect,
            ILogger logger,
            DownloadDiagnostics? diagnostics,
            out Action<string?, string?, double>? slowIpReporter)
        {
            int maxPossibleWorkers = effectiveOption.EnableAdaptiveWorkers
                ? Math.Max(effectiveOption.MaxDegreeOfParallelism, Math.Clamp(effectiveOption.MaxAdaptiveWorkers, 1, 256))
                : effectiveOption.MaxDegreeOfParallelism;

            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = allowAutoRedirect,
                MaxAutomaticRedirections = effectiveOption.MaxAutomaticRedirections,
                ConnectTimeout = effectiveOption.HeaderTimeout,
                // Open additional HTTP/2 connections when concurrent streams approach server MAX_CONCURRENT_STREAMS
                // instead of multiplexing all workers onto a single TCP connection (prevents GOAWAY / RST_STREAM storms).
                // 当并发流逼近服务端单连接上限时自动建立多条 HTTP/2 连接，避免所有线程挤在同一条连接上触发 GOAWAY / RST_STREAM 风暴。
                EnableMultipleHttp2Connections = true,
                MaxConnectionsPerServer = Math.Max(maxPossibleWorkers, 64),
                // Keep persistent TCP/TLS connections warm across sequential chunks to avoid repeated handshakes on high-RTT links.
                // 保持长连接池温热以在多 Chunk 间充分复用 Keep-Alive 连接，减少高 RTT 链路的重复握手开销。
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(3),
                PooledConnectionLifetime = TimeSpan.FromMinutes(15),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
                KeepAlivePingDelay = TimeSpan.FromSeconds(30),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(15),
                // Disable automatic decompression so ranged binary downloads never suffer byte-offset corruption.
                // 禁用自动解压，防止分块二进制下载因透明解压导致字节偏移量错位损坏。
                AutomaticDecompression = DecompressionMethods.None
            };

            if (diagnostics != null)
            {
                handler.PlaintextStreamFilter = (context, _) =>
                {
                    if (context.PlaintextStream is SslStream sslStream)
                    {
                        diagnostics.ObserveTls(sslStream.SslProtocol, TryGetCipherSuiteDisplayName(sslStream));
                    }
                    else
                    {
                        diagnostics.ObservePlaintext();
                    }

                    return ValueTask.FromResult(context.PlaintextStream);
                };
            }

            ConfigureHandlerProxy(handler, effectiveOption, logger, diagnostics, out slowIpReporter);

            if (effectiveOption.AllowInsecureTls)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                logger.LogWarning("AllowInsecureTls is enabled: TLS/SSL server certificate validation is bypassed.");
            }

            // Use InfiniteTimeSpan on HttpClient itself so long-running chunk streams are governed strictly
            // by HeaderTimeout (handshake) and ReadIdleTimeout (stall/idle), never a fixed 100s total cap.
            // 将 HttpClient 整体超时设为 InfiniteTimeSpan，避免大文件分块被默认 100 秒硬上限误杀；
            // 握手与空闲超时由 HeaderTimeout 和 ReadIdleTimeout 精确控制。
            var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            ApplyHttpVersionMode(client, effectiveOption.HttpVersionMode);

            if (!string.IsNullOrWhiteSpace(effectiveOption.UserAgent))
            {
                if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd(effectiveOption.UserAgent))
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", effectiveOption.UserAgent);
                }
            }

            ApplyDefaultHeaders(client, effectiveOption);

            return client;
        }

        private static string? TryGetCipherSuiteDisplayName(SslStream sslStream)
        {
            try
            {
                TlsCipherSuite suite = sslStream.NegotiatedCipherSuite;
                if (suite != 0)
                {
                    return suite.ToString();
                }
            }
            catch
            {
                // Ignore TLS cipher suite inspection errors on unsupported platforms.
            }

            return null;
        }

        private static void ApplyHttpVersionMode(HttpClient client, HttpVersionMode mode)
        {
            switch (mode)
            {
                case HttpVersionMode.Http11:
                    client.DefaultRequestVersion = HttpVersion.Version11;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    break;
                case HttpVersionMode.Http3:
                    client.DefaultRequestVersion = HttpVersion.Version30;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    break;
                case HttpVersionMode.Http2:
                case HttpVersionMode.Auto:
                default:
                    client.DefaultRequestVersion = HttpVersion.Version20;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    break;
            }
        }

        private static void ApplyDefaultHeaders(HttpClient client, DownloadOption option)
        {
            if (option.CustomHeaders is { Count: > 0 })
            {
                foreach (var (rawKey, value) in option.CustomHeaders)
                {
                    if (string.IsNullOrWhiteSpace(rawKey) || string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    string key = rawKey.Trim();
                    if (string.Equals(key, "Range", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(key, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    client.DefaultRequestHeaders.Remove(key);
                    client.DefaultRequestHeaders.TryAddWithoutValidation(key, value);
                }
            }

            if (!string.IsNullOrWhiteSpace(option.Referer))
            {
                client.DefaultRequestHeaders.Remove("Referer");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", option.Referer);
            }

            if (!string.IsNullOrWhiteSpace(option.Cookie))
            {
                client.DefaultRequestHeaders.Remove("Cookie");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", option.Cookie);
            }

            if (!string.IsNullOrWhiteSpace(option.Authorization))
            {
                client.DefaultRequestHeaders.Remove("Authorization");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", option.Authorization);
            }
        }

        private static DownloadOption NormalizeOption(DownloadOption raw)
        {
            var defaults = new DownloadOption();
            long minChunkSize = raw.MinChunkSize > 0 ? raw.MinChunkSize : defaults.MinChunkSize;
            long maxChunkSize = raw.MaxChunkSize > 0 ? raw.MaxChunkSize : defaults.MaxChunkSize;
            if (maxChunkSize < minChunkSize)
            {
                maxChunkSize = minChunkSize;
            }

            TimeSpan readIdleTimeout = raw.ReadIdleTimeout > TimeSpan.Zero ? raw.ReadIdleTimeout : defaults.ReadIdleTimeout;
            TimeSpan rawChunkReadTimeout = raw.ChunkReadTimeout > TimeSpan.Zero ? raw.ChunkReadTimeout : defaults.ChunkReadTimeout;
            TimeSpan minChunkReadTimeout = TimeSpan.FromSeconds(2);
            TimeSpan maxChunkReadTimeout = readIdleTimeout > minChunkReadTimeout ? readIdleTimeout : minChunkReadTimeout;
            TimeSpan chunkReadTimeout = rawChunkReadTimeout < minChunkReadTimeout
                ? minChunkReadTimeout
                : (rawChunkReadTimeout > maxChunkReadTimeout ? maxChunkReadTimeout : rawChunkReadTimeout);

            return raw with
            {
                MaxDegreeOfParallelism = raw.MaxDegreeOfParallelism > 0 ? raw.MaxDegreeOfParallelism : defaults.MaxDegreeOfParallelism,
                HeaderTimeout = raw.HeaderTimeout > TimeSpan.Zero ? raw.HeaderTimeout : defaults.HeaderTimeout,
                ReadIdleTimeout = readIdleTimeout,
                ChunkReadTimeout = chunkReadTimeout,
                MinChunkSpeedBytesPerSecond = raw.MinChunkSpeedBytesPerSecond >= 0 ? raw.MinChunkSpeedBytesPerSecond : defaults.MinChunkSpeedBytesPerSecond,
                EnableHedgedRequests = raw.EnableHedgedRequests,
                HedgeTriggerDelay = raw.HedgeTriggerDelay > TimeSpan.Zero ? raw.HedgeTriggerDelay : defaults.HedgeTriggerDelay,
                MaxHedgedCopiesPerChunk = Math.Clamp(raw.MaxHedgedCopiesPerChunk, 1, 4),
                MaxConsecutiveRetries = raw.MaxConsecutiveRetries >= 0 ? raw.MaxConsecutiveRetries : defaults.MaxConsecutiveRetries,
                MaxRetryDelay = raw.MaxRetryDelay > TimeSpan.Zero ? raw.MaxRetryDelay : defaults.MaxRetryDelay,
                BufferSize = raw.BufferSize >= 4096 ? raw.BufferSize : defaults.BufferSize,
                MinStealChunkSize = raw.MinStealChunkSize > 0 ? raw.MinStealChunkSize : defaults.MinStealChunkSize,
                MaxWorkStealConcurrency = raw.MaxWorkStealConcurrency >= 0 ? raw.MaxWorkStealConcurrency : defaults.MaxWorkStealConcurrency,
                SpeedSmoothingAlpha = double.IsFinite(raw.SpeedSmoothingAlpha)
                    ? Math.Clamp(raw.SpeedSmoothingAlpha, 0.05, 1.0)
                    : defaults.SpeedSmoothingAlpha,
                ProgressReportIntervalMs = Math.Clamp(raw.ProgressReportIntervalMs, 100, 5000),
                CheckpointSaveIntervalSeconds = Math.Clamp(raw.CheckpointSaveIntervalSeconds, 1, 60),
                MaxAutomaticRedirections = Math.Clamp(raw.MaxAutomaticRedirections, 1, 30),
                MinChunkSize = minChunkSize,
                MaxChunkSize = maxChunkSize,
                EnableAdaptiveWorkers = raw.EnableAdaptiveWorkers,
                MaxAdaptiveWorkers = Math.Clamp(raw.MaxAdaptiveWorkers > 0 ? raw.MaxAdaptiveWorkers : defaults.MaxAdaptiveWorkers, 1, 256),
                SlowStartWorkerThreshold = Math.Clamp(raw.SlowStartWorkerThreshold > 0 ? raw.SlowStartWorkerThreshold : defaults.SlowStartWorkerThreshold, 1, 256),
                SlowStartInitialWorkers = Math.Clamp(raw.SlowStartInitialWorkers > 0 ? raw.SlowStartInitialWorkers : defaults.SlowStartInitialWorkers, 1, 64),
                EnableServerGeoLookup = raw.EnableServerGeoLookup,
                ServerGeoLookupTimeoutMs = Math.Clamp(raw.ServerGeoLookupTimeoutMs > 0 ? raw.ServerGeoLookupTimeoutMs : defaults.ServerGeoLookupTimeoutMs, 100, 10000)
            };
        }

        private static void ConfigureHandlerProxy(
            SocketsHttpHandler handler,
            DownloadOption option,
            ILogger logger,
            DownloadDiagnostics? diagnostics,
            out Action<string?, string?, double>? slowIpReporter)
        {
            string? lastGeoLookupKey = null;

            void TriggerBackgroundGeoLookup(string? targetHost, string? remoteIp, bool viaProxy)
            {
                if (diagnostics == null || !option.EnableServerGeoLookup)
                {
                    return;
                }

                string? lookupKey = viaProxy
                    ? (string.IsNullOrWhiteSpace(targetHost) ? null : $"proxy:{targetHost.Trim()}")
                    : remoteIp?.Trim();
                if (string.IsNullOrWhiteSpace(lookupKey))
                {
                    return;
                }

                if (ServerGeoLocator.TryGetCached(lookupKey, out string? cachedLoc))
                {
                    if (!string.IsNullOrWhiteSpace(cachedLoc))
                    {
                        diagnostics.ObserveServerLocation(cachedLoc);
                    }
                    return;
                }

                string? previous = Interlocked.Exchange(ref lastGeoLookupKey, lookupKey);
                if (string.Equals(previous, lookupKey, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                int timeoutMs = option.ServerGeoLookupTimeoutMs;
                _ = Task.Run(async () =>
                {
                    string? loc = await ServerGeoLocator.LookupHostAsync(targetHost, remoteIp, viaProxy, timeoutMs).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(loc))
                    {
                        diagnostics.ObserveServerLocation(loc);
                    }
                });
            }

            if (option.ProxyMode == ProxyMode.Direct)
            {
                handler.UseProxy = false;
                handler.Proxy = null;
                var directConnector = new DirectNetworkConnector(logger);
                slowIpReporter = directConnector.ReportSlowIp;
                handler.ConnectCallback = async (context, cancellationToken) =>
                {
                    long connectStart = Stopwatch.GetTimestamp();
                    Stream stream = await directConnector.ConnectAsync(context, cancellationToken).ConfigureAwait(false);
                    if (diagnostics != null)
                    {
                        diagnostics.ObserveConnectLatency(Stopwatch.GetElapsedTime(connectStart).TotalMilliseconds);
                        string? remoteIp = TryExtractRemoteIp(stream);
                        diagnostics.ObserveRemoteEndpoint(remoteIp, null, viaProxy: false);
                        TriggerBackgroundGeoLookup(context.DnsEndPoint.Host, remoteIp, viaProxy: false);
                    }
                    return stream;
                };
                logger.LogInformation("HTTP proxy mode: Direct (system proxy disabled; Windows physical NIC / TUN bypass enabled).");
                return;
            }

            if (option.ProxyMode == ProxyMode.Custom || option.Proxy != null)
            {
                if (option.Proxy != null)
                {
                    handler.UseProxy = true;
                    handler.Proxy = option.Proxy;
                    logger.LogInformation("HTTP proxy mode: Custom proxy configured.");
                }
                else
                {
                    handler.UseProxy = false;
                    handler.Proxy = null;
                    logger.LogWarning("HTTP proxy mode was set to Custom, but no Proxy instance was provided; falling back to no proxy.");
                }
            }
            else
            {
                // ProxyMode.System: honor OS / environment proxy settings (e.g. Windows System Proxy / Clash).
                // ProxyMode.System：遵循操作系统或环境变量默认代理设置（如 Windows 系统代理 / Clash）。
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
                logger.LogInformation("HTTP proxy mode: System default proxy.");
            }

            var happyEyeballs = new HappyEyeballsConnector(logger);
            slowIpReporter = happyEyeballs.ReportSlowIp;
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                long connectStart = Stopwatch.GetTimestamp();
                Stream stream = await happyEyeballs.ConnectAsync(
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    cancellationToken).ConfigureAwait(false);

                if (diagnostics != null)
                {
                    diagnostics.ObserveConnectLatency(Stopwatch.GetElapsedTime(connectStart).TotalMilliseconds);
                    string? remoteIp = TryExtractRemoteIp(stream);
                    Uri? requestUri = context.InitialRequestMessage?.RequestUri;
                    bool viaProxy = IsUsingProxyForRequest(handler, requestUri);
                    if (!viaProxy && !string.IsNullOrWhiteSpace(remoteIp) &&
                        System.Net.IPAddress.TryParse(remoteIp, out var parsedRemote) &&
                        System.Net.IPAddress.IsLoopback(parsedRemote))
                    {
                        viaProxy = true;
                    }
                    string? targetHost = viaProxy ? (requestUri?.Host ?? context.DnsEndPoint.Host) : context.DnsEndPoint.Host;
                    diagnostics.ObserveRemoteEndpoint(remoteIp, null, viaProxy);
                    TriggerBackgroundGeoLookup(targetHost, remoteIp, viaProxy);
                }

                return stream;
            };
        }

        private static string? TryExtractRemoteIp(Stream stream)
        {
            try
            {
                if (stream is HappyEyeballsConnector.TrackedIpStream trackedStream)
                {
                    return trackedStream.RemoteIp.ToString();
                }

                if (stream is NetworkStream networkStream &&
                    networkStream.Socket.RemoteEndPoint is IPEndPoint ipEndPoint)
                {
                    return ipEndPoint.Address.ToString();
                }
            }
            catch
            {
                // Ignore socket endpoint inspection errors.
            }

            return null;
        }

        private static bool IsUsingProxyForRequest(SocketsHttpHandler handler, Uri? requestUri)
        {
            if (!handler.UseProxy || handler.Proxy == null || requestUri == null)
            {
                return false;
            }

            try
            {
                if (handler.Proxy.IsBypassed(requestUri))
                {
                    return false;
                }

                Uri? proxyUri = handler.Proxy.GetProxy(requestUri);
                return proxyUri != null &&
                       Uri.Compare(
                           proxyUri,
                           requestUri,
                           UriComponents.SchemeAndServer,
                           UriFormat.SafeUnescaped,
                           StringComparison.OrdinalIgnoreCase) != 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
