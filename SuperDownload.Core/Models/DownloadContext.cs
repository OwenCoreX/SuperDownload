using Microsoft.Win32.SafeHandles;

namespace SuperDownload.Core.Models
{
    public record DownloadContext
    {
        /// <summary>
        /// Unique task identifier for tracking worker logs and chunk routing.
        /// 任务唯一标识（用于跟踪 Worker 日志与工单分流）。
        /// </summary>
        public string Id { get; init; } = string.Empty;
        
        /// <summary>
        /// Physical file handle for lock-free RandomAccess writes (owned and disposed by the caller).
        /// 物理文件写入句柄（供 RandomAccess 执行无锁落盘；由调用方打开并持有，本类不负责释放）。
        /// </summary>
        public SafeFileHandle FileHandle { get; init; } = null!;

        /// <summary>
        /// Absolute physical path of the destination file (for checksum calculation and resume pre-check).
        /// 目标文件的绝对物理路径（用于校验和计算及断点续传预检）。
        /// </summary>
        public string? OutputFilePath { get; init; }

        private long _downloadedBytes;

        /// <summary>
        /// Number of bytes written to disk so far (thread-safe, for resume and progress reporting).
        /// 当前已成功落盘的字节数（用于断点续传与进度上报，线程安全）。
        /// </summary>
        public long DownloadedBytes
        {
            get => Interlocked.Read(ref _downloadedBytes);
            set => Interlocked.Exchange(ref _downloadedBytes, value);
        }

        /// <summary>
        /// Thread-safely adds to the downloaded byte count and returns the updated total.
        /// 线程安全地累加已下载字节数，返回累加后的总字节数。
        /// </summary>
        public long AddDownloadedBytes(long bytes) => Interlocked.Add(ref _downloadedBytes, bytes);

        /// <summary>
        /// Whether to enable sparse file pre-allocation on initial download to avoid NTFS fragmentation.
        /// 是否启用稀疏文件预分配（避免 NTFS 元数据碎片化）；仅在首次下载时生效。
        /// </summary>
        public bool EnablePreAllocation { get; init; } = true;

        /// <summary>
        /// Total resource size in bytes (for Content-Range validation and out-of-bounds protection).
        /// 目标资源总字节长度（用于 Content-Range 与分块越界防御）。
        /// </summary>
        public long ContentLength { get; init; }
        
        /// <summary>
        /// Optional progress reporter channel for throttled reporting loops.
        /// 周期性宏观报表上报通道（可选，供节流循环使用）。
        /// </summary>
        public IProgress<DownloadReport>? ProgressReport { get; init; }
        
        /// <summary>
        /// Expected ETag header value for strict consistency verification during resume.
        /// 预期的 ETag 标头（用于断点续传强一致性校验）。
        /// </summary>
        public string? ExpectedEtag { get; init; }
        
        /// <summary>
        /// Target resource download URL.
        /// 目标资源下载 URL。
        /// </summary>
        public string Url { get; init; } = string.Empty;
        
        /// <summary>
        /// Pipeline lifecycle cancellation token supporting cascading Pause/Cancel shutdown.
        /// 管线生命周期取消令牌（支持 Pause / Cancel 级联退出）。
        /// </summary>
        public CancellationToken CancellationToken { get; init; }
    }
}