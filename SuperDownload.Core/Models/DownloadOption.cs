using System.Net;

namespace SuperDownload.Core.Models
{
    public sealed record DownloadOption
    {
        /// <summary>
        /// 最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64 以防被服务端限流封锁）
        /// </summary>
        public int MaxDegreeOfParallelism { get; init; } = 32;
        
        /// <summary>
        /// HTTP 探测与握手超时时限 (Header Timeout)
        /// </summary>
        public TimeSpan HeaderTimeout { get; init; } = TimeSpan.FromSeconds(30);
        
        /// <summary>
        /// 数据流读取空闲超时时限 (Read Idle Timeout)
        /// </summary>
        public TimeSpan ReadIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// 单个 Chunk 遭遇故障时的最大重试次数
        /// </summary>
        public int MaxConsecutiveRetries { get; init; } = 3;

        /// <summary>
        /// 指数退避重试的最大延迟时限
        /// </summary>
        public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// 网络流读取与无锁写入的单块缓冲区大小（默认 64 KiB，适合千兆吞吐）
        /// </summary>
        public int BufferSize { get; init; } = 1024 * 64;
        
        /// <summary>
        /// 是否在启动时进行磁盘空间预分配 (Pre-allocation)，防止碎片化
        /// </summary>
        public bool EnablePreAllocation { get; init; } = true;
        
        /// <summary>
        /// 任务完成或暂停时是否强制执行底层物理刷盘 (Flush to Disk)
        /// </summary>
        public bool FlushToDiskWhenCompleted { get; init; } = true;
        
        /// <summary>
        /// 自定义请求头中的 User-Agent 字符串
        /// </summary>
        public string UserAgent { get; init; } = "SuperDownload-dev/1.0";
        
        /// <summary>
        /// 可选的网络代理配置 (Web Proxy)
        /// </summary>
        public IWebProxy? Proxy { get; init; }

        /// <summary>
        /// 是否启用工作窃取 (Work Stealing)：空闲 Worker 自动从慢速分块拆分并接管一半剩余区间
        /// </summary>
        public bool EnableWorkStealing { get; init; } = true;

        /// <summary>
        /// 工作窃取拆分后每个分块的最小字节数（仅当目标分块剩余字节数 >= 2 倍此值时才允许窃取）
        /// </summary>
        public long MinStealChunkSize { get; init; } = 256 * 1024;
    }
}