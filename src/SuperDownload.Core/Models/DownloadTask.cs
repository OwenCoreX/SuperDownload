using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Metrics;

namespace SuperDownload.Core.Models
{
    public class DownloadTask
    {
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public string Url { get; init; } = string.Empty;
        public List<string> MirrorUrls { get; init; } = [];

        public string DestinationPath { get; init; } = string.Empty;

        /// <summary>
        /// Temporary partial download file path (*.superdownload.downloading).
        /// 下载中的临时数据文件路径（*.superdownload.downloading）。
        /// </summary>
        public string TemporaryFilePath => $"{DestinationPath}.superdownload.downloading";

        /// <summary>
        /// Companion resumable checkpoint metadata file path (*.superdownload.downloading.json).
        /// 断点续传元数据校验文件路径（*.superdownload.downloading.json）。
        /// </summary>
        public string CheckpointFilePath => $"{DestinationPath}.superdownload.downloading.json";

        /// <summary>
        /// Indicates whether this task executed using multi-threaded chunked downloading (false if single-stream fallback was used).
        /// 指示本次任务是否采用多线程分块下载（若触发单流降级则为 false）。
        /// </summary>
        public bool UsedMultiThread { get; set; }

        /// <summary>
        /// Indicates whether this task was restored from an existing checkpoint.
        /// 指示该任务是否从已有断点续传文件恢复。
        /// </summary>
        public bool IsResumedTask { get; set; }

        /// <summary>
        /// Accumulated active transfer duration (in milliseconds) from previous paused sessions.
        /// 此前已暂停会话累计的有效传输耗时（毫秒）。
        /// </summary>
        public long AccumulatedElapsedMilliseconds { get; set; }

        public string FileName { get; set; } = string.Empty;
        public string MimeType { get; init; } = string.Empty;

        /// <summary>
        /// Indicates whether HTML webpage content was detected (via Content-Type or payload sniffing),
        /// suggesting a possible anti-crawl challenge, login, or error page.
        /// 指示是否检测到 HTML 网页内容（来自 Content-Type 或文件头部嗅探），可能为反爬验证页、登录页或错误页。
        /// </summary>
        public bool IsHtmlContentDetected { get; set; }

        public string? Etag { get; set; }
        public ExpectedHashInfo? ExpectedHash { get; set; }

        /// <summary>
        /// Cached physical location of the download server (e.g. "(London, England, United Kingdom)"),
        /// shared across confirmation, live session, and summary screens.
        /// 下载服务器物理位置缓存（如 "(London, England, United Kingdom)"），在确认页、会话底部栏与总结页之间统一共享。
        /// </summary>
        public string? ServerLocation { get; set; }
        public DateTime LastModified { get; set; }

        public long? ContentLength { get; set; }
        public long TotalBytes => ContentLength ?? -1;

        public bool SupportsRange { get; init; }

        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        public DownloadState State { get; set; } = DownloadState.Idle;
        public string? ErrorMessage { get; set; }

        private readonly object _chunksLock = new();
        public List<Chunk>? Chunks { get; set; } = [];
        public long InitialChunkSize { get; set; }
        public long LastChunkSize { get; set; }

        private long _singleStreamDownloadedBytes;

        public void AddChunk(Chunk chunk)
        {
            ArgumentNullException.ThrowIfNull(chunk);
            lock (_chunksLock)
            {
                Chunks ??= [];
                Chunks.Add(chunk);
            }
        }

        public void ClearChunks()
        {
            lock (_chunksLock)
            {
                Chunks?.Clear();
            }
        }

        /// <summary>
        /// Returns a thread-safe shallow snapshot of all chunks belonging to this task.
        /// 返回当前任务所有分块的线程安全快照。
        /// </summary>
        public List<Chunk> GetChunksSnapshot()
        {
            lock (_chunksLock)
            {
                return Chunks != null ? [.. Chunks] : [];
            }
        }

        public void ReportSingleStreamProgress(long bytesRead)
        {
            if (bytesRead > 0)
            {
                Interlocked.Add(ref _singleStreamDownloadedBytes, bytesRead);
            }
        }

        public void ResetSingleStreamProgress()
        {
            Interlocked.Exchange(ref _singleStreamDownloadedBytes, 0);
        }

        public long DownloadBytes
        {
            get
            {
                lock (_chunksLock)
                {
                    return Chunks is { Count: > 0 }
                        ? Chunks.Sum(c => c.DownloadedBytes)
                        : Interlocked.Read(ref _singleStreamDownloadedBytes);
                }
            }
        }

        public double ProgressPercentage => (ContentLength is > 0)
            ? Math.Clamp((double)DownloadBytes / ContentLength.Value * 100, 0.0, 100.0)
            : 0.0;

        public bool IsCompleted
        {
            get
            {
                if (State == DownloadState.Completed) return true;
                lock (_chunksLock)
                {
                    return ContentLength > 0 && Chunks is { Count: > 0 } && Chunks.All(c => c.IsCompleted);
                }
            }
        }

        public string FileSize => FileHelper.ToReadableFileSize(ContentLength);

        public TaskSpeedTracker SpeedTracker { get; } = new();
        public double SpeedBytesPerSecond => SpeedTracker.CurrentSpeedBps;

        /// <summary>
        /// Human-readable formatted download speed (e.g., 12.50 MB/s).
        /// 人类可读的速度格式化输出（如：12.50 MB/s）。
        /// </summary>
        public string FormattedSpeed => FileHelper.FormatSpeed(SpeedBytesPerSecond);

        /// <summary>
        /// Human-readable formatted network bandwidth (e.g., 100.00 Mbps, 1.00 Gbps).
        /// 人类可读的带宽格式化输出（如：100.00 Mbps、1.00 Gbps）。
        /// </summary>
        public string FormattedBandwidth => FileHelper.FormatBandwidth(SpeedBytesPerSecond);

        /// <summary>
        /// Human-readable formatted download speed with equivalent bandwidth in parentheses (e.g., 125.00 MB/s (1.05 Gbps)).
        /// 人类可读的速度与括号内换算带宽组合输出（如：125.00 MB/s (1.05 Gbps)）。
        /// </summary>
        public string FormattedSpeedWithBandwidth => FileHelper.FormatSpeedWithBandwidth(SpeedBytesPerSecond);

        /// <summary>
        /// Estimated Time of Arrival (ETA) for the remaining bytes.
        /// 预计剩余时间 (ETA, Estimated Time of Arrival)。
        /// </summary>
        public TimeSpan? EstimatedRemainingTime
        {
            get
            {
                if (TotalBytes <= 0 || SpeedBytesPerSecond <= 0) return null;
                long remainingBytes = TotalBytes - DownloadBytes;
                if (remainingBytes <= 0) return TimeSpan.Zero;
                return TimeSpan.FromSeconds((double)remainingBytes / SpeedBytesPerSecond);
            }
        }
    }
}