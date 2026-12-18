using System.Net;

namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Controls how HTTP connections route through proxies or bypass them.
    /// 控制 HTTP 下载连接的代理路由模式。
    /// </summary>
    public enum ProxyMode
    {
        /// <summary>
        /// Use the OS / environment default proxy (follows Windows system proxy or TUN).
        /// 使用操作系统或环境变量默认代理（跟随 Windows 系统代理或 TUN 模式）。
        /// </summary>
        System = 0,

        /// <summary>
        /// Force direct connection: disables system proxy and on Windows binds sockets to the physical NIC
        /// (with direct DNS fallback when Fake-IP is detected) to bypass Clash and TUN virtual adapters.
        /// 强制直连：禁用系统代理，并在 Windows 上绑定物理网卡及直连 DNS 以绕过 Clash 与 TUN 虚拟网卡。
        /// </summary>
        Direct = 1,

        /// <summary>
        /// Route through the explicit proxy specified in <see cref="DownloadOption.Proxy"/>.
        /// 使用 <see cref="DownloadOption.Proxy"/> 中指定的自定义代理。
        /// </summary>
        Custom = 2
    }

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
        /// Proxy routing mode: System (default), Direct (bypasses system proxy &amp; Clash TUN), or Custom.
        /// 代理路由模式：System（默认跟随系统）、Direct（强制直连并绕过 Clash/TUN）、Custom（使用自定义代理）。
        /// </summary>
        public ProxyMode ProxyMode { get; init; } = ProxyMode.System;

        /// <summary>
        /// Optional custom HTTP/SOCKS web proxy configuration (used when <see cref="ProxyMode"/> is Custom, or when non-null with System).
        /// 可选的自定义 HTTP/SOCKS 代理配置（在 ProxyMode 为 Custom 时生效）。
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

        /// <summary>
        /// Whether to apply Exponential Moving Average (EMA) speed smoothing; false reports raw instantaneous speed.
        /// 是否启用指数移动平均 (EMA) 速度平滑；为 false 时直接上报原始瞬时速度。
        /// </summary>
        public bool EnableSpeedSmoothing { get; init; } = true;

        /// <summary>
        /// EMA smoothing factor in (0.05, 1.0]; higher values respond faster to speed changes.
        /// EMA 平滑系数，取值范围 (0.05, 1.0]；数值越大对速度波动响应越灵敏。
        /// </summary>
        public double SpeedSmoothingAlpha { get; init; } = 0.2;

        /// <summary>
        /// Progress and speed sampling interval in milliseconds (clamped to 100..5000).
        /// 进度与网速采样上报间隔（毫秒，自动钳制在 100..5000 范围内）。
        /// </summary>
        public int ProgressReportIntervalMs { get; init; } = 500;

        /// <summary>
        /// Resumable checkpoint persistence interval in seconds (clamped to 1..60).
        /// 断点续传状态定时落盘间隔（秒，自动钳制在 1..60 范围内）。
        /// </summary>
        public int CheckpointSaveIntervalSeconds { get; init; } = 2;

        /// <summary>
        /// Maximum number of HTTP 3xx automatic redirect hops to follow (clamped to 1..30).
        /// 允许自动跟随的最大 HTTP 3xx 重定向跳数（自动钳制在 1..30 范围内）。
        /// </summary>
        public int MaxAutomaticRedirections { get; init; } = 10;

        /// <summary>
        /// Minimum adaptive chunk size in bytes (default: 512 KiB).
        /// 自适应分块策略的最小分块字节数（默认 512 KiB）。
        /// </summary>
        public long MinChunkSize { get; init; } = 512 * 1024;

        /// <summary>
        /// Maximum adaptive chunk size in bytes (default: 32 MiB).
        /// 自适应分块策略的最大分块字节数（默认 32 MiB）。
        /// </summary>
        public long MaxChunkSize { get; init; } = 32L * 1024 * 1024;
    }
}