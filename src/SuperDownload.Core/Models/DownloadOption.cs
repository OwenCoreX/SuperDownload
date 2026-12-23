using System.Net;
using System.Runtime.InteropServices;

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

    /// <summary>
    /// Controls the HTTP protocol version negotiation strategy.
    /// 控制 HTTP 协议版本协商策略。
    /// </summary>
    public enum HttpVersionMode
    {
        Auto = 0,
        Http11 = 1,
        Http2 = 2,
        Http3 = 3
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
        public string UserAgent { get; init; } = GetDefaultUserAgent();

        /// <summary>
        /// Returns a mainstream Chrome User-Agent string matching the current operating system.
        /// 根据当前操作系统返回配套的主流桌面浏览器（Chrome）User-Agent 字符串。
        /// </summary>
        public static string GetDefaultUserAgent()
        {
            if (OperatingSystem.IsMacOS())
            {
                return "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";
            }

            if (OperatingSystem.IsLinux())
            {
                return RuntimeInformation.OSArchitecture == Architecture.Arm64
                    ? "Mozilla/5.0 (X11; Linux aarch64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36"
                    : "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";
            }

            return "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";
        }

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
        /// Minimum byte size per chunk after a work-stealing split (default: 2 MiB; stealing requires remaining bytes >= 2x this value, i.e., 4 MiB).
        /// 工作窃取拆分后每个分块的最小字节数（默认 2 MiB；仅当目标分块剩余字节数 >= 2 倍此值即 4 MiB 时才允许窃取）。
        /// </summary>
        public long MinStealChunkSize { get; init; } = 2L * 1024 * 1024;

        /// <summary>
        /// Maximum number of concurrently active workers allowed to expand via work stealing during the tail phase (default: 32; 0 disables cap).
        /// 收尾阶段通过工作窃取并发扩张的最大活跃 Worker 上限（默认 32；设为 0 表示不限制），防止高并发下触发小分块窃取风暴。
        /// </summary>
        public int MaxWorkStealConcurrency { get; init; } = 32;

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

        /// <summary>
        /// Per-chunk read idle timeout for multi-threaded chunk streams to rapidly abort zombie TCP connections without waiting for <see cref="ReadIdleTimeout"/>.
        /// 多线程分块流的单块读取空闲超时时限，用于在无需等待全局 <see cref="ReadIdleTimeout"/> 的情况下快速掐断僵尸 TCP 连接。
        /// </summary>
        public TimeSpan ChunkReadTimeout { get; init; } = TimeSpan.FromSeconds(8);

        /// <summary>
        /// Minimum sustained per-chunk throughput in bytes/second (0 disables). If a chunk averages below this for at least <see cref="ChunkReadTimeout"/>, it aborts and reconnects.
        /// 单分块最低持续速率阈值（字节/秒，设为 0 表示禁用）；若某分块持续至少 <see cref="ChunkReadTimeout"/> 仍低于此速率，则自动熔断并换连重试。
        /// </summary>
        public long MinChunkSpeedBytesPerSecond { get; init; } = 32 * 1024;

        /// <summary>
        /// Whether to enable endgame hedged backup requests so idle workers race slow tail straggler chunks.
        /// 是否启用收尾阶段对冲备份请求 (Hedged Requests)，让空闲 Worker 并发竞速慢速尾块以消除长尾卡顿。
        /// </summary>
        public bool EnableHedgedRequests { get; init; } = true;

        /// <summary>
        /// Delay before an idle worker launches a hedged backup request for an active slow tail chunk.
        /// 空闲 Worker 对活跃慢速尾块发起对冲备份请求前的触发等待延迟。
        /// </summary>
        public TimeSpan HedgeTriggerDelay { get; init; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Maximum concurrent hedged backup racers per chunk (clamped to 1..4).
        /// 单个分块允许同时发起的最大对冲备份竞速并发数（自动钳制在 1..4 范围内）。
        /// </summary>
        public int MaxHedgedCopiesPerChunk { get; init; } = 1;

        /// <summary>
        /// Optional additional custom HTTP request headers.
        /// 可选的自定义 HTTP 请求标头集合。
        /// </summary>
        public Dictionary<string, string>? CustomHeaders { get; init; }

        /// <summary>
        /// Optional HTTP Referer request header value.
        /// 可选的 HTTP Referer 请求标头值。
        /// </summary>
        public string? Referer { get; init; }

        /// <summary>
        /// Optional HTTP Cookie request header value.
        /// 可选的 HTTP Cookie 请求标头值。
        /// </summary>
        public string? Cookie { get; init; }

        /// <summary>
        /// Optional HTTP Authorization request header value.
        /// 可选的 HTTP Authorization 请求标头值。
        /// </summary>
        public string? Authorization { get; init; }

        /// <summary>
        /// Maximum download speed limit in bytes per second (0 or negative disables rate limiting).
        /// 最大下载速率限制（字节/秒，0 或负数表示不限速）。
        /// </summary>
        public long MaxBytesPerSecond { get; init; } = 0;

        /// <summary>
        /// Preferred HTTP protocol version negotiation mode.
        /// 首选的 HTTP 协议版本协商模式。
        /// </summary>
        public HttpVersionMode HttpVersionMode { get; init; } = HttpVersionMode.Auto;

        /// <summary>
        /// Whether to bypass TLS/SSL server certificate validation (insecure; use only for self-signed or broken certificates).
        /// 是否忽略 TLS/SSL 服务端证书校验（不安全；仅用于自签名或异常证书场景）。
        /// </summary>
        public bool AllowInsecureTls { get; init; } = false;

        /// <summary>
        /// Whether to automatically probe companion checksum files (e.g. .sha256, SHA256SUMS) when no hash is present in headers/URL.
        /// 当响应头或 URL 未提供预期哈希时，是否自动探测伴随校验文件（如 .sha256、SHA256SUMS）。
        /// </summary>
        public bool AutoProbeCompanionHash { get; init; } = true;

        /// <summary>
        /// Whether to automatically discover equivalent mirrors via RFC 6249 (<c>Link: rel="duplicate"</c>) headers
        /// and companion Metalink files (<c>.meta4</c> / <c>.metalink</c>).
        /// 是否自动通过 RFC 6249 响应头与伴随 Metalink 文件（.meta4 / .metalink）发现并验证等价镜像源。
        /// </summary>
        public bool AutoProbeMetalinkMirrors { get; init; } = true;

        /// <summary>
        /// Whether to asynchronously resolve the physical geographic location of the active download server IP.
        /// 是否异步探测当前下载服务器 IP 的物理地理位置。
        /// </summary>
        public bool EnableServerGeoLookup { get; init; } = true;

        /// <summary>
        /// Maximum wait time in milliseconds for a single server GeoIP lookup before skipping silently (default: 1500 ms).
        /// 单次服务器物理地址（GeoIP）探测的最长等待时间（单位：毫秒，默认 1500），超时后安静跳过，绝不阻塞下载。
        /// </summary>
        public int ServerGeoLookupTimeoutMs { get; init; } = 1500;

        /// <summary>
        /// Whether to enable adaptive worker probing above <see cref="MaxDegreeOfParallelism"/> when throughput scales cleanly.
        /// 是否启用自适应并发探测：在带宽未饱和且无服务端限流时动态试探更高并发数。
        /// </summary>
        public bool EnableAdaptiveWorkers { get; init; } = true;

        /// <summary>
        /// Upper bound for adaptive worker scaling (default: 128, clamped to 1..256).
        /// 自适应并发扩张的最大 Worker 上限（默认 128，自动钳制在 1..256 范围内）。
        /// </summary>
        public int MaxAdaptiveWorkers { get; init; } = 128;

        /// <summary>
        /// Minimum configured <see cref="MaxDegreeOfParallelism"/> required to activate slow-start ramp-up (default: 16).
        /// 触发慢启动爬坡的最小配置并发阈值（默认 16）。
        /// </summary>
        public int SlowStartWorkerThreshold { get; init; } = 16;

        /// <summary>
        /// Initial worker cap when slow-start activates (default: 8, clamped to 1..64) to prevent initial burst bufferbloat or CDN rate-limiting.
        /// 慢启动激活时的初始并发上限（默认 8，自动钳制在 1..64 范围内），防止启动瞬间连接风暴打满路由缓存或触发 CDN 限流。
        /// </summary>
        public int SlowStartInitialWorkers { get; init; } = 8;
    }
}