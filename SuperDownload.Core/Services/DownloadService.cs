using System.Net;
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
        private readonly bool _ownsHttpClient;
        private readonly DownloadOption _option;
        private readonly IDynamicChunkingStrategy _chunkingStrategy;
        private readonly WorkerPoolScheduler _scheduler;
        private readonly DownloadEngine _engine;
        private readonly ILogger<DownloadService> _logger;
        private bool _isDisposed;

        public DownloadTask? CurrentTask => _engine.CurrentTask;
        public DownloadState State => _engine.CurrentTask?.State ?? DownloadState.Idle;
        public int TotalWorkers => _engine.TotalWorkers;
        public int ActiveWorkers => _engine.ActiveWorkers;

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

            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = true,
                    MaxAutomaticRedirections = 10,
                    ConnectTimeout = effectiveOption.HeaderTimeout,
                    // Disable automatic decompression so ranged binary downloads never suffer byte-offset corruption.
                    // 禁用自动解压，防止分块二进制下载因透明解压导致字节偏移量错位损坏。
                    AutomaticDecompression = DecompressionMethods.None
                };

                ConfigureHandlerProxy(handler, effectiveOption, _logger);

                // Use InfiniteTimeSpan on HttpClient itself so long-running chunk streams are governed strictly
                // by HeaderTimeout (handshake) and ReadIdleTimeout (stall/idle), never a fixed 100s total cap.
                // 将 HttpClient 整体超时设为 InfiniteTimeSpan，避免大文件分块被默认 100 秒硬上限误杀；
                // 握手与空闲超时由 HeaderTimeout 和 ReadIdleTimeout 精确控制。
                _httpClient = new HttpClient(handler)
                {
                    Timeout = Timeout.InfiniteTimeSpan
                };

                if (!string.IsNullOrWhiteSpace(effectiveOption.UserAgent))
                {
                    if (!_httpClient.DefaultRequestHeaders.UserAgent.TryParseAdd(effectiveOption.UserAgent))
                    {
                        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", effectiveOption.UserAgent);
                    }
                }
                _ownsHttpClient = true;
            }

            _chunkingStrategy = chunkingStrategy ?? new AdaptiveMicroChunkingStrategy(512 * 1024, 1024L * 1024 * 32);
            _scheduler = new WorkerPoolScheduler(
                _httpClient,
                effectiveOption,
                effectiveLoggerFactory.CreateLogger<WorkerPoolScheduler>());
            _engine = new DownloadEngine(
                _scheduler,
                effectiveLoggerFactory.CreateLogger<DownloadEngine>(),
                effectiveOption);
        }

        public async Task<DownloadTask> PrepareTaskAsync(
            string url,
            string destinationDirectory,
            string? customFileName = null,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

            _logger.LogInformation("Probing remote metadata for {Url}.", url);

            var headRequest = new HttpHeadRequest(_httpClient, _option.HeaderTimeout);
            HttpHeadRequestItem headItem = await headRequest.GetHeadAsync(url, cancellationToken).ConfigureAwait(false);

            if (!headItem.IsSuccess)
            {
                // Fail-fast on non-retryable fatal probe errors (400/401/403/404/407/410/451/511, TLS cert error, redirect error, protocol violation).
                // 针对不可重试的致命探测错误（400/401/403/404/407/410/451/511、TLS 证书异常、重定向异常、协议违规）立即熔断。
                if (headItem.ErrorCategory is DownloadErrorCategory.FatalClientError
                    or DownloadErrorCategory.TlsCertificateError
                    or DownloadErrorCategory.RedirectError
                    or DownloadErrorCategory.ProtocolViolation)
                {
                    throw new DownloadException(
                        headItem.ErrorCategory.Value,
                        headItem.ErrorMessage ?? $"HTTP metadata probe failed with status {(int)headItem.HttpStatusCode}.",
                        headItem.HttpStatusCode != 0 ? headItem.HttpStatusCode : null,
                        isRetryable: false);
                }

                _logger.LogWarning(
                    "HTTP HEAD probe failed for {Url}: {ErrorMessage}. Proceeding with fallback metadata.",
                    url,
                    headItem.ErrorMessage);
            }

            if (!Directory.Exists(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            // Persist the final redirected URL on DownloadTask so chunk workers avoid repeated 3xx hops.
            // 将重定向后的最终落地 URL 写入 DownloadTask，避免后续分块请求反复经历 3xx 跳转损耗。
            string resolvedUrl = !string.IsNullOrWhiteSpace(headItem.FinalUrl) ? headItem.FinalUrl : url;
            string fileName = !string.IsNullOrWhiteSpace(customFileName)
                ? customFileName
                : (headItem.FileName ?? "download.bin");
            string destinationPath = Path.Combine(destinationDirectory, fileName);

            List<Chunk> chunks = headItem.ContentLength > 0 && headItem.SupportsRange
                ? _chunkingStrategy.CreateChunksList(headItem.ContentLength)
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
                MimeType = headItem.MimeType ?? "application/octet-stream",
                Etag = headItem.ETag,
                LastModified = headItem.LastModified?.UtcDateTime ?? default,
                ContentLength = headItem.ContentLength,
                SupportsRange = headItem.SupportsRange,
                Chunks = chunks,
                InitialChunkSize = initialChunkSize,
                LastChunkSize = lastChunkSize
            };

            _logger.LogInformation(
                "Prepared task {TaskId}: {FileName} ({FileSize}), SupportsRange={SupportsRange}, Chunks={ChunkCount}.",
                task.Id,
                task.FileName,
                task.FileSize,
                task.SupportsRange,
                task.Chunks.Count);

            return task;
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

        public Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return FileHelper.ComputeSha256Async(filePath, cancellationToken);
        }

        public IReadOnlyList<WorkerStatistics> GetWorkerStatistics()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return _engine.GetWorkerStatistics();
        }

        public async ValueTask DisposeAsync()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _engine.Dispose();
            await _scheduler.DisposeAsync().ConfigureAwait(false);

            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }

        private static DownloadOption NormalizeOption(DownloadOption raw)
        {
            var defaults = new DownloadOption();
            return raw with
            {
                MaxDegreeOfParallelism = raw.MaxDegreeOfParallelism > 0 ? raw.MaxDegreeOfParallelism : defaults.MaxDegreeOfParallelism,
                HeaderTimeout = raw.HeaderTimeout > TimeSpan.Zero ? raw.HeaderTimeout : defaults.HeaderTimeout,
                ReadIdleTimeout = raw.ReadIdleTimeout > TimeSpan.Zero ? raw.ReadIdleTimeout : defaults.ReadIdleTimeout,
                MaxConsecutiveRetries = raw.MaxConsecutiveRetries >= 0 ? raw.MaxConsecutiveRetries : defaults.MaxConsecutiveRetries,
                MaxRetryDelay = raw.MaxRetryDelay > TimeSpan.Zero ? raw.MaxRetryDelay : defaults.MaxRetryDelay,
                BufferSize = raw.BufferSize >= 4096 ? raw.BufferSize : defaults.BufferSize,
                MinStealChunkSize = raw.MinStealChunkSize > 0 ? raw.MinStealChunkSize : defaults.MinStealChunkSize
            };
        }

        private static void ConfigureHandlerProxy(
            SocketsHttpHandler handler,
            DownloadOption option,
            ILogger logger)
        {
            if (option.ProxyMode == ProxyMode.Direct)
            {
                handler.UseProxy = false;
                handler.Proxy = null;
                var directConnector = new DirectNetworkConnector(logger);
                handler.ConnectCallback = directConnector.ConnectAsync;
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
                return;
            }

            // ProxyMode.System: honor OS / environment proxy settings (e.g. Windows System Proxy / Clash).
            // ProxyMode.System：遵循操作系统或环境变量默认代理设置（如 Windows 系统代理 / Clash）。
            handler.UseProxy = true;
            handler.Proxy = HttpClient.DefaultProxy;
            logger.LogInformation("HTTP proxy mode: System default proxy.");
        }
    }
}
