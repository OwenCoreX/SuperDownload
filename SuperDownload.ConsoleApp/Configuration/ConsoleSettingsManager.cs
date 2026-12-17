using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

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

                return new SettingsLoadResult(defaultSettings, filePath, WasCreated: true);
            }

            try
            {
                string rawJsonc = File.ReadAllText(filePath, Encoding.UTF8);
                ConsoleAppSettings? loaded = JsonSerializer.Deserialize<ConsoleAppSettings>(rawJsonc, JsonOptions);
                if (loaded == null)
                {
                    return new SettingsLoadResult(
                        CreateDefaultSettings(),
                        filePath,
                        WasCreated: false,
                        WarningMessage: "Configuration file was empty; using default settings.");
                }

                loaded.Download ??= new DownloadSettings();
                loaded.HashAlgorithms ??= ["SHA256"];
                return new SettingsLoadResult(loaded, filePath, WasCreated: false);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return new SettingsLoadResult(
                    CreateDefaultSettings(),
                    filePath,
                    WasCreated: false,
                    WarningMessage: ex.Message);
            }
        }

        private static ConsoleAppSettings CreateDefaultSettings()
        {
            string defaultLanguage = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? "zh-cn"
                : "en-us";

            return new ConsoleAppSettings
            {
                Language = defaultLanguage,
                Download = new DownloadSettings()
            };
        }

        private static string BuildJsoncTemplate(ConsoleAppSettings settings, DateTimeOffset createdAt, Guid configGuid)
        {
            var d = settings.Download;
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
            sb.AppendLine("  // Display language for ConsoleApp. Supported values: \"en-us\", \"zh-cn\".");
            sb.AppendLine("  // 控制台应用程序显示语言。可选值：\"en-us\"、\"zh-cn\"。");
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
            sb.AppendLine("  // System performance bar style during downloads. Supported values: \"htop\" (default native htop meters), \"text\" (compact purple-bg text).");
            sb.AppendLine("  // 下载期间顶部系统性能栏风格。可选值：\"htop\"（默认，原生 htop 仪表条风格）、\"text\"（紫色背景紧凑文本风格）。");
            sb.AppendLine($"  \"performanceBarStyle\": {SerializeString(settings.PerformanceBarStyle)},");
            sb.AppendLine();
            sb.AppendLine("  // Post-download summary layout style. Supported values: \"dual\" (default two-column view), \"classic\" (single-column view).");
            sb.AppendLine("  // 下载完成后总结界面的排版布局。可选值：\"dual\"（默认，双栏布局）、\"classic\"（经典单栏布局）。");
            sb.AppendLine($"  \"summaryLayout\": {SerializeString(settings.SummaryLayout)},");
            sb.AppendLine();
            sb.AppendLine("  // Hash algorithms to compute upon download completion (empty array [] disables hashing).");
            sb.AppendLine("  // Supported values: \"MD5\", \"SHA1\", \"SHA256\", \"SHA384\", \"SHA512\", \"SHA3-256\", \"SHA3-384\", \"SHA3-512\", \"CRC32\", \"XxHash64\".");
            sb.AppendLine("  // 下载完成后自动计算的文件校验哈希算法列表（空数组 [] 表示禁用哈希校验）。");
            sb.AppendLine("  // 支持的算法：\"MD5\"、\"SHA1\"、\"SHA256\"、\"SHA384\"、\"SHA512\"、\"SHA3-256\"、\"SHA3-384\"、\"SHA3-512\"、\"CRC32\"、\"XxHash64\"。");
            sb.AppendLine($"  \"hashAlgorithms\": {JsonSerializer.Serialize(settings.HashAlgorithms ?? ["SHA256"])},");
            sb.AppendLine();
            sb.AppendLine("  // Conflict handling when re-downloading a file that already exists. Supported values: \"ask\" (default), \"keep\", \"overwrite\".");
            sb.AppendLine("  // 重新下载已存在文件时的冲突处理策略。可选值：\"ask\"（默认，每次询问）、\"keep\"（保留旧文件并自动重命名）、\"overwrite\"（直接覆盖）。");
            sb.AppendLine($"  \"redownloadConflict\": {SerializeString(settings.RedownloadConflict)},");
            sb.AppendLine();
            sb.AppendLine("  // Download engine options mapped to DownloadOption.");
            sb.AppendLine("  // 映射到 DownloadOption 的下载引擎选项。");
            sb.AppendLine("  \"download\": {");
            sb.AppendLine("    // Maximum number of concurrent workers (recommended: 16-32, suggested cap: 64 to avoid server throttling).");
            sb.AppendLine("    // 最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64 以防被服务端限流封锁）。");
            sb.AppendLine($"    \"maxDegreeOfParallelism\": {d.MaxDegreeOfParallelism},");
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
            sb.AppendLine("    // Proxy mode: \"system\" (use OS/Clash default proxy), \"direct\" (bypass Clash & TUN via physical NIC), or \"custom\" (use proxyUrl).");
            sb.AppendLine("    // 代理模式：\"system\"（跟随系统代理）、\"direct\"（强制直连并绕过 Clash 与 TUN 虚拟网卡）、\"custom\"（使用下方 proxyUrl 自定义代理）。");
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
            sb.AppendLine("    // Minimum byte size per chunk after a work-stealing split (stealing requires remaining bytes >= 2x this value).");
            sb.AppendLine("    // 工作窃取拆分后每个分块的最小字节数（仅当目标分块剩余字节数 >= 2 倍此值时才允许窃取）。");
            sb.AppendLine($"    \"minStealChunkSize\": {d.MinStealChunkSize}");
            sb.AppendLine("  }");
            sb.AppendLine("}");

            return sb.ToString();
        }
    }
}
