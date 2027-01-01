using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using SuperDownload.Core.Strings;

namespace SuperDownload.ConsoleApp.Configuration
{
    /// <summary>
    /// Result of loading or initializing the ConsoleApp JSONC settings file.
    /// 加载或初始化控制台应用 JSONC 配置文件的结果。
    /// </summary>
    public sealed record SettingsLoadResult(
        ConsoleAppSettings Settings,
        string FilePath,
        bool WasCreated,
        string? WarningMessage = null);

    /// <summary>
    /// Manages reading and first-run generation of ./Configurations/settings.superdownload.jsonc using System.Text.Json.
    /// 使用 System.Text.Json 管理 ./Configurations/settings.superdownload.jsonc 的读取与首次启动生成。
    /// </summary>
    public static class ConsoleSettingsManager
    {
        public const string ConfigDirectoryName = "Configurations";
        public const string ConfigFileName = "settings.superdownload.jsonc";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>
        /// Gets the full path to ./config/settings.superdownload.jsonc under the application base directory.
        /// 获取应用程序基目录下 ./config/settings.superdownload.jsonc 的完整路径。
        /// </summary>
        public static string GetConfigFilePath(string? baseDirectory = null)
        {
            string root = string.IsNullOrWhiteSpace(baseDirectory)
                ? AppContext.BaseDirectory
                : baseDirectory;

            return Path.Combine(root, ConfigDirectoryName, ConfigFileName);
        }

