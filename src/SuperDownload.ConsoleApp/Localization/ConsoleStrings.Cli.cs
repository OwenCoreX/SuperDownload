using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        // ── Root & Download Command Descriptions ─────────────────────────────

        public string CliRootDescription => T(
            "SuperDownload — High-performance multi-threaded download manager powered by SwarmShift™.",
            "SuperDownload — 基于 SwarmShift™ 引擎的高性能多线程下载器。",
            "SuperDownload — 基於 SwarmShift™ 引擎的高效能多執行緒下載器。");

        public string CliDownloadDescription => T(
            "Download a file from a URL or curl command in non-interactive mode.",
            "在非交互模式下通过 URL 或 curl 命令下载文件。",
            "在非互動模式下透過 URL 或 curl 命令下載檔案。");

        public string CliInputArgumentDescription => T(
            "Target HTTP/HTTPS URL, dirty/Markdown link, or quoted curl command.",
            "目标 HTTP/HTTPS 链接、脏链接/Markdown 链接，或加引号的 curl 命令。",
            "目標 HTTP/HTTPS 連結、髒連結/Markdown 連結，或加引號的 curl 命令。");

        public string CliDirOptionDescription => T(
            "Override the save directory for this run.",
            "覆盖本次下载的保存目录。",
            "覆蓋本次下載的儲存目錄。");

        public string CliOutputOptionDescription => T(
            "Override the output file name for this run.",
            "覆盖本次下载的输出文件名。",
            "覆蓋本次下載的輸出檔案名稱。");

        public string CliOverwriteOptionDescription => T(
            "Overwrite an existing destination file instead of auto-renaming.",
            "若目标文件已存在则直接覆盖，而不是自动重命名。",
            "若目標檔案已存在則直接覆蓋，而非自動重新命名。");

        public string CliConflictOptionDescription => T(
            "Conflict resolution policy when destination exists: ask, keep, or overwrite.",
            "目标文件已存在时的冲突处理策略：ask、keep 或 overwrite。",
            "目標檔案已存在時的衝突處理策略：ask、keep 或 overwrite。");

        public string CliLimitRateOptionDescription => T(
            "Limit download speed (e.g. 500K, 10M, 100Mbps, 0 for unlimited).",
            "限制下载速度（例如 500K、10M、100Mbps，0 表示不限速）。",
            "限制下載速度（例如 500K、10M、100Mbps，0 表示不限速）。");

        public string CliMirrorOptionDescription => T(
            "Add a mirror URL (can be specified multiple times).",
            "添加镜像下载链接（可多次指定）。",
            "新增鏡像下載連結（可多次指定）。");

        public string CliHashOptionDescription => T(
            "Expected file checksum (e.g. sha256:<hex> or <hex>).",
            "期望的文件校验哈希（例如 sha256:<hex> 或 <hex>）。",
            "期望的檔案校驗雜湊（例如 sha256:<hex> 或 <hex>）。");

        public string CliHeaderOptionDescription => T(
            "Add a custom HTTP header in 'Name: Value' format (can be specified multiple times).",
            "添加自定义 HTTP 请求头，格式为 'Name: Value'（可多次指定）。",
            "新增自訂 HTTP 請求標頭，格式為 'Name: Value'（可多次指定）。");

        public string CliProxyOptionDescription => T(
            "Proxy setting: URL (http://..., socks5://...), 'system', or 'direct'.",
            "代理设置：代理 URL（http://...、socks5://...）、'system' 或 'direct'。",
            "代理設定：代理 URL（http://...、socks5://...）、'system' 或 'direct'。");

        public string CliUserAgentOptionDescription => T(
            "Override the HTTP User-Agent header.",
            "覆盖 HTTP User-Agent 请求头。",
            "覆蓋 HTTP User-Agent 請求標頭。");

        public string CliRefererOptionDescription => T(
            "Override the HTTP Referer header.",
            "覆盖 HTTP Referer 请求头。",
            "覆蓋 HTTP Referer 請求標頭。");

        public string CliCookieOptionDescription => T(
            "Override the HTTP Cookie header.",
            "覆盖 HTTP Cookie 请求头。",
            "覆蓋 HTTP Cookie 請求標頭。");

        public string CliInsecureOptionDescription => T(
            "Allow insecure TLS/SSL server certificates for this run.",
            "本次运行允许不安全的 TLS/SSL 服务器证书。",
            "本次執行允許不安全的 TLS/SSL 伺服器憑證。");

        public string CliQuietOptionDescription => T(
            "Suppress non-essential informational notices.",
            "静默模式，抑制非必要提示输出。",
            "靜默模式，抑制非必要提示輸出。");

        public string CliHelpOptionDescription => T(
            "Show help and usage information.",
            "显示帮助与用法信息。",
            "顯示說明與用法資訊。");

        public string CliHelpDescriptionHeading => T(
            "Description:",
            "描述:",
            "描述:");

        public string CliVersionOptionDescription => T(
            "Show version information.",
            "显示版本信息。",
            "顯示版本資訊。");

        // ── Validation Errors ────────────────────────────────────────────────

        public string CliOverwriteConflictMismatchError(string conflictValue) => T(
            $"--overwrite cannot be combined with --conflict '{conflictValue}'. Use '--conflict overwrite' or omit --overwrite.",
            $"--overwrite 不能与 --conflict '{conflictValue}' 同时使用。请改用 '--conflict overwrite' 或省略 --overwrite。",
            $"--overwrite 無法與 --conflict '{conflictValue}' 同時使用。請改用 '--conflict overwrite' 或省略 --overwrite。");

        public string CliInvalidConflictError(string value) => T(
            $"Invalid --conflict value '{value}'. Expected: ask, keep, or overwrite.",
            $"无效的 --conflict 参数值 '{value}'。可选值：ask、keep、overwrite。",
            $"無效的 --conflict 參數值 '{value}'。可選值：ask、keep、overwrite。");

        public string CliInvalidLimitRateError(string value, string detail) => T(
            $"Invalid --limit-rate '{value}': {detail}",
            $"无效的 --limit-rate 参数 '{value}': {detail}",
            $"無效的 --limit-rate 參數 '{value}': {detail}");

        public string CliInvalidHashError(string value) => T(
            $"Invalid --hash value '{value}'. Expected format like 'sha256:<hex>' or a valid hex digest.",
            $"无效的 --hash 参数值 '{value}'。期望格式如 'sha256:<hex>' 或有效的十六进制摘要。",
            $"無效的 --hash 參數值 '{value}'。期望格式如 'sha256:<hex>' 或有效的十六進位摘要。");

        public string CliInvalidHeaderError(string value) => T(
            $"Invalid --header '{value}'. Expected 'Name: Value' format.",
            $"无效的 --header 参数 '{value}'，期望格式为 'Name: Value'。",
            $"無效的 --header 參數 '{value}'，期望格式為 'Name: Value'。");

        public string CliInvalidProxyError(string value) => T(
            $"Invalid --proxy '{value}'. Expected 'system', 'direct', or an http/https/socks5 URI.",
            $"无效的 --proxy 参数 '{value}'。期望为 'system'、'direct' 或有效的 http/https/socks5 地址。",
            $"無效的 --proxy 參數 '{value}'。期望為 'system'、'direct' 或有效的 http/https/socks5 位址。");

        public string CliInvalidOutputFileNameError(string value) => T(
            $"Invalid --output file name '{value}'. Use --dir to specify a directory.",
            $"无效的 --output 文件名 '{value}'。如需指定目录请使用 --dir。",
            $"無效的 --output 檔案名稱 '{value}'。如需指定目錄請使用 --dir。");

        public string CliMissingDownloadUrlError => T(
            "A download URL or curl command is required. Run with --help for usage, or run without arguments for interactive mode.",
            "请提供下载 URL 或 curl 命令。使用 --help 查看用法，或无参数运行进入交互模式。",
            "請提供下載 URL 或 curl 命令。使用 --help 查看用法，或無參數執行進入互動模式。");

        // ── Subcommand Descriptions & Outputs ────────────────────────────────

        public string CliResumeDescription => T(
            "List or resume incomplete download tasks.",
            "查看或恢复未完成的断点下载任务。",
            "檢視或恢復未完成的斷點下載任務。");

        public string CliResumeListDescription => T(
            "List incomplete download tasks in the save directory.",
            "列出保存目录中的未完成断点任务。",
            "列出儲存目錄中的未完成斷點任務。");

        public string CliResumeAllOptionDescription => T(
            "Resume all valid incomplete tasks.",
            "恢复所有有效的未完成任务。",
            "恢復所有有效的未完成任務。");

        public string CliResumeTargetArgDescription => T(
            "1-based task index (from 'resume list') or file name substring to resume.",
            "要恢复的任务序号（来自 'resume list'，从 1 开始）或文件名关键字。",
            "要恢復的任務序號（來自 'resume list'，從 1 開始）或檔案名稱關鍵字。");

        public string CliResumeNoTasksFound(string saveDir) => T(
            $"No incomplete download tasks found in: {saveDir}",
            $"在目录中未找到未完成的下载任务: {saveDir}",
            $"在目錄中未找到未完成的下載任務: {saveDir}");

        public string CliResumeTaskNotFound(string target) => T(
            $"No incomplete task matching '{target}' was found.",
            $"未找到匹配 '{target}' 的未完成任务。",
            $"未找到符合 '{target}' 的未完成任務。");

        public string CliConfigDescription => T(
            "Inspect, validate, or edit the configuration file.",
            "查看、校验或编辑配置文件。",
            "檢視、校驗或編輯設定檔。");

        public string CliConfigPathDescription => T(
            "Print the path to settings.superdownload.jsonc.",
            "输出 settings.superdownload.jsonc 配置文件路径。",
            "輸出 settings.superdownload.jsonc 設定檔路徑。");

        public string CliConfigShowDescription => T(
            "Display effective configuration settings.",
            "显示当前生效的配置项。",
            "顯示目前生效的設定項目。");

        public string CliConfigEditDescription => T(
            "Open settings.superdownload.jsonc in an editor ($VISUAL/$EDITOR or system default).",
            "使用编辑器打开 settings.superdownload.jsonc（优先 $VISUAL/$EDITOR 或系统默认）。",
            "使用編輯器開啟 settings.superdownload.jsonc（優先 $VISUAL/$EDITOR 或系統預設）。");

        public string CliConfigValidateDescription => T(
            "Validate settings.superdownload.jsonc syntax and key values.",
            "校验 settings.superdownload.jsonc 语法与关键配置值。",
            "校驗 settings.superdownload.jsonc 語法與關鍵設定值。");

        public string CliConfigValidNotice(string path) => T(
            $"Configuration is valid: {path}",
            $"配置文件校验通过: {path}",
            $"設定檔校驗通過: {path}");

        public string CliConfigValidationFailed(string path) => T(
            $"Configuration validation failed: {path}",
            $"配置文件校验失败: {path}",
            $"設定檔校驗失敗: {path}");

        public string CliConfigNoEditorFound => T(
            "No available editor was found. Set the VISUAL or EDITOR environment variable (e.g. export EDITOR=nano) and retry.",
            "未找到可用的文本编辑器。请设置 VISUAL 或 EDITOR 环境变量（例如 export EDITOR=nano）后重试。",
            "未找到可用的文字編輯器。請設定 VISUAL 或 EDITOR 環境變數（例如 export EDITOR=nano）後重試。");

        public string CliHistoryDescription => T(
            "View or clear download history.",
            "查看或清空下载历史记录。",
            "檢視或清空下載歷史記錄。");

        public string CliHistoryListDescription => T(
            "List recent download history entries.",
            "列出最近的下载历史记录。",
            "列出最近的下載歷史記錄。");

        public string CliHistoryClearDescription => T(
            "Clear all saved download history entries.",
            "清空所有已保存的下载历史记录。",
            "清空所有已儲存的下載歷史記錄。");

        public string CliHistoryLimitOptionDescription => T(
            "Maximum number of recent entries to display (default 20).",
            "最多显示的历史记录条数（默认 20）。",
            "最多顯示的歷史記錄筆數（預設 20）。");

        public string CliHistoryEmpty => T(
            "Download history is empty.",
            "暂无下载历史记录。",
            "目前沒有下載歷史記錄。");

        public string CliHistoryCleared => T(
            "Download history cleared.",
            "已清空下载历史记录。",
            "已清空下載歷史記錄。");

        public string CliUpdateDescription => T(
            "Check for SuperDownload application updates.",
            "检查 SuperDownload 应用更新。",
            "檢查 SuperDownload 應用程式更新。");

        public string CliUpdateChannelOptionDescription => T(
            "Update channel to check: stable or prerelease.",
            "指定检查的更新通道：stable 或 prerelease。",
            "指定檢查的更新通道：stable 或 prerelease。");

        public string CliInvalidUpdateChannelError(string value) => T(
            $"Invalid --channel '{value}'. Expected: stable or prerelease.",
            $"无效的 --channel 参数 '{value}'。可选值：stable、prerelease。",
            $"無效的 --channel 參數 '{value}'。可選值：stable、prerelease。");

        public string CliAboutDescription => T(
            "Display application version, platform, and terminal capability diagnostics.",
            "显示应用版本、运行平台与终端能力诊断信息。",
            "顯示應用程式版本、執行平台與終端能力診斷資訊。");

        public string CliCompletionDescription => T(
            "Generate shell auto-completion script for PowerShell, Bash, Zsh, or Fish.",
            "生成 PowerShell、Bash、Zsh 或 Fish 的命令行自动补全脚本。",
            "產生 PowerShell、Bash、Zsh 或 Fish 的命令列自動補全腳本。");

        public string CliCompletionShellArgDescription => T(
            "Target shell: powershell, bash, zsh, or fish.",
            "目标 Shell 类型：powershell、bash、zsh 或 fish。",
            "目標 Shell 類型：powershell、bash、zsh 或 fish。");

        public string CliCompletionCommandOptionDescription => T(
            "Executable name or alias to bind completions to (default: SuperDownload.ConsoleApp).",
            "要绑定补全的命令名称或别名（默认：SuperDownload.ConsoleApp）。",
            "要綁定補全的命令名稱或別名（預設：SuperDownload.ConsoleApp）。");

        public string CliUnsupportedShellError(string shell) => T(
            $"Unsupported shell '{shell}'. Supported shells: powershell, bash, zsh, fish.",
            $"不支持的 Shell 类型 '{shell}'。支持：powershell、bash、zsh、fish。",
            $"不支援的 Shell 類型 '{shell}'。支援：powershell、bash、zsh、fish。");

        public string CliConfigFileNotFoundReason => T("File not found", "文件不存在", "檔案不存在");
        public string CliConfigEmptyJsonReason => T("Empty JSON", "JSON 内容为空", "JSON 內容為空");
        public string CliUpdateAvailableLabel => T("Update available", "发现新版本", "發現新版本");
        public string CliUpToDateLabel => T("Up to date", "已是最新版本", "已是最新版本");
        public string CliUpdateCheckFailed(string detail) => T(
            $"Update check failed: {detail}",
            $"检查更新失败: {detail}",
            $"檢查更新失敗: {detail}");

        public string CliStatusOk => T("OK", "正常", "正常");
        public string CliStatusFail => T("FAIL", "失败", "失敗");
        public string CliStatusTampered => T("TAMPERED", "已篡改", "已竄改");

        public string CliEditorFileNotFound(string path) => T(
            $"File not found: {path}",
            $"找不到文件: {path}",
            $"找不到檔案: {path}");
    }
}
