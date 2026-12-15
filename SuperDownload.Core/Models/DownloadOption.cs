using System.Net;

namespace SuperDownload.Core.Models
{
    public sealed record DownloadOption
    {
        /// <summary>
        /// Maximum number of concurrent workers (recommended: 16-32, suggested cap: 64 to avoid server throttling).
        /// 最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64 以防被服务端限流封锁）。
        /// </summary>
        public int MaxDegreeOfParallelism { get; init; } = 32;
        
        /// <summary>
        /// Timeout for HTTP probing and response header handshake.
        /// HTTP 探测与握手超时时限 (Header Timeout)。
        /// </summary>
        public TimeSpan HeaderTimeout { get; init; } = TimeSpan.FromSeconds(30);
        
        /// <summary>
        /// Idle timeout while reading from the network stream.
        /// 数据流读取空闲超时时限 (Read Idle Timeout)。
        /// </summary>
        public TimeSpan ReadIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Maximum consecutive retry attempts for a single chunk on transient failures.
        /// 单个 Chunk 遭遇瞬时故障时的最大连续重试次数。
        /// </summary>
        public int MaxConsecutiveRetries { get; init; } = 3;

        /// <summary>
        /// Upper bound for exponential backoff retry delay.
        /// 指数退避重试的最大延迟时限。
        /// </summary>
        public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Buffer size per read/write operation (default: 64 KiB, well-suited for gigabit throughput).
        /// 网络流读取与无锁写入的单块缓冲区大小（默认 64 KiB，适合千兆吞吐）。
        /// </summary>
        public int BufferSize { get; init; } = 1024 * 64;
        
        /// <summary>
        /// Whether to pre-allocate disk space at startup to prevent file fragmentation.
        /// 是否在启动时进行磁盘空间预分配 (Pre-allocation)，防止碎片化。
        /// </summary>
        public bool EnablePreAllocation { get; init; } = true;
        
        /// <summary>
        /// Whether to flush file buffers to physical disk on completion or pause.
        /// 任务完成或暂停时是否强制执行底层物理刷盘 (Flush to Disk)。
        /// </summary>
        public bool FlushToDiskWhenCompleted { get; init; } = true;
        
        /// <summary>
        /// Custom User-Agent request header string.
        /// 自定义请求头中的 User-Agent 字符串。
        /// </summary>
        public string UserAgent { get; init; } = "SuperDownload-dev/1.0";
        
        /// <summary>
        /// Optional HTTP web proxy configuration.
        /// 可选的网络代理配置 (Web Proxy)。
        /// </summary>
        public IWebProxy? Proxy { get; init; }

        /// <summary>
        /// Whether to enable work stealing so idle workers automatically split and take over half of slow active chunks.
        /// 是否启用工作窃取 (Work Stealing)：空闲 Worker 自动从慢速分块拆分并接管一半剩余区间。
        /// </summary>
        public bool EnableWorkStealing { get; init; } = true;

        /// <summary>
        /// Minimum byte size per chunk after a work-stealing split (stealing requires remaining bytes >= 2x this value).
        /// 工作窃取拆分后每个分块的最小字节数（仅当目标分块剩余字节数 >= 2 倍此值时才允许窃取）。
        /// </summary>
        public long MinStealChunkSize { get; init; } = 256 * 1024;
    }
}