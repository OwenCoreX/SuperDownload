using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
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
            var effectiveOption = option ?? new DownloadOption();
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
                    Proxy = effectiveOption.Proxy,
                    UseProxy = effectiveOption.Proxy != null
                };
                _httpClient = new HttpClient(handler);
                if (!string.IsNullOrWhiteSpace(effectiveOption.UserAgent))
                {
                    _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(effectiveOption.UserAgent);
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
                effectiveLoggerFactory.CreateLogger<DownloadEngine>());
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

            var headRequest = new HttpHeadRequest(_httpClient);
            HttpHeadRequestItem headItem = await headRequest.GetHeadAsync(url, cancellationToken).ConfigureAwait(false);

            if (!headItem.IsSuccess)
            {
                _logger.LogWarning(
                    "HTTP HEAD probe failed for {Url}: {ErrorMessage}. Proceeding with fallback metadata.",
                    url,
                    headItem.ErrorMessage);
            }

            if (!Directory.Exists(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            string fileName = !string.IsNullOrWhiteSpace(customFileName)
                ? customFileName
                : (headItem.FileName ?? "download.bin");
            string destinationPath = Path.Combine(destinationDirectory, fileName);

            List<Chunk> chunks = headItem.ContentLength > 0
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
                Url = url,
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

        public Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadService));
            return FileHelper.ComputeSha256Async(filePath, cancellationToken);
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
    }
}
