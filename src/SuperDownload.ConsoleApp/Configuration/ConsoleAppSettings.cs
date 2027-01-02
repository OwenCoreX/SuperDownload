using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using SuperDownload.Core.Models;
using SuperDownload.Core.Strings;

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
        /// Controls the session telemetry footer display mode ("detail" default: 4-category detailed telemetry | "simple": simple 2-row footer).
        /// 控制下载会话底部遥测面板模式（默认 "detail"：四类详细遥测 | "simple"：简洁双行底部栏）。
        /// </summary>
        public string TelemetryMode { get; set; } = "detail";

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
        /// Fallback file naming mode when the actual file name cannot be determined ("short-guid" default | "no-dash-guid" | "standard-guid" | "custom").
        /// All fallback names automatically append ".superdownload.unknown-filetype".
        /// 当无法确定实际文件名时的兜底文件名生成模式（默认 "short-guid" | "no-dash-guid" | "standard-guid" | "custom"）。
        /// 所有兜底文件名都会自动追加 ".superdownload.unknown-filetype" 扩展名。
        /// </summary>
        public string FallbackNameMode { get; set; } = "short-guid";

        /// <summary>
        /// Custom base file name used when <see cref="FallbackNameMode"/> is "custom" (default "download"; ".superdownload.unknown-filetype" is appended automatically).
        /// 当 <see cref="FallbackNameMode"/> 为 "custom" 时使用的自定义基础文件名（默认 "download"，逻辑会自动追加 ".superdownload.unknown-filetype"）。
        /// </summary>
        public string FallbackCustomName { get; set; } = "download";

        /// <summary>
        /// Hex background color for the bottom taskbar (default "#00AFD7", classic htop blue-cyan).
        /// 底部任务栏十六进制背景颜色（默认 "#00AFD7"，经典 htop 蓝青色）。
        /// </summary>
        public string TaskbarColor { get; set; } = UI.UIColors.DefaultTaskbarColorHex;

        /// <summary>
        /// Whether to mirror download progress onto the OS taskbar icon / terminal tab via OSC 9;4 (default true).
        /// 是否通过 OSC 9;4 转义序列将下载进度实时显示在系统任务栏图标 / 终端标签页上（默认 true）。
        /// </summary>
        public bool EnableTaskbarProgress { get; set; } = true;

        /// <summary>
        /// Whether to dynamically update the terminal tab / window title with current view and live download status (default true).
        /// 是否根据当前界面与实时下载状态动态更新终端标签页 / 窗口标题（默认 true）。
        /// </summary>
        public bool EnableTerminalTitle { get; set; } = true;

        /// <summary>
        /// Whether to silently check for application updates in the background on interactive startup (default true).
        /// 是否在交互模式启动时于后台静默检查应用更新（默认 true）。
        /// </summary>
        public bool CheckForUpdatesOnStartup { get; set; } = true;

        /// <summary>
        /// Preferred update channel: "stable" (default) or "prerelease".
        /// 更新通道偏好："stable"（稳定版，默认）或 "prerelease"（含预发布版）。
        /// </summary>
        public string UpdateChannel { get; set; } = "stable";

        public DownloadSettings Download { get; set; } = new();

        /// <summary>
        /// Developer options (hidden from standard UI unless enabled in JSONC).
        /// 开发者选项（默认在界面隐藏，仅通过 JSONC 配置文件开关控制）。
        /// </summary>
        public DeveloperSettings Developer { get; set; } = new();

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
            TelemetryMode = NormalizeTelemetryMode(TelemetryMode),
            HashAlgorithms = HashAlgorithms != null ? [.. HashAlgorithms] : ["SHA256"],
            ServerHashVerifyMode = ServerHashVerifyMode,
            RedownloadConflict = RedownloadConflict,
            FallbackNameMode = NormalizeFallbackNameMode(FallbackNameMode),
            FallbackCustomName = NormalizeFallbackCustomName(FallbackCustomName),
            TaskbarColor = TaskbarColor,
            EnableTaskbarProgress = EnableTaskbarProgress,
            EnableTerminalTitle = EnableTerminalTitle,
            CheckForUpdatesOnStartup = CheckForUpdatesOnStartup,
            UpdateChannel = NormalizeUpdateChannel(UpdateChannel),
            Download = (Download ?? new DownloadSettings()).Clone(),
            Developer = (Developer ?? new DeveloperSettings()).Clone()
        };

        /// <summary>
        /// Converts ConsoleApp settings into a Core <see cref="DownloadOption"/> instance.
        /// 将控制台应用设置转换为 Core 层的 <see cref="DownloadOption"/> 实例。
        /// </summary>
        public DownloadOption ToDownloadOption()
        {
            var d = Download ?? new DownloadSettings();
            int globalLimit = d.GetEffectiveGlobalMaxConcurrencyLimit();
            bool manualStrategy = Developer?.ManualStrategyControl ?? false;
            DownloadStrategy strategy = manualStrategy ? ParseStrategy(d.Strategy) : DownloadStrategy.Auto;
            DownloadStrategy baseline = strategy is DownloadStrategy.Auto or DownloadStrategy.Custom
                ? DownloadStrategy.Conservative
                : strategy;
            var preset = DownloadOption.ForStrategy(baseline);
            var (proxyMode, proxy, _) = ResolveProxy(d);

            DownloadOption option = preset with
            {
                Strategy = strategy,
                GlobalMaxConcurrencyLimit = globalLimit,
                AutoMaxConcurrencyCap = d.AutoMaxConcurrencyCap > 0
                    ? Math.Clamp(d.AutoMaxConcurrencyCap, 1, globalLimit)
                    : 0,
                SlowStartWorkerThreshold = d.SlowStartWorkerThreshold > 0
                    ? Math.Clamp(d.SlowStartWorkerThreshold, 1, globalLimit)
                    : preset.SlowStartWorkerThreshold,
                HeaderTimeout = d.HeaderTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.HeaderTimeoutSeconds)
                    : preset.HeaderTimeout,
                ReadIdleTimeout = d.ReadIdleTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.ReadIdleTimeoutSeconds)
                    : preset.ReadIdleTimeout,
                BufferSize = d.BufferSize >= 4096
                    ? d.BufferSize
                    : preset.BufferSize,
                EnablePreAllocation = d.EnablePreAllocation,
                FlushToDiskWhenCompleted = d.FlushToDiskWhenCompleted,
                UserAgent = !string.IsNullOrWhiteSpace(d.UserAgent)
                    ? d.UserAgent
                    : preset.UserAgent,
                ProxyMode = proxyMode,
                Proxy = proxy,
                EnableSpeedSmoothing = d.EnableSpeedSmoothing,
                SpeedSmoothingAlpha = d.SpeedSmoothingAlpha > 0
                    ? d.SpeedSmoothingAlpha
                    : preset.SpeedSmoothingAlpha,
                ProgressReportIntervalMs = d.ProgressReportIntervalMs >= 100
                    ? d.ProgressReportIntervalMs
                    : preset.ProgressReportIntervalMs,
                CheckpointSaveIntervalSeconds = d.CheckpointSaveIntervalSeconds >= 1
                    ? d.CheckpointSaveIntervalSeconds
                    : preset.CheckpointSaveIntervalSeconds,
                MaxAutomaticRedirections = d.MaxAutomaticRedirections >= 1
                    ? d.MaxAutomaticRedirections
                    : preset.MaxAutomaticRedirections,
                MinChunkSize = d.MinChunkSize >= 4096
                    ? d.MinChunkSize
                    : preset.MinChunkSize,
                MaxBytesPerSecond = d.MaxBytesPerSecond > 0
                    ? d.MaxBytesPerSecond
                    : 0,
                HttpVersionMode = ParseHttpVersionMode(d.HttpVersionMode),
                AutoProbeCompanionHash = d.AutoProbeCompanionHash,
                EnableServerGeoLookup = d.EnableServerGeoLookup,
                ServerGeoLookupTimeoutMs = d.ServerGeoLookupTimeoutMs > 0
                    ? Math.Clamp(d.ServerGeoLookupTimeoutMs, 100, 10000)
                    : preset.ServerGeoLookupTimeoutMs,
                Referer = string.IsNullOrWhiteSpace(d.Referer) ? null : d.Referer.Trim(),
                Cookie = string.IsNullOrWhiteSpace(d.Cookie) ? null : d.Cookie.Trim(),
                Authorization = string.IsNullOrWhiteSpace(d.Authorization) ? null : d.Authorization.Trim(),
                CustomHeaders = d.CustomHeaders is { Count: > 0 }
                    ? new Dictionary<string, string>(d.CustomHeaders, StringComparer.OrdinalIgnoreCase)
                    : null,
                AllowInsecureTls = d.AllowInsecureTls,
                FallbackNameMode = ParseFallbackNameMode(FallbackNameMode),
                FallbackCustomName = NormalizeFallbackCustomName(FallbackCustomName)
            };

            if (strategy != DownloadStrategy.Custom)
            {
                return option;
            }

            return option with
            {
                MaxDegreeOfParallelism = d.MaxDegreeOfParallelism > 0
                    ? Math.Clamp(d.MaxDegreeOfParallelism, 1, globalLimit)
                    : preset.MaxDegreeOfParallelism,
                EnableAdaptiveWorkers = d.EnableAdaptiveWorkers,
                MaxAdaptiveWorkers = d.MaxAdaptiveWorkers > 0
                    ? Math.Clamp(d.MaxAdaptiveWorkers, 1, globalLimit)
                    : preset.MaxAdaptiveWorkers,
                MaxConsecutiveRetries = d.MaxConsecutiveRetries >= 0
                    ? d.MaxConsecutiveRetries
                    : preset.MaxConsecutiveRetries,
                MaxRetryDelay = d.MaxRetryDelaySeconds > 0
                    ? TimeSpan.FromSeconds(d.MaxRetryDelaySeconds)
                    : preset.MaxRetryDelay,
                MaxChunkSize = d.MaxChunkSize >= d.MinChunkSize
                    ? d.MaxChunkSize
                    : preset.MaxChunkSize,
                EnableWorkStealing = d.EnableWorkStealing,
                MinStealChunkSize = d.MinStealChunkSize > 0
                    ? d.MinStealChunkSize
                    : preset.MinStealChunkSize,
                ChunkReadTimeout = d.ChunkReadTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.ChunkReadTimeoutSeconds)
                    : preset.ChunkReadTimeout,
                MinChunkSpeedBytesPerSecond = d.MinChunkSpeedBytesPerSecond >= 0
                    ? d.MinChunkSpeedBytesPerSecond
                    : preset.MinChunkSpeedBytesPerSecond,
                EnableHedgedRequests = d.EnableHedgedRequests,
                HedgeTriggerDelay = d.HedgeTriggerDelaySeconds > 0
                    ? TimeSpan.FromSeconds(d.HedgeTriggerDelaySeconds)
                    : preset.HedgeTriggerDelay,
                MaxHedgedCopiesPerChunk = d.MaxHedgedCopiesPerChunk >= 1
                    ? d.MaxHedgedCopiesPerChunk
                    : preset.MaxHedgedCopiesPerChunk
            };
        }

        public static string NormalizeTelemetryMode(string? rawMode) => rawMode?.Trim().ToLowerInvariant() switch
        {
            "simple" or "compact" => "simple",
            _ => "detail"
        };

        public static string NormalizeUpdateChannel(string? rawChannel) => rawChannel?.Trim().ToLowerInvariant() switch
        {
            "prerelease" or "pre-release" or "pre" => "prerelease",
            _ => "stable"
        };

        public static FallbackNameMode ParseFallbackNameMode(string? rawMode) => rawMode?.Trim().ToLowerInvariant() switch
        {
            "no-dash-guid" or "nodashguid" or "no_dash_guid" => Core.Strings.FallbackNameMode.NoDashGuid,
            "standard-guid" or "standardguid" or "standard_guid" => Core.Strings.FallbackNameMode.StandardGuid,
            "custom" => Core.Strings.FallbackNameMode.Custom,
            _ => Core.Strings.FallbackNameMode.ShortGuid
        };

        public static string NormalizeFallbackNameMode(string? rawMode) => ParseFallbackNameMode(rawMode) switch
        {
            Core.Strings.FallbackNameMode.NoDashGuid => "no-dash-guid",
            Core.Strings.FallbackNameMode.StandardGuid => "standard-guid",
            Core.Strings.FallbackNameMode.Custom => "custom",
            _ => "short-guid"
        };

        public static string NormalizeFallbackCustomName(string? rawName) =>
            string.IsNullOrWhiteSpace(rawName) ? "download" : rawName.Trim();

        public static DownloadStrategy ParseStrategy(string? rawStrategy) => rawStrategy?.Trim().ToLowerInvariant() switch
        {
            "auto" => DownloadStrategy.Auto,
            "ultra-conservative" or "ultraconservative" or "ultra_conservative" => DownloadStrategy.UltraConservative,
            "conservative" => DownloadStrategy.Conservative,
            "aggressive" => DownloadStrategy.Aggressive,
            "ultra-aggressive" or "ultraaggressive" or "ultra_aggressive" => DownloadStrategy.UltraAggressive,
            "custom" => DownloadStrategy.Custom,
            _ => DownloadStrategy.Auto
        };

        public static string NormalizeStrategyKey(string? rawStrategy) => ParseStrategy(rawStrategy) switch
        {
            DownloadStrategy.Auto => "auto",
            DownloadStrategy.UltraConservative => "ultra-conservative",
            DownloadStrategy.Conservative => "conservative",
            DownloadStrategy.Aggressive => "aggressive",
            DownloadStrategy.UltraAggressive => "ultra-aggressive",
            DownloadStrategy.Custom => "custom",
            _ => "auto"
        };

        public static string StrategyToKey(DownloadStrategy strategy) => strategy switch
        {
            DownloadStrategy.Auto => "auto",
            DownloadStrategy.UltraConservative => "ultra-conservative",
            DownloadStrategy.Conservative => "conservative",
            DownloadStrategy.Aggressive => "aggressive",
            DownloadStrategy.UltraAggressive => "ultra-aggressive",
            DownloadStrategy.Custom => "custom",
            _ => "auto"
        };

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

        internal static (ProxyMode Mode, IWebProxy? Proxy, string? DisplayUrl) ResolveProxySettings(DownloadSettings d)
            => ResolveProxy(d);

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
        /// <summary>
        /// Preset download strategy: "auto" (default), "ultra-conservative", "conservative", "aggressive", or "ultra-aggressive".
        /// 预设下载策略："auto"（自动，默认）、"ultra-conservative"（特别保守）、"conservative"（保守）、"aggressive"（激进）、"ultra-aggressive"（特别激进）。
        /// </summary>
        public string Strategy { get; set; } = "auto";

        /// <summary>
        /// Optional user-defined maximum concurrency ceiling ("auto" / 0 = managed by strategy up to <see cref="GlobalMaxConcurrencyLimit"/>; positive integer = hard cap).
        /// 可选的用户级最大并发上限（"auto" 或 0 = 自动，最高不超过全局硬上限；正整数 = 强制并发天花板）。
        /// </summary>
        [JsonConverter(typeof(AutoOrPositiveIntJsonConverter))]
        public int AutoMaxConcurrencyCap { get; set; } = 0;

        /// <summary>
        /// Configurable global hard concurrency ceiling across all strategies (default: 64).
        /// 可配置的全局硬性锁定并发上限（默认 64，所有策略与自适应扩容均不会超过此值）。
        /// </summary>
        public int GlobalMaxConcurrencyLimit { get; set; } = DownloadOption.MaxSupportedConcurrency;

        /// <summary>
        /// Returns the validated global hard concurrency limit (default: 64).
        /// 返回校验后的全局硬性并发上限（默认 64）。
        /// </summary>
        public int GetEffectiveGlobalMaxConcurrencyLimit() => GlobalMaxConcurrencyLimit > 0
            ? Math.Clamp(GlobalMaxConcurrencyLimit, 1, DownloadOption.MaxConfigurableGlobalConcurrencyLimit)
            : DownloadOption.MaxSupportedConcurrency;

        public int MaxDegreeOfParallelism { get; set; } = 32;

        /// <summary>
        /// Whether to dynamically probe and scale active workers up to <see cref="MaxAdaptiveWorkers"/> when throughput improves.
        /// 是否启用自适应并发探测，在吞吐量持续提升时动态扩展活跃 Worker 至 <see cref="MaxAdaptiveWorkers"/>。
        /// </summary>
        public bool EnableAdaptiveWorkers { get; set; } = true;

        /// <summary>
        /// Hard upper bound for adaptive worker scaling (default: 64, hard ceiling: 64).
        /// 自适应 Worker 扩容的硬上限（默认 64，全局硬上限 64）。
        /// </summary>
        public int MaxAdaptiveWorkers { get; set; } = DownloadOption.MaxSupportedConcurrency;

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
            Strategy = Strategy,
            AutoMaxConcurrencyCap = AutoMaxConcurrencyCap,
            GlobalMaxConcurrencyLimit = GlobalMaxConcurrencyLimit,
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

    /// <summary>
    /// JSON converter that accepts "auto", null, 0, or a positive integer (number or numeric string),
    /// and serializes 0 as "auto" and positive integers as JSON numbers.
    /// 支持 "auto"、null、0 或正整数的 JSON 转换器：0 序列化为 "auto"，正整数序列化为数字。
    /// </summary>
    public sealed class AutoOrPositiveIntJsonConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    return reader.TryGetInt32(out int numVal) && numVal > 0 ? numVal : 0;

                case JsonTokenType.String:
                {
                    string? raw = reader.GetString()?.Trim();
                    if (string.IsNullOrEmpty(raw) || raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    {
                        return 0;
                    }

                    return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0
                        ? parsed
                        : 0;
                }

                case JsonTokenType.Null:
                    return 0;

                default:
                    return 0;
            }
        }

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        {
            if (value <= 0)
            {
                writer.WriteStringValue("auto");
            }
            else
            {
                writer.WriteNumberValue(value);
            }
        }
    }

    /// <summary>
    /// Developer-only configuration toggles in JSONC.
    /// 开发者选项配置子模块（在 JSONC 中配置）。
    /// </summary>
    public sealed class DeveloperSettings
    {
        /// <summary>
        /// Enables manual selection of download aggressiveness strategy in UI and configuration (default: false).
        /// 是否打开手动控制下载激进程度策略（默认 false：完全自动调度，不在界面暴露策略选择项）。
        /// </summary>
        public bool ManualStrategyControl { get; set; } = false;

        public DeveloperSettings Clone() => new()
        {
            ManualStrategyControl = ManualStrategyControl
        };
    }
}