        /// <summary>
        /// Loads settings from ./config/settings.superdownload.jsonc, or generates a default commented file on first run.
        /// 从 ./config/settings.superdownload.jsonc 读取配置；若文件不存在则在首次启动时生成带注释的默认配置。
        /// </summary>
        public static SettingsLoadResult LoadOrCreate(string? baseDirectory = null)
        {
            string filePath = GetConfigFilePath(baseDirectory);

            if (!File.Exists(filePath))
            {
                var defaultSettings = CreateDefaultSettings();
                string? directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string jsoncContent = BuildJsoncTemplate(defaultSettings, DateTimeOffset.Now, Guid.NewGuid());
                File.WriteAllText(filePath, jsoncContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                ApplyRuntimeSettings(defaultSettings);

                return new SettingsLoadResult(defaultSettings, filePath, WasCreated: true);
            }

            try
            {
                string rawJsonc = File.ReadAllText(filePath, Encoding.UTF8);
                ConsoleAppSettings? loaded = JsonSerializer.Deserialize<ConsoleAppSettings>(rawJsonc, JsonOptions);
                if (loaded == null)
                {
                    var fallback = CreateDefaultSettings();
                    ApplyRuntimeSettings(fallback);
                    return new SettingsLoadResult(
                        fallback,
                        filePath,
                        WasCreated: false,
                        WarningMessage: "Configuration file was empty; using default settings.");
                }

                loaded.Download ??= new DownloadSettings();
                loaded.Developer ??= new DeveloperSettings();
                loaded.Download.CustomHeaders = loaded.Download.CustomHeaders != null
                    ? new Dictionary<string, string>(loaded.Download.CustomHeaders, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                loaded.HashAlgorithms ??= ["SHA256"];
                if (string.IsNullOrWhiteSpace(loaded.ServerHashVerifyMode))
                {
                    loaded.ServerHashVerifyMode = "always";
                }
                ApplyRuntimeSettings(loaded);
                return new SettingsLoadResult(loaded, filePath, WasCreated: false);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                var fallback = CreateDefaultSettings();
                ApplyRuntimeSettings(fallback);
                return new SettingsLoadResult(
                    fallback,
                    filePath,
                    WasCreated: false,
                    WarningMessage: ex.Message);
            }
        }

        /// <summary>
        /// Saves <paramref name="settings"/> to the JSONC configuration file with full bilingual comments,
        /// preserving any existing Created At / Config GUID header metadata when overwriting an existing file.
        /// 将 <paramref name="settings"/> 保存为带完整双语注释的 JSONC 配置文件，覆盖旧文件时保留原有的创建时间与配置 GUID。
        /// </summary>
        public static void Save(ConsoleAppSettings settings, string? filePath = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            settings.Download ??= new DownloadSettings();
            settings.Developer ??= new DeveloperSettings();
            settings.Download.CustomHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            settings.HashAlgorithms ??= ["SHA256"];
            if (string.IsNullOrWhiteSpace(settings.ServerHashVerifyMode))
            {
                settings.ServerHashVerifyMode = "always";
            }
            ApplyRuntimeSettings(settings);

            string targetPath = string.IsNullOrWhiteSpace(filePath)
                ? GetConfigFilePath()
                : filePath;

            string? directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            TryReadExistingHeaderMetadata(targetPath, out DateTimeOffset createdAt, out Guid configGuid);
            string jsoncContent = BuildJsoncTemplate(settings, createdAt, configGuid);
            File.WriteAllText(targetPath, jsoncContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        /// <summary>
        /// Creates a fresh <see cref="ConsoleAppSettings"/> instance populated with default values.
        /// 创建一个填充了默认值的全新 <see cref="ConsoleAppSettings"/> 实例。
        /// </summary>
        public static ConsoleAppSettings CreateDefaultSettings()
        {
            return new ConsoleAppSettings
            {
                Language = "system",
                ServerHashVerifyMode = "always",
                Download = new DownloadSettings()
            };
        }

        private static void ApplyRuntimeSettings(ConsoleAppSettings settings)
        {
            settings.TelemetryMode = ConsoleAppSettings.NormalizeTelemetryMode(settings.TelemetryMode);
            settings.UpdateChannel = ConsoleAppSettings.NormalizeUpdateChannel(settings.UpdateChannel);
            settings.FallbackNameMode = ConsoleAppSettings.NormalizeFallbackNameMode(settings.FallbackNameMode);
            settings.FallbackCustomName = ConsoleAppSettings.NormalizeFallbackCustomName(settings.FallbackCustomName);
            settings.TaskbarColor = UI.UIColors.NormalizeHexRgb(settings.TaskbarColor);

            FallbackNameStrategies.CurrentMode = ConsoleAppSettings.ParseFallbackNameMode(settings.FallbackNameMode);
            FallbackNameStrategies.CustomName = settings.FallbackCustomName;
            UI.UIColors.ApplyTaskbarColor(settings.TaskbarColor);
            UI.TerminalTitle.SetEnabled(settings.EnableTerminalTitle);
        }

        private static void TryReadExistingHeaderMetadata(string filePath, out DateTimeOffset createdAt, out Guid configGuid)
        {
            createdAt = DateTimeOffset.Now;
            configGuid = Guid.NewGuid();

            if (!File.Exists(filePath))
            {
                return;
            }

            try
            {
                const string createdPrefix = "// Created At(创建时间):";
                const string guidPrefix = "// Config GUID(配置唯一标识):";

                int linesRead = 0;
                foreach (string line in File.ReadLines(filePath, Encoding.UTF8))
                {
                    if (++linesRead > 16)
                    {
                        break;
                    }

                    string trimmed = line.Trim();
                    if (trimmed.StartsWith(createdPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rawDate = trimmed[createdPrefix.Length..].Trim();
                        if (DateTimeOffset.TryParseExact(
                            rawDate,
                            "yyyy-MM-dd HH:mm:ss 'UTC'zzz",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out DateTimeOffset parsedDate))
                        {
                            createdAt = parsedDate;
                        }
                    }
                    else if (trimmed.StartsWith(guidPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rawGuid = trimmed[guidPrefix.Length..].Trim();
                        if (Guid.TryParse(rawGuid, out Guid parsedGuid))
                        {
                            configGuid = parsedGuid;
                        }
                    }
                }
            }
            catch
            {
                // Keep newly generated metadata on read/parse error.
            }
        }

        private static string BuildJsoncTemplate(ConsoleAppSettings settings, DateTimeOffset createdAt, Guid configGuid)
        {
            var d = settings.Download;
            var dev = settings.Developer ?? new DeveloperSettings();
            string createdAtText = createdAt.ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz", CultureInfo.InvariantCulture);

            string SerializeString(string? value) => JsonSerializer.Serialize(value);
            string SerializeBool(bool value) => value ? "true" : "false";

            var sb = new StringBuilder();
            sb.AppendLine("// ============================================================================");
            sb.AppendLine("// SuperDownload.ConsoleApp Configuration");
            sb.AppendLine("// SuperDownload 控制台应用程序配置文件");
            sb.AppendLine($"// Created At(创建时间): {createdAtText}");
            sb.AppendLine($"// Config GUID(配置唯一标识): {configGuid:D}");
            sb.AppendLine("// ============================================================================");
            sb.AppendLine("{");
            sb.AppendLine("  // Display language for ConsoleApp. Supported values: \"system\" (default, detect OS language), \"en-us\", \"zh-cn\", \"zh-tw\".");
            sb.AppendLine("  // 控制台应用程序显示语言。可选值：\"system\"（默认，自动探测系统语言）、\"en-us\"、\"zh-cn\"、\"zh-tw\"。");
            sb.AppendLine($"  \"language\": {SerializeString(settings.Language)},");
            sb.AppendLine();
            sb.AppendLine("  // Save directory: \"download\" (app default), \"user/download\" (OS user's Downloads), or an absolute path (e.g. \"D:\\\\Downloads\").");
            sb.AppendLine("  // 保存目录：\"download\"（程序默认目录）、\"user/download\"（系统用户下载目录），或任意绝对路径（例如 \"D:\\\\Downloads\"）。");
            sb.AppendLine($"  \"saveDirectory\": {SerializeString(settings.SaveDirectory)},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to display the Worker Summary after completion. Supported values: \"ask\", \"always\", \"never\".");
            sb.AppendLine("  // 下载完成后是否显示工人工作总结。可选值：\"ask\"（询问）、\"always\"（总是）、\"never\"（从不）。");
            sb.AppendLine($"  \"workerSummaryMode\": {SerializeString(settings.WorkerSummaryMode)},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to save per-download IDE-friendly log files into ./Logs. Supported values: \"always\", \"never\".");
            sb.AppendLine("  // 是否将每个下载任务的日志保存至 ./Logs 目录（支持 IDE 彩色解析）。可选值：\"always\"（总是）、\"never\"（从不）。");
            sb.AppendLine($"  \"saveDownloadLog\": {SerializeString(settings.SaveDownloadLog)},");
            sb.AppendLine();
            sb.AppendLine("  // Session telemetry footer display mode. Supported values: \"detail\" (default 4-category detailed telemetry), \"simple\" (simple 2-row footer).");
            sb.AppendLine("  // 下载会话底部遥测面板模式。可选值：\"detail\"（默认，四类详细遥测）、\"simple\"（简洁双行底部栏）。");
            sb.AppendLine($"  \"telemetryMode\": {SerializeString(ConsoleAppSettings.NormalizeTelemetryMode(settings.TelemetryMode))},");
            sb.AppendLine();
            sb.AppendLine("  // Hash algorithms to compute upon download completion (empty array [] disables hashing).");
            sb.AppendLine("  // Supported values: \"MD5\", \"SHA1\", \"SHA256\", \"SHA384\", \"SHA512\", \"SHA3-256\", \"SHA3-384\", \"SHA3-512\", \"CRC32\", \"XxHash64\".");
            sb.AppendLine("  // 下载完成后自动计算的文件校验哈希算法列表（空数组 [] 表示禁用哈希校验）。");
            sb.AppendLine("  // 支持的算法：\"MD5\"、\"SHA1\"、\"SHA256\"、\"SHA384\"、\"SHA512\"、\"SHA3-256\"、\"SHA3-384\"、\"SHA3-512\"、\"CRC32\"、\"XxHash64\"。");
            sb.AppendLine($"  \"hashAlgorithms\": {JsonSerializer.Serialize(settings.HashAlgorithms ?? ["SHA256"])},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to always compute and verify server-provided hashes (headers, URL, or companion files). Supported values: \"always\" (default), \"never\".");
            sb.AppendLine("  // 当服务器提供哈希（响应头、链接或伴随校验文件）时是否始终计算并验证。可选值：\"always\"（默认，总是）、\"never\"（从不）。");
            sb.AppendLine($"  \"serverHashVerifyMode\": {SerializeString(settings.ServerHashVerifyMode)},");
            sb.AppendLine();
            sb.AppendLine("  // Conflict handling when re-downloading a file that already exists. Supported values: \"ask\" (default), \"keep\", \"overwrite\".");
            sb.AppendLine("  // 重新下载已存在文件时的冲突处理策略。可选值：\"ask\"（默认，每次询问）、\"keep\"（保留旧文件并自动重命名）、\"overwrite\"（直接覆盖）。");
            sb.AppendLine($"  \"redownloadConflict\": {SerializeString(settings.RedownloadConflict)},");
            sb.AppendLine();
            sb.AppendLine("  // Fallback file naming mode when the actual file name cannot be determined from response headers or URL.");
            sb.AppendLine("  // Supported values: \"short-guid\" (default, 20-char GUID), \"no-dash-guid\" (32-char GUID), \"standard-guid\" (GUID with hyphens), \"custom\" (uses fallbackCustomName).");
            sb.AppendLine("  // All fallback file names automatically append \".superdownload.unknown-filetype\".");
            sb.AppendLine("  // 当无法从响应头或 URL 确定实际文件名时的兜底文件名生成模式。");
            sb.AppendLine("  // 可选值：\"short-guid\"（默认，20 位短 GUID）、\"no-dash-guid\"（32 位无横杠 GUID）、\"standard-guid\"（带横杠标准 GUID）、\"custom\"（使用下方 fallbackCustomName）。");
            sb.AppendLine("  // 所有兜底文件名都会自动追加 \".superdownload.unknown-filetype\" 扩展名。");
            sb.AppendLine($"  \"fallbackNameMode\": {SerializeString(ConsoleAppSettings.NormalizeFallbackNameMode(settings.FallbackNameMode))},");
            sb.AppendLine();
            sb.AppendLine("  // Custom base file name used when fallbackNameMode is \"custom\" (default: \"download\"; \".superdownload.unknown-filetype\" is appended automatically).");
            sb.AppendLine("  // 当 fallbackNameMode 为 \"custom\" 时使用的自定义基础文件名（默认：\"download\"；逻辑会自动追加 \".superdownload.unknown-filetype\"）。");
            sb.AppendLine($"  \"fallbackCustomName\": {SerializeString(ConsoleAppSettings.NormalizeFallbackCustomName(settings.FallbackCustomName))},");
            sb.AppendLine();
            sb.AppendLine("  // Hex background color for the bottom taskbar (default: \"#00AFD7\").");
            sb.AppendLine("  // 底部任务栏背景十六进制颜色（默认：\"#00AFD7\"）。");
            sb.AppendLine($"  \"taskbarColor\": {SerializeString(UI.UIColors.NormalizeHexRgb(settings.TaskbarColor))},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to mirror download progress onto the OS taskbar icon / terminal tab via OSC 9;4 (default: true).");
            sb.AppendLine("  // 是否通过 OSC 9;4 转义序列将下载进度实时显示在系统任务栏图标 / 终端标签页上（默认 true）。");
            sb.AppendLine($"  \"enableTaskbarProgress\": {SerializeBool(settings.EnableTaskbarProgress)},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to dynamically update the terminal tab / window title with app view and live download status (default: true).");
            sb.AppendLine("  // 是否根据当前界面与实时下载状态动态更新终端标签页 / 窗口标题（默认 true）。");
            sb.AppendLine($"  \"enableTerminalTitle\": {SerializeBool(settings.EnableTerminalTitle)},");
            sb.AppendLine();
            sb.AppendLine("  // Whether to silently check for application updates in the background on interactive startup (default: true).");
            sb.AppendLine("  // 是否在交互模式启动时于后台静默检查应用更新（默认 true）。");
            sb.AppendLine($"  \"checkForUpdatesOnStartup\": {SerializeBool(settings.CheckForUpdatesOnStartup)},");
            sb.AppendLine();
            sb.AppendLine("  // Preferred update channel. Supported values: \"stable\" (default), \"prerelease\".");
            sb.AppendLine("  // 应用更新通道偏好。可选值：\"stable\"（默认，稳定版）、\"prerelease\"（包含预发布版）。");
            sb.AppendLine($"  \"updateChannel\": {SerializeString(ConsoleAppSettings.NormalizeUpdateChannel(settings.UpdateChannel))},");
            sb.AppendLine();
            sb.AppendLine("  // Download engine options mapped to DownloadOption.");
            sb.AppendLine("  // 映射到 DownloadOption 的下载引擎选项。");
            sb.AppendLine("  \"download\": {");
            sb.AppendLine("    // Preset download strategy: \"auto\" (default: pre-flight + runtime adaptive), \"ultra-conservative\", \"conservative\", \"aggressive\", \"ultra-aggressive\".");
            sb.AppendLine("    // 预设下载策略：\"auto\"（默认：起跑前静态预判+下载中动态升降档）、\"ultra-conservative\"（特别保守）、\"conservative\"（保守）、\"aggressive\"（激进）、\"ultra-aggressive\"（特别激进）。");
            sb.AppendLine($"    \"strategy\": {SerializeString(ConsoleAppSettings.NormalizeStrategyKey(d.Strategy))},");
            sb.AppendLine();
            int globalLimit = d.GetEffectiveGlobalMaxConcurrencyLimit();
            string autoCapToken = d.AutoMaxConcurrencyCap > 0
                ? Math.Clamp(d.AutoMaxConcurrencyCap, 1, globalLimit).ToString(CultureInfo.InvariantCulture)
                : "\"auto\"";

            sb.AppendLine("    // Optional user-defined maximum concurrency ceiling (\"auto\" = managed by strategy up to globalMaxConcurrencyLimit; positive integer = hard ceiling).");
            sb.AppendLine("    // 可选的最大并发上限（\"auto\" = 自动，由策略自动决定；正整数 = 强制并发天花板，受全局并发硬上限约束）。");
            sb.AppendLine($"    \"autoMaxConcurrencyCap\": {autoCapToken},");
            sb.AppendLine();
            sb.AppendLine("    // Global hard concurrency limit across all strategies (default: 64 to avoid TCP congestion backoff, disk random-write contention, and GC overhead).");
            sb.AppendLine("    // 全局硬性锁定并发上限（默认 64；所有策略与自适应扩容均不会超过此值，避免高并发下的 TCP 拥塞退避、磁盘随机写争用与 GC 开销）。");
            sb.AppendLine($"    \"globalMaxConcurrencyLimit\": {globalLimit},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum number of concurrent workers (recommended: 16-32, suggested cap: 64 to avoid server throttling).");
            sb.AppendLine("    // 最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64 以防被服务端限流封锁）。");
            sb.AppendLine($"    \"maxDegreeOfParallelism\": {d.MaxDegreeOfParallelism},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to dynamically probe and scale active workers upward when throughput keeps improving (default: true).");
            sb.AppendLine("    // 是否启用自适应 Worker 并发探测：当吞吐持续提升时自动递增并发，遇瓶颈或 429/503 自动回退锁定（默认 true）。");
            sb.AppendLine($"    \"enableAdaptiveWorkers\": {SerializeBool(d.EnableAdaptiveWorkers)},");
            sb.AppendLine();
            sb.AppendLine("    // Hard upper cap for adaptive worker scaling (default: 64, capped by globalMaxConcurrencyLimit).");
            sb.AppendLine("    // 自适应 Worker 扩容的硬上限（默认 64，受全局并发硬上限约束）。");
            sb.AppendLine($"    \"maxAdaptiveWorkers\": {Math.Clamp(d.MaxAdaptiveWorkers, 1, globalLimit)},");
            sb.AppendLine();
            sb.AppendLine("    // Minimum configured worker count to activate low-cap slow-start ramp-up before probing (default: 16).");
            sb.AppendLine("    // 启用慢启动的并发配置阈值：当配置并发数 >= 该值时从低并发平稳爬坡（默认 16）。");
            sb.AppendLine($"    \"slowStartWorkerThreshold\": {d.SlowStartWorkerThreshold},");
            sb.AppendLine();
            sb.AppendLine("    // Timeout in seconds for HTTP probing and response header handshake (Header Timeout).");
            sb.AppendLine("    // HTTP 探测与响应头握手超时时限（单位：秒）。");
            sb.AppendLine($"    \"headerTimeoutSeconds\": {d.HeaderTimeoutSeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Idle timeout in seconds while reading from the network stream (default: 60s).");
            sb.AppendLine("    // If overall download speed stays at 0 MB/s for longer than this duration, the download fails automatically.");
            sb.AppendLine("    // 网络数据流读取空闲超时时限（单位：秒，默认 60 秒）；若整体下载速度持续 0 MB/s 超过此时限，自动判定下载失败。");
            sb.AppendLine($"    \"readIdleTimeoutSeconds\": {d.ReadIdleTimeoutSeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum consecutive retry attempts for a single chunk on transient failures.");
            sb.AppendLine("    // 单个分块遭遇瞬时故障时的最大连续重试次数。");
            sb.AppendLine($"    \"maxConsecutiveRetries\": {d.MaxConsecutiveRetries},");
            sb.AppendLine();
            sb.AppendLine("    // Upper bound in seconds for exponential backoff retry delay.");
            sb.AppendLine("    // 指数退避重试的最大延迟时限（单位：秒）。");
            sb.AppendLine($"    \"maxRetryDelaySeconds\": {d.MaxRetryDelaySeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Buffer size in bytes per read/write operation (default: 65536 = 64 KiB, well-suited for gigabit throughput).");
            sb.AppendLine("    // 网络流读取与无锁写入的单块缓冲区大小（单位：字节，默认 65536 = 64 KiB，适合千兆吞吐）。");
            sb.AppendLine($"    \"bufferSize\": {d.BufferSize},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to pre-allocate disk space at startup to prevent file fragmentation.");
            sb.AppendLine("    // 是否在启动时进行磁盘空间预分配 (Pre-allocation)，防止文件碎片化。");
            sb.AppendLine($"    \"enablePreAllocation\": {SerializeBool(d.EnablePreAllocation)},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to flush file buffers to physical disk on completion or pause.");
            sb.AppendLine("    // 任务完成或暂停时是否强制执行底层物理刷盘 (Flush to Disk)。");
            sb.AppendLine($"    \"flushToDiskWhenCompleted\": {SerializeBool(d.FlushToDiskWhenCompleted)},");
            sb.AppendLine();
            sb.AppendLine("    // Custom User-Agent request header string.");
            sb.AppendLine("    // 自定义请求头中的 User-Agent 字符串。");
            sb.AppendLine($"    \"userAgent\": {SerializeString(d.UserAgent)},");
            sb.AppendLine();
            sb.AppendLine("    // Proxy mode: \"system\" (use OS/Clash default proxy), \"direct\" (bypass Clash & TUN via physical NIC on Windows/macOS; silent standard-connection fallback on Linux), or \"custom\" (use proxyUrl).");
            sb.AppendLine("    // 代理模式：\"system\"（跟随系统代理）、\"direct\"（强制直连并在 Windows/macOS 绑定物理网卡绕过 Clash 与 TUN 虚拟网卡；Linux 静默降级为普通连接）、\"custom\"（使用下方 proxyUrl 自定义代理）。");
            sb.AppendLine($"    \"proxyMode\": {SerializeString(d.ProxyMode)},");
            sb.AppendLine();
            sb.AppendLine("    // Custom proxy URL when proxyMode is \"custom\" (e.g. \"http://127.0.0.1:7890\" or \"socks5://127.0.0.1:7891\"), or \"direct\" / null.");
            sb.AppendLine("    // 自定义代理地址（支持 http/https/socks5，例如 \"http://127.0.0.1:7890\" 或 \"socks5://127.0.0.1:7891\"；也可直接填 \"direct\" 或 null）。");
            sb.AppendLine($"    \"proxyUrl\": {SerializeString(d.ProxyUrl)},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to enable work stealing so idle workers automatically split and take over half of slow active chunks.");
            sb.AppendLine("    // 是否启用工作窃取 (Work Stealing)：空闲 Worker 自动从慢速分块拆分并接管一半剩余区间。");
            sb.AppendLine($"    \"enableWorkStealing\": {SerializeBool(d.EnableWorkStealing)},");
            sb.AppendLine();
            sb.AppendLine("    // Minimum byte size per chunk after a work-stealing split (default: 524288 = 512 KiB; stealing requires remaining bytes >= 2x this value).");
            sb.AppendLine("    // 工作窃取拆分后每个分块的最小字节数（默认 524288 = 512 KiB；仅当目标分块剩余字节数 >= 2 倍此值时才允许窃取）。");
            sb.AppendLine($"    \"minStealChunkSize\": {d.MinStealChunkSize},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to apply Exponential Moving Average (EMA) smoothing to reported download speed.");
            sb.AppendLine("    // 是否对实时下载速度启用指数移动平均（EMA）平滑处理，减少速度跳变。");
            sb.AppendLine($"    \"enableSpeedSmoothing\": {SerializeBool(d.EnableSpeedSmoothing)},");
            sb.AppendLine();
            sb.AppendLine("    // EMA smoothing factor alpha in range (0, 1]; smaller values produce smoother speed curves (default: 0.2).");
            sb.AppendLine("    // EMA 速度平滑系数 alpha，范围 (0, 1]；值越小曲线越平滑，值越大响应越快（默认 0.2）。");
            sb.AppendLine($"    \"speedSmoothingAlpha\": {d.SpeedSmoothingAlpha.ToString("0.####", CultureInfo.InvariantCulture)},");
            sb.AppendLine();
            sb.AppendLine("    // Interval in milliseconds between progress reporting updates (default: 500 ms).");
            sb.AppendLine("    // 下载进度事件上报的时间间隔（单位：毫秒，默认 500 毫秒）。");
            sb.AppendLine($"    \"progressReportIntervalMs\": {d.ProgressReportIntervalMs},");
            sb.AppendLine();
            sb.AppendLine("    // Interval in seconds between periodic checkpoint saves for crash-safe resumption (default: 2 s).");
            sb.AppendLine("    // 断点续传校验文件周期性落盘间隔（单位：秒，默认 2 秒）。");
            sb.AppendLine($"    \"checkpointSaveIntervalSeconds\": {d.CheckpointSaveIntervalSeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum number of HTTP 3xx redirections followed automatically per request (default: 10).");
            sb.AppendLine("    // 单次请求允许自动跟随的最大 HTTP 3xx 重定向次数（默认 10 次）。");
            sb.AppendLine($"    \"maxAutomaticRedirections\": {d.MaxAutomaticRedirections},");
            sb.AppendLine();
            sb.AppendLine("    // Minimum chunk size in bytes when splitting a file for multi-threaded download (default: 524288 = 512 KiB).");
            sb.AppendLine("    // 多线程分块策略的最小分块字节数（默认 524288 = 512 KiB）。");
            sb.AppendLine($"    \"minChunkSize\": {d.MinChunkSize},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum chunk size in bytes when splitting a file for multi-threaded download (default: 33554432 = 32 MiB).");
            sb.AppendLine("    // 多线程分块策略的最大分块字节数（默认 33554432 = 32 MiB）。");
            sb.AppendLine($"    \"maxChunkSize\": {d.MaxChunkSize},");
            sb.AppendLine();
            sb.AppendLine("    // Per-chunk read idle timeout in seconds to rapidly abort zombie TCP connections (default: 8 s).");
            sb.AppendLine("    // 多线程单分块读取空闲超时时限（单位：秒，默认 8 秒），用于快速掐断僵尸 TCP 连接。");
            sb.AppendLine($"    \"chunkReadTimeoutSeconds\": {d.ChunkReadTimeoutSeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Minimum sustained per-chunk throughput in bytes/second (default: 32768 = 32 KiB/s; 0 disables).");
            sb.AppendLine("    // 单分块最低持续速率阈值（单位：字节/秒，默认 32768 = 32 KiB/s；设为 0 表示禁用），低于此值将自动熔断重试。");
            sb.AppendLine($"    \"minChunkSpeedBytesPerSecond\": {d.MinChunkSpeedBytesPerSecond},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to enable endgame hedged backup requests so idle workers race slow tail chunks (default: true).");
            sb.AppendLine("    // 是否启用收尾阶段对冲备份请求 (Hedged Requests)，让空闲 Worker 并发竞速慢速尾块以消除长尾卡顿（默认 true）。");
            sb.AppendLine($"    \"enableHedgedRequests\": {SerializeBool(d.EnableHedgedRequests)},");
            sb.AppendLine();
            sb.AppendLine("    // Delay in seconds before an idle worker launches a hedged backup request for a slow tail chunk (default: 3 s).");
            sb.AppendLine("    // 空闲 Worker 对活跃慢速尾块发起对冲备份请求前的触发等待延迟（单位：秒，默认 3 秒）。");
            sb.AppendLine($"    \"hedgeTriggerDelaySeconds\": {d.HedgeTriggerDelaySeconds},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum concurrent hedged backup racers per chunk (clamped to 1..4, default: 2).");
            sb.AppendLine("    // 单个分块允许同时发起的最大对冲备份竞速并发数（自动钳制在 1..4 范围内，默认 2）。");
            sb.AppendLine($"    \"maxHedgedCopiesPerChunk\": {d.MaxHedgedCopiesPerChunk},");
            sb.AppendLine();
            sb.AppendLine("    // Global download speed limit in bytes/second (0 = unlimited).");
            sb.AppendLine("    // 全局下载速率上限（单位：字节/秒，0 表示不限速）。");
            sb.AppendLine($"    \"maxBytesPerSecond\": {d.MaxBytesPerSecond},");
            sb.AppendLine();
            sb.AppendLine("    // Preferred HTTP protocol version mode: \"auto\" (default), \"http3\", \"http2\", or \"http1.1\".");
            sb.AppendLine("    // 首选 HTTP 协议版本协商模式：\"auto\"（默认）、\"http3\"、\"http2\" 或 \"http1.1\"。");
            sb.AppendLine($"    \"httpVersionMode\": {SerializeString(d.HttpVersionMode)},");
            sb.AppendLine();
            sb.AppendLine("    // Automatically probe companion checksum files (e.g. .sha256, SHA256SUMS) when no hash is in headers/URL.");
            sb.AppendLine("    // 当响应头与链接均未提供预期哈希时，自动探测伴随校验文件（如 .sha256、SHA256SUMS）。");
            sb.AppendLine($"    \"autoProbeCompanionHash\": {SerializeBool(d.AutoProbeCompanionHash)},");
            sb.AppendLine();
            sb.AppendLine("    // Whether to asynchronously resolve the physical geographic location of the download server IP (default: true).");
            sb.AppendLine("    // 是否启用下载服务器物理地址（GeoIP）探测（默认 true）。");
            sb.AppendLine($"    \"enableServerGeoLookup\": {SerializeBool(d.EnableServerGeoLookup)},");
            sb.AppendLine();
            sb.AppendLine("    // Maximum wait time in milliseconds for server GeoIP lookup before skipping silently (default: 1500 ms).");
            sb.AppendLine("    // 下载服务器物理地址探测的最长等待时间（单位：毫秒，默认 1500），超时即安静跳过，绝不阻塞下载。");
            sb.AppendLine($"    \"serverGeoLookupTimeoutMs\": {d.ServerGeoLookupTimeoutMs},");
            sb.AppendLine();
            sb.AppendLine("    // Optional default HTTP Referer header value (or null).");
            sb.AppendLine("    // 可选的默认 HTTP Referer 请求头（可为 null）。");
            sb.AppendLine($"    \"referer\": {SerializeString(d.Referer)},");
            sb.AppendLine();
            sb.AppendLine("    // Optional default HTTP Cookie header value (or null).");
            sb.AppendLine("    // 可选的默认 HTTP Cookie 请求头（可为 null）。");
            sb.AppendLine($"    \"cookie\": {SerializeString(d.Cookie)},");
            sb.AppendLine();
            sb.AppendLine("    // Optional default HTTP Authorization header value (e.g. \"Bearer <token>\" or \"Basic <b64>\", or null).");
            sb.AppendLine("    // 可选的默认 HTTP Authorization 认证请求头（如 \"Bearer <token>\" 或 \"Basic <b64>\"，可为 null）。");
            sb.AppendLine($"    \"authorization\": {SerializeString(d.Authorization)},");
            sb.AppendLine();
            sb.AppendLine("    // Additional custom HTTP request headers as key-value pairs (e.g. { \"X-Custom\": \"value\" }).");
            sb.AppendLine("    // 附加自定义 HTTP 请求头键值对（例如 { \"X-Custom\": \"value\" }）。");
            if (d.CustomHeaders is { Count: > 0 })
            {
                string rawHeadersJson = JsonSerializer.Serialize(
                    d.CustomHeaders,
                    new JsonSerializerOptions { WriteIndented = true });
                string[] headerLines = rawHeadersJson.Replace("\r\n", "\n").Split('\n');
                sb.AppendLine($"    \"customHeaders\": {headerLines[0]}");
                for (int i = 1; i < headerLines.Length; i++)
                {
                    sb.AppendLine($"    {headerLines[i]}");
                }
            }
            else
            {
                sb.AppendLine("    \"customHeaders\": {}");
            }
            sb.AppendLine("  },");
            sb.AppendLine();
            sb.AppendLine("  // Developer options (advanced diagnostics and manual engine overrides).");
            sb.AppendLine("  // 开发者选项（高级调试与手动引擎参数控制）。");
            sb.AppendLine("  \"developer\": {");
            sb.AppendLine("    // Enable manual control over download aggressiveness strategy in UI and configuration (default: false).");
            sb.AppendLine("    // 是否打开手动控制下载激进程度策略（默认 false：由引擎全自动调度，不在界面显示策略选择项）。");
            sb.AppendLine($"    \"manualStrategyControl\": {SerializeBool(dev.ManualStrategyControl)}");
            sb.AppendLine("  }");
            sb.AppendLine("}");

            return sb.ToString();
        }
    }
}
