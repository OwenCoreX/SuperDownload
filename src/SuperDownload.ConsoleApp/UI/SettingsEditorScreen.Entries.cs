using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class SettingsEditorScreen
    {
        private static readonly HashSet<string> DeveloperStrategyEntryKeys = new(StringComparer.Ordinal)
        {
            "strategy",
            "maxDegreeOfParallelism",
            "enableAdaptiveWorkers",
            "maxAdaptiveWorkers",
            "maxConsecutiveRetries",
            "maxRetryDelaySeconds",
            "enableWorkStealing",
            "minStealChunkSize",
            "chunkReadTimeoutSeconds",
            "minChunkSpeedBytesPerSecond",
            "enableHedgedRequests",
            "hedgeTriggerDelaySeconds",
            "maxHedgedCopiesPerChunk"
        };

        private static List<SettingEntry> BuildStandardEntries()
        {
            List<SettingEntry> entries = BuildAllDownloadAndRootEntries();
            entries.RemoveAll(e => DeveloperStrategyEntryKeys.Contains(e.Key));
            return entries;
        }

        private static List<SettingEntry> BuildDeveloperEntries(bool includeStrategyControls)
        {
            var entries = new List<SettingEntry>
            {
                MakeBoolEntry(
                    "manualStrategyControl", 2,
                    "Enable manual control over download aggressiveness strategy in UI and configuration (default: false).",
                    "是否打开手动控制下载激进程度策略（默认 false：由引擎全自动调度，不在界面暴露策略选择项）。",
                    s => s.Developer.ManualStrategyControl,
                    (s, v) => s.Developer.ManualStrategyControl = v,
                    sectionName: "developer")
            };

            if (includeStrategyControls)
            {
                List<SettingEntry> all = BuildAllDownloadAndRootEntries();
                foreach (SettingEntry entry in all)
                {
                    if (DeveloperStrategyEntryKeys.Contains(entry.Key))
                    {
                        entries.Add(entry);
                    }
                }
            }

            return entries;
        }

        private static List<SettingEntry> BuildAllDownloadAndRootEntries()
        {
            List<SettingEntry> entries =
            [
                // Root settings
                MakeEnumEntry(
                    "language", 1, ["system", "en-us", "zh-cn", "zh-tw"],
                    "Display language for ConsoleApp (\"system\", \"en-us\", \"zh-cn\", \"zh-tw\").",
                    "控制台应用程序显示语言（\"system\"、\"en-us\"、\"zh-cn\"、\"zh-tw\"）。",
                    s => s.Language, (s, v) => s.Language = v),

                MakeStringEntry(
                    "saveDirectory", 1,
                    "Save directory: \"download\", \"user/download\", absolute path, or F2 to pick via OS dialog.",
                    "保存目录：\"download\"（默认）、\"user/download\"（系统下载目录）、手动输入绝对路径或按 F2 调用系统文件夹选择窗口。",
                    s => s.SaveDirectory, (s, v) => s.SaveDirectory = v, allowEmpty: false, supportsFolderPicker: true),

                MakeEnumEntry(
                    "workerSummaryMode", 1, ["ask", "always", "never"],
                    "Display Worker Summary after completion (\"ask\", \"always\", \"never\").",
                    "下载完成后是否显示工人工作总结（\"ask\" 询问、\"always\" 总是、\"never\" 从不）。",
                    s => s.WorkerSummaryMode, (s, v) => s.WorkerSummaryMode = v),

                MakeEnumEntry(
                    "saveDownloadLog", 1, ["always", "never"],
                    "Save per-download IDE-friendly log files into ./Logs (\"always\", \"never\").",
                    "是否将每个下载任务的日志保存至 ./Logs 目录（\"always\" 总是、\"never\" 从不）。",
                    s => s.SaveDownloadLog, (s, v) => s.SaveDownloadLog = v),

                MakeEnumEntry(
                    "telemetryMode", 1, ["detail", "simple"],
                    "Session telemetry footer display mode (\"detail\" 4-category detailed, \"simple\" 2-row simple).",
                    "下载会话底部遥测面板模式（\"detail\" 四类详细遥测、\"simple\" 简洁双行模式）。",
                    s => ConsoleAppSettings.NormalizeTelemetryMode(s.TelemetryMode),
                    (s, v) => s.TelemetryMode = ConsoleAppSettings.NormalizeTelemetryMode(v)),

                new SettingEntry
                {
                    Key = "hashAlgorithms",
                    IndentLevel = 1,
                    Kind = SettingKind.StringArray,
                    EnComment = "Hash algorithms computed after download (comma-separated, empty disables: MD5, SHA1, SHA256, SHA384, SHA512, SHA3-256, SHA3-384, SHA3-512, CRC32, XxHash64).",
                    ZhComment = "下载完成后计算的校验哈希算法（逗号分隔，留空禁用：MD5, SHA1, SHA256, SHA384, SHA512, SHA3-256, SHA3-384, SHA3-512, CRC32, XxHash64）。",
                    GetEditText = s => string.Join(", ", s.HashAlgorithms ?? []),
                    GetDisplayToken = s => JsonSerializer.Serialize(s.HashAlgorithms ?? []),
                    IsNullValue = _ => false,
                    ToggleOrCycle = _ => { },
                    TryApplyText = (s, raw, str) =>
                    {
                        string trimmed = raw.Trim().Trim('[', ']');
                        if (string.IsNullOrWhiteSpace(trimmed))
                        {
                            s.HashAlgorithms = [];
                            return null;
                        }

                        var parsed = new List<string>();
                        foreach (string part in trimmed.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
                        {
                            string clean = part.Trim().Trim('"', '\'');
                            string? canonical = SupportedHashAlgorithms.FirstOrDefault(a => a.Equals(clean, StringComparison.OrdinalIgnoreCase));
                            if (canonical == null)
                            {
                                return str.SettingsEditorValidationInvalidHash(clean);
                            }

                            if (!parsed.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                            {
                                parsed.Add(canonical);
                            }
                        }

                        s.HashAlgorithms = parsed;
                        return null;
                    },
                    HasChanged = (a, b) => !(a.HashAlgorithms ?? []).SequenceEqual(b.HashAlgorithms ?? [], StringComparer.OrdinalIgnoreCase)
                },

                MakeEnumEntry(
                    "serverHashVerifyMode", 1, ["always", "never"],
                    "Whether to always compute and verify server-provided hashes (\"always\", \"never\").",
                    "当服务器提供哈希时是否始终计算并验证（\"always\" 总是、\"never\" 从不）。",
                    s => s.ServerHashVerifyMode, (s, v) => s.ServerHashVerifyMode = v),

                MakeEnumEntry(
                    "redownloadConflict", 1, ["ask", "keep", "overwrite"],
                    "Conflict handling when re-downloading an existing file (\"ask\", \"keep\", \"overwrite\").",
                    "重新下载已存在文件时的冲突策略（\"ask\" 询问、\"keep\" 保留重命名、\"overwrite\" 覆盖）。",
                    s => s.RedownloadConflict, (s, v) => s.RedownloadConflict = v),

                new SettingEntry
                {
                    Key = "taskbarColor",
                    IndentLevel = 1,
                    Kind = SettingKind.String,
                    EnComment = "Hex background color for the bottom taskbar (e.g. \"#00AFD7\").",
                    ZhComment = "底部任务栏十六进制背景颜色（默认 \"#00AFD7\"，支持 #RRGGBB 格式）。",
                    GetEditText = s => UIColors.NormalizeHexRgb(s.TaskbarColor),
                    GetDisplayToken = s => JsonSerializer.Serialize(UIColors.NormalizeHexRgb(s.TaskbarColor)),
                    IsNullValue = _ => false,
                    ToggleOrCycle = _ => { },
                    TryApplyText = (s, raw, str) =>
                    {
                        if (!UIColors.TryParseHexRgb(raw, out _))
                        {
                            return str.T(
                                "Invalid hex color. Expected #RRGGBB (e.g. #00AFD7).",
                                "无效的十六进制颜色，格式应为 #RRGGBB（例如 #00AFD7）。",
                                "無效的十六進位顏色，格式應為 #RRGGBB（例如 #00AFD7）。");
                        }

                        s.TaskbarColor = UIColors.NormalizeHexRgb(raw);
                        UIColors.ApplyTaskbarColor(s.TaskbarColor);
                        return null;
                    },
                    HasChanged = (a, b) => !string.Equals(
                        UIColors.NormalizeHexRgb(a.TaskbarColor),
                        UIColors.NormalizeHexRgb(b.TaskbarColor),
                        StringComparison.OrdinalIgnoreCase)
                },

                MakeBoolEntry(
                    "enableTaskbarProgress", 1,
                    "Mirror download progress onto the OS taskbar icon / terminal tab via OSC 9;4 (default: true).",
                    "是否通过 OSC 9;4 将下载进度同步显示到系统任务栏图标 / 终端标签页（默认 true）。",
                    s => s.EnableTaskbarProgress, (s, v) => s.EnableTaskbarProgress = v),

                MakeBoolEntry(
                    "enableTerminalTitle", 1,
                    "Dynamically update the terminal tab / window title with current view and download progress (default: true).",
                    "是否根据当前界面与实时下载进度动态更新终端标签页 / 窗口标题（默认 true）。",
                    s => s.EnableTerminalTitle, (s, v) => s.EnableTerminalTitle = v),

                // Nested download.* settings
                new SettingEntry
                {
                    Key = "autoMaxConcurrencyCap",
                    IndentLevel = 2,
                    Kind = SettingKind.Int,
                    EnComment = "Maximum concurrency ceiling (\"auto\" = automatic, capped by globalMaxConcurrencyLimit).",
                    ZhComment = "最大并发上限（\"auto\" = 自动，受全局硬上限约束）。",
                    GetEditText = s => s.Download.AutoMaxConcurrencyCap <= 0
                        ? "auto"
                        : s.Download.AutoMaxConcurrencyCap.ToString(CultureInfo.InvariantCulture),
                    GetDisplayToken = s => s.Download.AutoMaxConcurrencyCap <= 0
                        ? "\"auto\""
                        : s.Download.AutoMaxConcurrencyCap.ToString(CultureInfo.InvariantCulture),
                    IsNullValue = _ => false,
                    ToggleOrCycle = _ => { },
                    TryApplyText = (s, raw, str) =>
                    {
                        string trimmed = raw.Trim().Trim('"');
                        if (string.IsNullOrEmpty(trimmed) ||
                            trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase) ||
                            trimmed == "0")
                        {
                            s.Download.AutoMaxConcurrencyCap = 0;
                            return null;
                        }

                        int globalLimit = s.Download.GetEffectiveGlobalMaxConcurrencyLimit();
                        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) || val < 0)
                        {
                            return str.T(
                                $"Enter \"auto\" or a positive integer (1..{globalLimit})",
                                $"请输入 \"auto\" 或正整数（1..{globalLimit}）",
                                $"請輸入 \"auto\" 或正整數（1..{globalLimit}）");
                        }

                        s.Download.AutoMaxConcurrencyCap = Math.Clamp(val, 1, globalLimit);
                        return null;
                    },
                    HasChanged = (a, b) => a.Download.AutoMaxConcurrencyCap != b.Download.AutoMaxConcurrencyCap
                },

                MakeIntEntry(
                    "globalMaxConcurrencyLimit", 2, 1,
                    "Global hard concurrency limit across all modes (default: 64).",
                    "全局硬性锁定并发上限（默认 64，所有模式均不得超过此值）。",
                    s => s.Download.GetEffectiveGlobalMaxConcurrencyLimit(),
                    (s, v) =>
                    {
                        int clamped = Math.Clamp(v, 1, Core.Models.DownloadOption.MaxConfigurableGlobalConcurrencyLimit);
                        s.Download.GlobalMaxConcurrencyLimit = clamped;
                        if (s.Download.AutoMaxConcurrencyCap > clamped)
                        {
                            s.Download.AutoMaxConcurrencyCap = clamped;
                        }
                    }),

                MakeEnumEntry(
                    "strategy", 2, ["auto", "ultra-conservative", "conservative", "aggressive", "ultra-aggressive", "custom"],
                    "Preset download strategy (\"auto\", \"ultra-conservative\", \"conservative\", \"aggressive\", \"ultra-aggressive\", \"custom\").",
                    "预设下载策略（\"auto\" 自动、\"ultra-conservative\" 特别保守、\"conservative\" 保守、\"aggressive\" 激进、\"ultra-aggressive\" 特别激进、\"custom\" 自定义）。",
                    s => ConsoleAppSettings.NormalizeStrategyKey(s.Download.Strategy),
                    (s, v) => s.Download.Strategy = v),

                MakeIntEntry(
                    "maxDegreeOfParallelism", 2, 1,
                    "Maximum concurrent workers (recommended: 16-32, suggested cap: 64).",
                    "最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64）。",
                    s => s.Download.MaxDegreeOfParallelism, (s, v) => s.Download.MaxDegreeOfParallelism = v),

                MakeBoolEntry(
                    "enableAdaptiveWorkers", 2,
                    "Enable adaptive worker probing to scale concurrency upward when throughput improves (default: true).",
                    "启用自适应并发探测：吞吐持续提升时自动递增 Worker，遇瓶颈或 429/503 自动回退锁定（默认 true）。",
                    s => s.Download.EnableAdaptiveWorkers, (s, v) => s.Download.EnableAdaptiveWorkers = v),

                MakeIntEntry(
                    "maxAdaptiveWorkers", 2, 1,
                    "Hard upper cap for adaptive worker scaling (default: 64, capped by globalMaxConcurrencyLimit).",
                    "自适应 Worker 扩容的硬上限（默认 64，受全局并发硬上限约束）。",
                    s => s.Download.MaxAdaptiveWorkers,
                    (s, v) => s.Download.MaxAdaptiveWorkers = Math.Clamp(v, 1, s.Download.GetEffectiveGlobalMaxConcurrencyLimit())),

                MakeIntEntry(
                    "slowStartWorkerThreshold", 2, 1,
                    "Configured worker count threshold at or above which low-cap slow-start is applied (default: 16).",
                    "触发慢启动的并发配置阈值，当配置并发数 >= 该值时从低并发平稳爬坡（默认 16）。",
                    s => s.Download.SlowStartWorkerThreshold, (s, v) => s.Download.SlowStartWorkerThreshold = v),

                MakeIntEntry(
                    "headerTimeoutSeconds", 2, 1,
                    "Timeout in seconds for HTTP probing and response header handshake.",
                    "HTTP 探测与响应头握手超时时限（单位：秒）。",
                    s => s.Download.HeaderTimeoutSeconds, (s, v) => s.Download.HeaderTimeoutSeconds = v),

                MakeIntEntry(
                    "readIdleTimeoutSeconds", 2, 1,
                    "Idle timeout in seconds while reading from the network stream (default: 60).",
                    "网络数据流读取空闲超时时限（单位：秒，默认 60 秒）。",
                    s => s.Download.ReadIdleTimeoutSeconds, (s, v) => s.Download.ReadIdleTimeoutSeconds = v),

                MakeIntEntry(
                    "maxConsecutiveRetries", 2, 0,
                    "Maximum consecutive retry attempts for a single chunk on transient failures.",
                    "单个分块遭遇瞬时故障时的最大连续重试次数。",
                    s => s.Download.MaxConsecutiveRetries, (s, v) => s.Download.MaxConsecutiveRetries = v),

                MakeIntEntry(
                    "maxRetryDelaySeconds", 2, 1,
                    "Upper bound in seconds for exponential backoff retry delay.",
                    "指数退避重试的最大延迟时限（单位：秒）。",
                    s => s.Download.MaxRetryDelaySeconds, (s, v) => s.Download.MaxRetryDelaySeconds = v),

                MakeIntEntry(
                    "bufferSize", 2, 4096,
                    "Buffer size in bytes per read/write operation (default: 65536 = 64 KiB).",
                    "网络流读取与写入的单块缓冲区大小（单位：字节，默认 65536 = 64 KiB）。",
                    s => s.Download.BufferSize, (s, v) => s.Download.BufferSize = v),

                MakeBoolEntry(
                    "enablePreAllocation", 2,
                    "Pre-allocate disk space at startup to prevent file fragmentation.",
                    "启动时进行磁盘空间预分配，防止文件碎片化。",
                    s => s.Download.EnablePreAllocation, (s, v) => s.Download.EnablePreAllocation = v),

                MakeBoolEntry(
                    "flushToDiskWhenCompleted", 2,
                    "Flush file buffers to physical disk on completion or pause.",
                    "任务完成或暂停时强制执行底层物理刷盘。",
                    s => s.Download.FlushToDiskWhenCompleted, (s, v) => s.Download.FlushToDiskWhenCompleted = v),

                MakeStringEntry(
                    "userAgent", 2,
                    "Custom User-Agent request header string.",
                    "自定义请求头中的 User-Agent 字符串。",
                    s => s.Download.UserAgent, (s, v) => s.Download.UserAgent = v, allowEmpty: false),

                MakeEnumEntry(
                    "proxyMode", 2, ["system", "direct", "custom"],
                    "Proxy mode: \"system\" (OS default), \"direct\" (bypass proxy/TUN), or \"custom\".",
                    "代理模式：\"system\"（跟随系统）、\"direct\"（强制直连）、\"custom\"（自定义代理）。",
                    s => s.Download.ProxyMode, (s, v) => s.Download.ProxyMode = v),

                MakeNullableStringEntry(
                    "proxyUrl", 2,
                    "Custom proxy URL when proxyMode is \"custom\" (e.g. \"http://127.0.0.1:7890\"), or empty/null.",
                    "自定义代理地址（如 \"http://127.0.0.1:7890\" 或 \"socks5://127.0.0.1:7891\"；留空或 null 表示无）。",
                    s => s.Download.ProxyUrl, (s, v) => s.Download.ProxyUrl = v),

                MakeBoolEntry(
                    "enableWorkStealing", 2,
                    "Enable work stealing so idle workers split and help slow active chunks.",
                    "启用工作窃取：空闲 Worker 自动拆分并接管慢速分块的一半剩余区间。",
                    s => s.Download.EnableWorkStealing, (s, v) => s.Download.EnableWorkStealing = v),

                MakeLongEntry(
                    "minStealChunkSize", 2, 1024,
                    "Minimum byte size per chunk after a work-stealing split (default: 524288 = 512 KiB).",
                    "工作窃取拆分后每个分块的最小字节数（默认 524288 = 512 KiB）。",
                    s => s.Download.MinStealChunkSize, (s, v) => s.Download.MinStealChunkSize = v),

                MakeBoolEntry(
                    "enableSpeedSmoothing", 2,
                    "Apply Exponential Moving Average (EMA) smoothing to reported download speed.",
                    "对实时下载速度启用指数移动平均（EMA）平滑处理，减少速度跳变。",
                    s => s.Download.EnableSpeedSmoothing, (s, v) => s.Download.EnableSpeedSmoothing = v),

                MakeDoubleEntry(
                    "speedSmoothingAlpha", 2, 0.0, 1.0,
                    "EMA smoothing factor alpha in (0, 1]; smaller values are smoother (default: 0.2).",
                    "EMA 速度平滑系数 alpha，范围 (0, 1]；值越小越平滑（默认 0.2）。",
                    s => s.Download.SpeedSmoothingAlpha, (s, v) => s.Download.SpeedSmoothingAlpha = v),

                MakeIntEntry(
                    "progressReportIntervalMs", 2, 50,
                    "Interval in milliseconds between progress updates (default: 500 ms).",
                    "下载进度事件上报的时间间隔（单位：毫秒，默认 500 毫秒）。",
                    s => s.Download.ProgressReportIntervalMs, (s, v) => s.Download.ProgressReportIntervalMs = v),

                MakeIntEntry(
                    "checkpointSaveIntervalSeconds", 2, 1,
                    "Interval in seconds between periodic checkpoint saves (default: 2 s).",
                    "断点续传校验文件周期性落盘间隔（单位：秒，默认 2 秒）。",
                    s => s.Download.CheckpointSaveIntervalSeconds, (s, v) => s.Download.CheckpointSaveIntervalSeconds = v),

                MakeIntEntry(
                    "maxAutomaticRedirections", 2, 0,
                    "Maximum number of HTTP 3xx redirections followed automatically (default: 10).",
                    "单次请求允许自动跟随的最大 HTTP 3xx 重定向次数（默认 10 次）。",
                    s => s.Download.MaxAutomaticRedirections, (s, v) => s.Download.MaxAutomaticRedirections = v),

                MakeLongEntry(
                    "minChunkSize", 2, 4096,
                    "Minimum chunk size in bytes for multi-threaded splitting (default: 524288 = 512 KiB).",
                    "多线程分块策略的最小分块字节数（默认 524288 = 512 KiB）。",
                    s => s.Download.MinChunkSize, (s, v) => s.Download.MinChunkSize = v),

                MakeLongEntry(
                    "maxChunkSize", 2, 4096,
                    "Maximum chunk size in bytes for multi-threaded splitting (default: 33554432 = 32 MiB).",
                    "多线程分块策略的最大分块字节数（默认 33554432 = 32 MiB）。",
                    s => s.Download.MaxChunkSize, (s, v) => s.Download.MaxChunkSize = v),

                MakeIntEntry(
                    "chunkReadTimeoutSeconds", 2, 1,
                    "Per-chunk read idle timeout in seconds to rapidly abort zombie TCP connections (default: 8 s).",
                    "多线程单分块读取空闲超时时限（单位：秒，默认 8 秒），用于快速掐断僵尸 TCP 连接。",
                    s => s.Download.ChunkReadTimeoutSeconds, (s, v) => s.Download.ChunkReadTimeoutSeconds = v),

                MakeLongEntry(
                    "minChunkSpeedBytesPerSecond", 2, 0,
                    "Minimum sustained per-chunk throughput in bytes/sec (default: 32768 = 32 KiB/s; 0 disables).",
                    "单分块最低持续速率阈值（单位：字节/秒，默认 32768 = 32 KiB/s；设为 0 表示禁用）。",
                    s => s.Download.MinChunkSpeedBytesPerSecond, (s, v) => s.Download.MinChunkSpeedBytesPerSecond = v),

                MakeBoolEntry(
                    "enableHedgedRequests", 2,
                    "Enable endgame hedged backup requests so idle workers race slow tail chunks (default: true).",
                    "启用收尾阶段对冲备份请求，让空闲 Worker 并发竞速慢速尾块以消除长尾卡顿（默认 true）。",
                    s => s.Download.EnableHedgedRequests, (s, v) => s.Download.EnableHedgedRequests = v),

                MakeIntEntry(
                    "hedgeTriggerDelaySeconds", 2, 1,
                    "Delay in seconds before an idle worker launches a hedged backup request for a slow tail chunk (default: 3 s).",
                    "空闲 Worker 对慢速尾块发起对冲备份请求前的触发等待延迟（单位：秒，默认 3 秒）。",
                    s => s.Download.HedgeTriggerDelaySeconds, (s, v) => s.Download.HedgeTriggerDelaySeconds = v),

                MakeIntEntry(
                    "maxHedgedCopiesPerChunk", 2, 1,
                    "Maximum concurrent hedged backup racers per chunk (clamped to 1..4, default: 2).",
                    "单个分块允许同时发起的最大对冲备份竞速并发数（自动钳制在 1..4 范围内，默认 2）。",
                    s => s.Download.MaxHedgedCopiesPerChunk, (s, v) => s.Download.MaxHedgedCopiesPerChunk = v),

                MakeLongEntry(
                    "maxBytesPerSecond", 2, 0,
                    "Global download speed limit in bytes/sec (0 = unlimited).",
                    "全局下载速率上限（单位：字节/秒，0 表示不限速）。",
                    s => s.Download.MaxBytesPerSecond, (s, v) => s.Download.MaxBytesPerSecond = v),

                MakeEnumEntry(
                    "httpVersionMode", 2, ["auto", "http3", "http2", "http1.1"],
                    "Preferred HTTP protocol version mode: \"auto\", \"http3\", \"http2\", or \"http1.1\".",
                    "首选 HTTP 协议版本协商模式：\"auto\"、\"http3\"、\"http2\" 或 \"http1.1\"。",
                    s => s.Download.HttpVersionMode, (s, v) => s.Download.HttpVersionMode = v),

                MakeBoolEntry(
                    "autoProbeCompanionHash", 2,
                    "Automatically probe companion checksum files (e.g. .sha256, SHA256SUMS) when no hash is in headers/URL.",
                    "当响应头与链接均未提供预期哈希时，自动探测伴随校验文件（如 .sha256、SHA256SUMS）。",
                    s => s.Download.AutoProbeCompanionHash, (s, v) => s.Download.AutoProbeCompanionHash = v),

                MakeNullableStringEntry(
                    "referer", 2,
                    "Optional default HTTP Referer header value, or empty/null.",
                    "可选的默认 HTTP Referer 请求头（留空或 null 表示不设置）。",
                    s => s.Download.Referer, (s, v) => s.Download.Referer = v),

                MakeNullableStringEntry(
                    "cookie", 2,
                    "Optional default HTTP Cookie header value, or empty/null.",
                    "可选的默认 HTTP Cookie 请求头（留空或 null 表示不设置）。",
                    s => s.Download.Cookie, (s, v) => s.Download.Cookie = v),

                MakeNullableStringEntry(
                    "authorization", 2,
                    "Optional default HTTP Authorization header value (e.g. \"Bearer <token>\"), or empty/null.",
                    "可选的默认 HTTP Authorization 认证头（如 \"Bearer <token>\"；留空或 null 表示不设置）。",
                    s => s.Download.Authorization, (s, v) => s.Download.Authorization = v)
            ];

            return entries;
        }

        private static SettingEntry MakeBoolEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, bool> getter,
            Action<ConsoleAppSettings, bool> setter,
            string? sectionName = null) => new()
            {
                Key = key,
                IndentLevel = indent,
                SectionName = sectionName ?? (indent == 2 ? "download" : null),
                Kind = SettingKind.Bool,
                EnComment = en,
                ZhComment = zh,
                GetEditText = s => getter(s) ? "true" : "false",
                GetDisplayToken = s => getter(s) ? "true" : "false",
                IsNullValue = _ => false,
                ToggleOrCycle = s => setter(s, !getter(s)),
                TryApplyText = (s, raw, _) =>
                {
                    if (bool.TryParse(raw.Trim(), out bool val))
                    {
                        setter(s, val);
                        return null;
                    }

                    return "true / false";
                },
                HasChanged = (a, b) => getter(a) != getter(b)
            };

        private static SettingEntry MakeEnumEntry(
            string key,
            int indent,
            string[] options,
            string en,
            string zh,
            Func<ConsoleAppSettings, string> getter,
            Action<ConsoleAppSettings, string> setter) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.Enum,
                EnumOptions = options,
                EnComment = en,
                ZhComment = zh,
                GetEditText = getter,
                GetDisplayToken = s => JsonSerializer.Serialize(getter(s)),
                IsNullValue = _ => false,
                ToggleOrCycle = s => setter(s, CycleOption(getter(s), options)),
                TryApplyText = (s, raw, _) =>
                {
                    string trimmed = raw.Trim().Trim('"');
                    string? matched = options.FirstOrDefault(o => o.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                    if (matched == null)
                    {
                        return string.Join(" / ", options);
                    }

                    setter(s, matched);
                    return null;
                },
                HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.OrdinalIgnoreCase)
            };

        private static SettingEntry MakeStringEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, string> getter,
            Action<ConsoleAppSettings, string> setter,
            bool allowEmpty,
            bool supportsFolderPicker = false) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.String,
                SupportsFolderPicker = supportsFolderPicker,
                EnComment = en,
                ZhComment = zh,
                GetEditText = getter,
                GetDisplayToken = s => JsonSerializer.Serialize(getter(s)),
                IsNullValue = _ => false,
                ToggleOrCycle = _ => { },
                TryApplyText = (s, raw, str) =>
                {
                    string trimmed = raw.Trim();
                    if (!allowEmpty && string.IsNullOrWhiteSpace(trimmed))
                    {
                        return str.IsZhCn ? "不能为空" : "Cannot be empty";
                    }

                    setter(s, trimmed);
                    return null;
                },
                HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.Ordinal)
            };

        private static SettingEntry MakeNullableStringEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, string?> getter,
            Action<ConsoleAppSettings, string?> setter) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.NullableString,
                EnComment = en,
                ZhComment = zh,
                GetEditText = s => getter(s) ?? string.Empty,
                GetDisplayToken = s => getter(s) == null ? "null" : JsonSerializer.Serialize(getter(s)),
                IsNullValue = s => getter(s) == null,
                ToggleOrCycle = _ => { },
                TryApplyText = (s, raw, _) =>
                {
                    string trimmed = raw.Trim();
                    if (string.IsNullOrEmpty(trimmed) || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
                    {
                        setter(s, null);
                    }
                    else
                    {
                        setter(s, trimmed);
                    }

                    return null;
                },
                HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.Ordinal)
            };

        private static SettingEntry MakeIntEntry(
            string key,
            int indent,
            int minValue,
            string en,
            string zh,
            Func<ConsoleAppSettings, int> getter,
            Action<ConsoleAppSettings, int> setter) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.Int,
                EnComment = en,
                ZhComment = zh,
                GetEditText = s => getter(s).ToString(CultureInfo.InvariantCulture),
                GetDisplayToken = s => getter(s).ToString(CultureInfo.InvariantCulture),
                IsNullValue = _ => false,
                ToggleOrCycle = _ => { },
                TryApplyText = (s, raw, str) =>
                {
                    if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) || val < minValue)
                    {
                        if (minValue == 1) return str.SettingsEditorValidationPositiveInt;
                        if (minValue == 0) return str.SettingsEditorValidationNonNegativeInt;
                        return str.SettingsEditorValidationMinInt(minValue);
                    }

                    setter(s, val);
                    return null;
                },
                HasChanged = (a, b) => getter(a) != getter(b)
            };

        private static SettingEntry MakeLongEntry(
            string key,
            int indent,
            long minValue,
            string en,
            string zh,
            Func<ConsoleAppSettings, long> getter,
            Action<ConsoleAppSettings, long> setter) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.Long,
                EnComment = en,
                ZhComment = zh,
                GetEditText = s => getter(s).ToString(CultureInfo.InvariantCulture),
                GetDisplayToken = s => getter(s).ToString(CultureInfo.InvariantCulture),
                IsNullValue = _ => false,
                ToggleOrCycle = _ => { },
                TryApplyText = (s, raw, str) =>
                {
                    if (!long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long val) || val < minValue)
                    {
                        return str.SettingsEditorValidationMinLong(minValue);
                    }

                    setter(s, val);
                    return null;
                },
                HasChanged = (a, b) => getter(a) != getter(b)
            };

        private static SettingEntry MakeDoubleEntry(
            string key,
            int indent,
            double exclusiveMin,
            double inclusiveMax,
            string en,
            string zh,
            Func<ConsoleAppSettings, double> getter,
            Action<ConsoleAppSettings, double> setter) => new()
            {
                Key = key,
                IndentLevel = indent,
                Kind = SettingKind.Double,
                EnComment = en,
                ZhComment = zh,
                GetEditText = s => getter(s).ToString("0.####", CultureInfo.InvariantCulture),
                GetDisplayToken = s => getter(s).ToString("0.####", CultureInfo.InvariantCulture),
                IsNullValue = _ => false,
                ToggleOrCycle = _ => { },
                TryApplyText = (s, raw, str) =>
                {
                    if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ||
                        double.IsNaN(val) || double.IsInfinity(val) ||
                        val <= exclusiveMin || val > inclusiveMax)
                    {
                        return str.SettingsEditorValidationRangeDouble(exclusiveMin, inclusiveMax);
                    }

                    setter(s, val);
                    return null;
                },
                HasChanged = (a, b) => Math.Abs(getter(a) - getter(b)) > 1e-9
            };

        private static void TryAddEvent(BlockingCollection<ScreenEvent> events, ScreenEvent ev)
        {
            try
            {
                events.Add(ev);
            }
            catch
            {
                // Ignore events arriving during disposal.
            }
        }

        private static void GetWindowSize(out int width, out int height)
        {
            try
            {
                width = Math.Max(40, Console.WindowWidth);
                height = Math.Max(12, Console.WindowHeight);
            }
            catch
            {
                width = 80;
                height = 24;
            }
        }

        private static void ClearConsoleSafe()
        {
            AnsiWriter.ClearViewport();
        }
    }
}
