using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json.Serialization;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Configuration
{
    /// <summary>
    /// Root configuration model for SuperDownload.ConsoleApp (stored in ./config/settings.superdownload.jsonc).
    /// SuperDownload.ConsoleApp 的根配置模型（存储于 ./config/settings.superdownload.jsonc）。
    /// </summary>
    public sealed class ConsoleAppSettings
    {
        public string Language { get; set; } = "system";

        public string SaveDirectory { get; set; } = SaveDirectoryResolver.DefaultKeyword;

        /// <summary>
        /// Controls whether to display the Worker Summary after download completion ("ask", "always", or "never").
        /// 控制任务完成后是否显示工人工作总结（"ask" 询问、"always" 总是、"never" 从不）。
        /// </summary>
        public string WorkerSummaryMode { get; set; } = "ask";

        /// <summary>
        /// Controls whether to save per-download logs to ./Logs ("always" or "never").
        /// 控制是否将每个下载任务的日志保存至 ./Logs 目录（"always" 总是、"never" 从不）。
        /// </summary>
        public string SaveDownloadLog { get; set; } = "always";

        /// <summary>
        /// Controls the performance bar style during download ("htop" default: native htop meter style; "text": purple-bg compact text style).
        /// 控制下载期间系统性能栏的显示风格（默认 "htop"：原生 htop 仪表条风格；"text"：紫色底紧凑文本风格）。
        /// </summary>
        public string PerformanceBarStyle { get; set; } = "htop";

        /// <summary>
        /// Controls the session telemetry footer verbosity ("geek" default: 4-category detailed telemetry | "compact": classic 2-row footer).
        /// 控制下载会话底部遥测面板模式（默认 "geek"：四类详细极客遥测 | "compact"：经典双行紧凑底部栏）。
        /// </summary>
        public string TelemetryMode { get; set; } = "geek";

        /// <summary>
        /// Controls the post-download summary layout ("dual" default | "classic").
        /// 控制下载完成后的总结界面布局（默认 "dual" 双栏布局 | "classic" 经典布局）。
        /// </summary>
        public string SummaryLayout { get; set; } = "dual";

        /// <summary>
        /// Hash algorithms to compute after download completion (supports MD5, SHA1, SHA256, SHA384, SHA512, SHA3-256, SHA3-384, SHA3-512, CRC32, XxHash64; empty [] disables hashing).
        /// 下载完成后自动计算的文件校验哈希算法列表（支持 MD5、SHA1、SHA256、SHA384、SHA512、SHA3-256、SHA3-384、SHA3-512、CRC32、XxHash64；空数组 [] 表示禁用校验）。
        /// </summary>
        public List<string> HashAlgorithms { get; set; } = ["SHA256"];

        /// <summary>
        /// Controls whether server-provided hashes (headers, URL, or companion checksum files) are always computed and verified ("always" default | "never").
        /// 控制当服务器提供哈希（响应头、链接或伴随校验文件）时是否始终计算并验证（默认 "always" 总是 | "never" 从不）。
        /// </summary>
        public string ServerHashVerifyMode { get; set; } = "always";

        /// <summary>
        /// Controls conflict handling when re-downloading an existing completed file ("ask" default | "keep" | "overwrite").
        /// 控制重新下载已存在文件时的冲突处理策略（默认 "ask" 询问 | "keep" 保留并重命名 | "overwrite" 覆盖）。
        /// </summary>
        public string RedownloadConflict { get; set; } = "ask";

        /// <summary>
        /// Hex background color for the bottom taskbar (default "#00AFD7", classic htop blue-cyan).
        /// 底部任务栏十六进制背景颜色（默认 "#00AFD7"，经典 htop 蓝青色）。
        /// </summary>
        public string TaskbarColor { get; set; } = UI.UIColors.DefaultTaskbarColorHex;

        public DownloadSettings Download { get; set; } = new();

        /// <summary>
        /// Creates a deep copy of this <see cref="ConsoleAppSettings"/> instance.
        /// 创建当前 <see cref="ConsoleAppSettings"/> 实例的深拷贝。
        /// </summary>
        public ConsoleAppSettings Clone() => new()
        {
            Language = Language,
            SaveDirectory = SaveDirectory,
            WorkerSummaryMode = WorkerSummaryMode,
            SaveDownloadLog = SaveDownloadLog,
            PerformanceBarStyle = PerformanceBarStyle,
            TelemetryMode = TelemetryMode,
            SummaryLayout = SummaryLayout,
            HashAlgorithms = HashAlgorithms != null ? [.. HashAlgorithms] : ["SHA256"],
            ServerHashVerifyMode = ServerHashVerifyMode,
            RedownloadConflict = RedownloadConflict,
            TaskbarColor = TaskbarColor,
            Download = (Download ?? new DownloadSettings()).Clone()
        };

        /// <summary>
        /// Converts ConsoleApp settings into a Core <see cref="DownloadOption"/> instance.
        /// 将控制台应用设置转换为 Core 层的 <see cref="DownloadOption"/> 实例。
        /// </summary>
        public DownloadOption ToDownloadOption()
        {
            var d = Download ?? new DownloadSettings();
            var defaults = new DownloadOption();
            var (proxyMode, proxy, _) = ResolveProxy(d);

            return new DownloadOption
            {
                MaxDegreeOfParallelism = d.MaxDegreeOfParallelism > 0
                    ? d.MaxDegreeOfParallelism
                    : defaults.MaxDegreeOfParallelism,
                EnableAdaptiveWorkers = d.EnableAdaptiveWorkers,
                MaxAdaptiveWorkers = d.MaxAdaptiveWorkers > 0
                    ? Math.Clamp(d.MaxAdaptiveWorkers, 1, 256)
                    : defaults.MaxAdaptiveWorkers,
                SlowStartWorkerThreshold = d.SlowStartWorkerThreshold > 0
                    ? Math.Clamp(d.SlowStartWorkerThreshold, 1, 256)
                    : defaults.SlowStartWorkerThreshold,
                HeaderTimeout = d.HeaderTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.HeaderTimeoutSeconds)
                    : defaults.HeaderTimeout,
                ReadIdleTimeout = d.ReadIdleTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.ReadIdleTimeoutSeconds)
                    : defaults.ReadIdleTimeout,
                MaxConsecutiveRetries = d.MaxConsecutiveRetries >= 0
                    ? d.MaxConsecutiveRetries
                    : defaults.MaxConsecutiveRetries,
                MaxRetryDelay = d.MaxRetryDelaySeconds > 0
                    ? TimeSpan.FromSeconds(d.MaxRetryDelaySeconds)
                    : defaults.MaxRetryDelay,
                BufferSize = d.BufferSize >= 4096
                    ? d.BufferSize
                    : defaults.BufferSize,
                EnablePreAllocation = d.EnablePreAllocation,
                FlushToDiskWhenCompleted = d.FlushToDiskWhenCompleted,
                UserAgent = !string.IsNullOrWhiteSpace(d.UserAgent)
                    ? d.UserAgent
                    : defaults.UserAgent,
                ProxyMode = proxyMode,
                Proxy = proxy,
                EnableWorkStealing = d.EnableWorkStealing,
                MinStealChunkSize = d.MinStealChunkSize > 0
                    ? d.MinStealChunkSize
                    : defaults.MinStealChunkSize,
                EnableSpeedSmoothing = d.EnableSpeedSmoothing,
                SpeedSmoothingAlpha = d.SpeedSmoothingAlpha > 0
                    ? d.SpeedSmoothingAlpha
                    : defaults.SpeedSmoothingAlpha,
                ProgressReportIntervalMs = d.ProgressReportIntervalMs >= 100
                    ? d.ProgressReportIntervalMs
                    : defaults.ProgressReportIntervalMs,
                CheckpointSaveIntervalSeconds = d.CheckpointSaveIntervalSeconds >= 1
                    ? d.CheckpointSaveIntervalSeconds
                    : defaults.CheckpointSaveIntervalSeconds,
                MaxAutomaticRedirections = d.MaxAutomaticRedirections >= 1
                    ? d.MaxAutomaticRedirections
                    : defaults.MaxAutomaticRedirections,
                MinChunkSize = d.MinChunkSize >= 4096
                    ? d.MinChunkSize
                    : defaults.MinChunkSize,
                MaxChunkSize = d.MaxChunkSize >= d.MinChunkSize
                    ? d.MaxChunkSize
                    : defaults.MaxChunkSize,
                ChunkReadTimeout = d.ChunkReadTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.ChunkReadTimeoutSeconds)
                    : defaults.ChunkReadTimeout,
                MinChunkSpeedBytesPerSecond = d.MinChunkSpeedBytesPerSecond >= 0
                    ? d.MinChunkSpeedBytesPerSecond
                    : defaults.MinChunkSpeedBytesPerSecond,
                EnableHedgedRequests = d.EnableHedgedRequests,
                HedgeTriggerDelay = d.HedgeTriggerDelaySeconds > 0
                    ? TimeSpan.FromSeconds(d.HedgeTriggerDelaySeconds)
                    : defaults.HedgeTriggerDelay,
                MaxHedgedCopiesPerChunk = d.MaxHedgedCopiesPerChunk >= 1
                    ? d.MaxHedgedCopiesPerChunk
                    : defaults.MaxHedgedCopiesPerChunk,
                MaxBytesPerSecond = d.MaxBytesPerSecond > 0
                    ? d.MaxBytesPerSecond
                    : 0,
                HttpVersionMode = ParseHttpVersionMode(d.HttpVersionMode),
                AutoProbeCompanionHash = d.AutoProbeCompanionHash,
                EnableServerGeoLookup = d.EnableServerGeoLookup,
                ServerGeoLookupTimeoutMs = d.ServerGeoLookupTimeoutMs > 0
                    ? Math.Clamp(d.ServerGeoLookupTimeoutMs, 100, 10000)
                    : defaults.ServerGeoLookupTimeoutMs,
                Referer = string.IsNullOrWhiteSpace(d.Referer) ? null : d.Referer.Trim(),
                Cookie = string.IsNullOrWhiteSpace(d.Cookie) ? null : d.Cookie.Trim(),
                Authorization = string.IsNullOrWhiteSpace(d.Authorization) ? null : d.Authorization.Trim(),
                CustomHeaders = d.CustomHeaders is { Count: > 0 }
                    ? new Dictionary<string, string>(d.CustomHeaders, StringComparer.OrdinalIgnoreCase)
                    : null,
                AllowInsecureTls = d.AllowInsecureTls
            };
        }

        private static HttpVersionMode ParseHttpVersionMode(string? rawMode)
        {
            return rawMode?.Trim().ToLowerInvariant() switch
            {
                "http1.1" or "1.1" or "http11" => HttpVersionMode.Http11,
                "http2" or "2" or "h2" => HttpVersionMode.Http2,
                "http3" or "3" or "h3" => HttpVersionMode.Http3,
                _ => HttpVersionMode.Auto
            };
        }

        /// <summary>
        /// Returns a human-readable summary of the active proxy routing mode for UI/logging.
        /// 返回当前生效代理路由模式的可读描述，用于界面与日志展示。
        /// </summary>
        public string DescribeProxyMode(bool isZhCn)
        {
            var (mode, _, displayUrl) = ResolveProxy(Download ?? new DownloadSettings());
            return mode switch
            {
                ProxyMode.Direct => isZhCn ? "Direct（强制直连，绕过 Clash / TUN）" : "Direct (Bypass System Proxy & Clash TUN)",
                ProxyMode.Custom => !string.IsNullOrWhiteSpace(displayUrl)
                    ? (isZhCn ? $"Custom（{displayUrl}）" : $"Custom ({displayUrl})")
                    : (isZhCn ? "Custom（未配置有效代理地址，回退直连）" : "Custom (Invalid/Empty URL, no proxy)"),
                _ => isZhCn ? "System（跟随系统代理）" : "System (OS Default Proxy)"
            };
        }

        private static (ProxyMode Mode, IWebProxy? Proxy, string? DisplayUrl) ResolveProxy(DownloadSettings d)
        {
            string rawMode = d.ProxyMode?.Trim().ToLowerInvariant() ?? string.Empty;
            string rawUrl = d.ProxyUrl?.Trim() ?? string.Empty;

            if (rawMode == "direct" || rawUrl.Equals("direct", StringComparison.OrdinalIgnoreCase))
            {
                return (ProxyMode.Direct, null, null);
            }

            bool wantsCustom = rawMode == "custom" ||
                               (!string.IsNullOrEmpty(rawUrl) && !rawUrl.Equals("system", StringComparison.OrdinalIgnoreCase));

            if (wantsCustom)
            {
                if (TryBuildWebProxy(rawUrl, out IWebProxy? webProxy, out string? safeDisplay))
                {
                    return (ProxyMode.Custom, webProxy, safeDisplay);
                }

                return (ProxyMode.Custom, null, null);
            }

            return (ProxyMode.System, null, null);
        }

        private static bool TryBuildWebProxy(string rawUrl, out IWebProxy? proxy, out string? safeDisplay)
        {
            proxy = null;
            safeDisplay = null;

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return false;
            }

            string candidate = rawUrl.Contains("://", StringComparison.Ordinal)
                ? rawUrl
                : $"http://{rawUrl}";

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            var webProxy = new WebProxy(uri);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                string[] parts = uri.UserInfo.Split(':', 2);
                string user = Uri.UnescapeDataString(parts[0]);
                string pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
                webProxy.Credentials = new NetworkCredential(user, pass);
            }

            // Redact credentials from log display.
            // 日志展示时隐藏代理密码。
            var displayBuilder = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty };
            proxy = webProxy;
            safeDisplay = displayBuilder.Uri.ToString().TrimEnd('/');
            return true;
        }
    }

    /// <summary>
    /// User-facing download options mirroring <see cref="DownloadOption"/> for JSONC serialization.
    /// 面向用户的下载配置项，与 <see cref="DownloadOption"/> 对应并用于 JSONC 序列化。
    /// </summary>
    public sealed class DownloadSettings
    {
        public int MaxDegreeOfParallelism { get; set; } = 32;

        /// <summary>
        /// Whether to dynamically probe and scale active workers up to <see cref="MaxAdaptiveWorkers"/> when throughput improves.
        /// 是否启用自适应并发探测，在吞吐量持续提升时动态扩展活跃 Worker 至 <see cref="MaxAdaptiveWorkers"/>。
        /// </summary>
        public bool EnableAdaptiveWorkers { get; set; } = true;

        /// <summary>
        /// Hard upper bound for adaptive worker scaling (default: 128).
        /// 自适应 Worker 扩容的硬上限（默认 128）。
        /// </summary>
        public int MaxAdaptiveWorkers { get; set; } = 128;

        /// <summary>
        /// Configured worker count threshold at or above which low-cap slow-start is applied before adaptive probing (default: 16).
        /// 触发慢启动的并发配置阈值，当配置并发数大于等于该值时生效（默认 16）。
        /// </summary>
        public int SlowStartWorkerThreshold { get; set; } = 16;

        public int HeaderTimeoutSeconds { get; set; } = 30;

        public int ReadIdleTimeoutSeconds { get; set; } = 60;

        public int MaxConsecutiveRetries { get; set; } = 3;

        public int MaxRetryDelaySeconds { get; set; } = 30;

        public int BufferSize { get; set; } = 1024 * 64;

        public bool EnablePreAllocation { get; set; } = true;

        public bool FlushToDiskWhenCompleted { get; set; } = true;

        public string UserAgent { get; set; } = DownloadOption.GetDefaultUserAgent();

        public string ProxyMode { get; set; } = "system";

        public string? ProxyUrl { get; set; } = null;

        public bool EnableWorkStealing { get; set; } = true;

        public long MinStealChunkSize { get; set; } = 2L * 1024 * 1024;

        public bool EnableSpeedSmoothing { get; set; } = true;

        public double SpeedSmoothingAlpha { get; set; } = 0.2;

        public int ProgressReportIntervalMs { get; set; } = 500;

        public int CheckpointSaveIntervalSeconds { get; set; } = 2;

        public int MaxAutomaticRedirections { get; set; } = 10;

        public long MinChunkSize { get; set; } = 512 * 1024;

        public long MaxChunkSize { get; set; } = 32L * 1024 * 1024;

        public int ChunkReadTimeoutSeconds { get; set; } = 8;

        public long MinChunkSpeedBytesPerSecond { get; set; } = 32 * 1024;

        public bool EnableHedgedRequests { get; set; } = true;

        public int HedgeTriggerDelaySeconds { get; set; } = 5;

        public int MaxHedgedCopiesPerChunk { get; set; } = 1;

        public long MaxBytesPerSecond { get; set; } = 0;

        public string HttpVersionMode { get; set; } = "auto";

        public bool AutoProbeCompanionHash { get; set; } = true;

        /// <summary>
        /// Whether to asynchronously resolve the physical geographic location of the active download server IP (default: true).
        /// 是否启用下载服务器物理地址（GeoIP）探测（默认 true）。
        /// </summary>
        public bool EnableServerGeoLookup { get; set; } = true;

        /// <summary>
        /// Maximum wait time in milliseconds for a single server GeoIP lookup before skipping silently (default: 1500 ms).
        /// 服务器物理地址探测最长等待时间（单位：毫秒，默认 1500），超时即安静跳过，绝不阻塞下载。
        /// </summary>
        public int ServerGeoLookupTimeoutMs { get; set; } = 1500;

        public string? Referer { get; set; } = null;

        public string? Cookie { get; set; } = null;

        public string? Authorization { get; set; } = null;

        public Dictionary<string, string> CustomHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore]
        public bool AllowInsecureTls { get; set; } = false;

        /// <summary>
        /// Creates a deep copy of this <see cref="DownloadSettings"/> instance.
        /// 创建当前 <see cref="DownloadSettings"/> 实例的深拷贝。
        /// </summary>
        public DownloadSettings Clone() => new()
        {
            MaxDegreeOfParallelism = MaxDegreeOfParallelism,
            EnableAdaptiveWorkers = EnableAdaptiveWorkers,
            MaxAdaptiveWorkers = MaxAdaptiveWorkers,
            SlowStartWorkerThreshold = SlowStartWorkerThreshold,
            HeaderTimeoutSeconds = HeaderTimeoutSeconds,
            ReadIdleTimeoutSeconds = ReadIdleTimeoutSeconds,
            MaxConsecutiveRetries = MaxConsecutiveRetries,
            MaxRetryDelaySeconds = MaxRetryDelaySeconds,
            BufferSize = BufferSize,
            EnablePreAllocation = EnablePreAllocation,
            FlushToDiskWhenCompleted = FlushToDiskWhenCompleted,
            UserAgent = UserAgent,
            ProxyMode = ProxyMode,
            ProxyUrl = ProxyUrl,
            EnableWorkStealing = EnableWorkStealing,
            MinStealChunkSize = MinStealChunkSize,
            EnableSpeedSmoothing = EnableSpeedSmoothing,
            SpeedSmoothingAlpha = SpeedSmoothingAlpha,
            ProgressReportIntervalMs = ProgressReportIntervalMs,
            CheckpointSaveIntervalSeconds = CheckpointSaveIntervalSeconds,
            MaxAutomaticRedirections = MaxAutomaticRedirections,
            MinChunkSize = MinChunkSize,
            MaxChunkSize = MaxChunkSize,
            ChunkReadTimeoutSeconds = ChunkReadTimeoutSeconds,
            MinChunkSpeedBytesPerSecond = MinChunkSpeedBytesPerSecond,
            EnableHedgedRequests = EnableHedgedRequests,
            HedgeTriggerDelaySeconds = HedgeTriggerDelaySeconds,
            MaxHedgedCopiesPerChunk = MaxHedgedCopiesPerChunk,
            MaxBytesPerSecond = MaxBytesPerSecond,
            HttpVersionMode = HttpVersionMode,
            AutoProbeCompanionHash = AutoProbeCompanionHash,
            EnableServerGeoLookup = EnableServerGeoLookup,
            ServerGeoLookupTimeoutMs = ServerGeoLookupTimeoutMs,
            Referer = Referer,
            Cookie = Cookie,
            Authorization = Authorization,
            CustomHeaders = CustomHeaders != null
                ? new Dictionary<string, string>(CustomHeaders, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            AllowInsecureTls = AllowInsecureTls
        };
    }
}
