namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TaskBarAboutLabel => T("About(A)", "关于(A)", "關於(A)");

        public string AboutUpdateKey => T("Check Updates", "检查更新", "檢查更新");
        public string AboutUpdateBadgeNew(string latestVersion) => T($"New: {latestVersion}", $"发现新版本 {latestVersion}", $"發現新版本 {latestVersion}");
        public string AboutUpdateBadgeLatest => T("Up to date", "已是最新", "已是最新");
        public string AboutUpdateBadgeChecking => T("Checking...", "检查中...", "檢查中...");

        public string AboutScreenTitle => T(
            "SuperDownload.ConsoleApp | About",
            "SuperDownload.ConsoleApp | 关于",
            "SuperDownload.ConsoleApp | 關於");

        public string AboutTagline => T(
            "A high-performance, multi-threaded download manager built with C# and .NET.",
            "基于 C# 与 .NET 构建的高性能多线程下载管理器。",
            "基於 C# 與 .NET 建構的高效能多執行緒下載管理器。");

        public string AboutEngineDescription => T(
            "SwarmShift™ - Swarm scheduling, dynamic shifting—connections swarm the file, chunks transfer live to idle workers, and aggressiveness adapts automatically to network conditions.",
            "SwarmShift™ - 蜂群调度，动态换挡——连接如蜂群扑向文件，分块在空闲者之间实时转移，激进程度随网络状况自动升降。",
            "SwarmShift™ - 蜂群排程，動態換檔——連線如蜂群撲向檔案，分塊在閒置者之間即時轉移，激進程度隨網路狀況自動升降。");

        public string AboutSectionAll => T("All", "全部", "全部");
        public string AboutSectionIdentity => T("Identity", "基础信息", "基本資訊");
        public string AboutSectionRuntime => T("Runtime & Environment", "运行环境", "執行環境");
        public string AboutSectionRuntimeShort => T("Runtime", "运行环境", "執行環境");
        public string AboutSectionHardware => T("Hardware Specs", "环境配置", "硬體規格");
        public string AboutSectionHardwareShort => T("Hardware", "环境配置", "硬體規格");
        public string AboutSectionTerminal => T("Terminal Capabilities", "终端能力", "終端能力");
        public string AboutSectionTerminalShort => T("Terminal", "终端能力", "終端能力");
        public string AboutSectionDirectories => T("Key Directories", "关键路径", "關鍵路徑");
        public string AboutSectionDirectoriesShort => T("Paths", "关键路径", "關鍵路徑");
        public string AboutSectionOpenSource => T("Open Source", "开源项目", "開源專案");
        public string AboutSectionDependencies => T("Open-Source Dependencies", "开源依赖", "開源相依性");
        public string AboutSectionDependenciesShort => T("Deps", "开源依赖", "開源相依性");

        public string AboutLabelProject => T("Project", "项目", "專案");
        public string AboutLabelEngine => T("Engine", "引擎", "引擎");
        public string AboutLabelVersion => T("Version", "版本", "版本");
        public string AboutLabelAuthor => T("Copyright", "版权", "版權");

        public string AboutLabelDotNet => ".NET";
        public string AboutLabelOs => T("OS", "系统", "系統");
        public string AboutLabelDeployment => T("Mode", "模式", "模式");

        public string AboutLabelCpu => "CPU";
        public string AboutLabelMemory => T("Memory", "内存", "記憶體");
        public string AboutLabelGpu => T("GPU", "显卡", "顯示卡");
        public string AboutLabelNic => T("NIC", "网卡", "網路卡");
        public string AboutHardwareUnknown => T("Unknown", "未知", "未知");

        public string AboutLabelTerminal => T("Terminal", "终端", "終端");
        public string AboutLabelColor => T("Color", "色彩", "色彩");
        public string AboutLabelFeatures => T("Features", "能力", "能力");
        public string AboutTerminalRedirected => T("Redirected / Non-TTY", "重定向 / 非交互终端", "重新導向 / 非互動終端");
        public string AboutTerminalColorTrueColor => T("TrueColor (24-bit)", "真彩色 (24-bit)", "真彩色 (24-bit)");
        public string AboutTerminalColor256 => T("256-Color (8-bit)", "256 色 (8-bit)", "256 色 (8-bit)");
        public string AboutTerminalColor16Ansi => T("16-Color (ANSI)", "16 色 (ANSI)", "16 色 (ANSI)");
        public string AboutTerminalColor16Legacy => T("16-Color (Legacy)", "16 色 (传统模式)", "16 色 (傳統模式)");
        public string AboutTerminalColorNone => T("None", "无色彩", "無色彩");
        public string AboutTerminalCapAnsiVt => "ANSI/VT";
        public string AboutTerminalCapAltScreen => T("Alt Screen", "备用屏幕", "備用螢幕");
        public string AboutTerminalCapTaskbarProgress => T("Taskbar (OSC 9;4)", "任务栏进度(OSC 9;4)", "工作列進度(OSC 9;4)");
        public string AboutTerminalCapTaskbarDisabled => T("Taskbar (disabled)", "任务栏进度(已禁用)", "工作列進度(已停用)");
        public string AboutTerminalCapMouse => T("Mouse", "鼠标交互", "滑鼠互動");
        public string AboutTerminalCapUnicode => "Unicode";
        public string AboutTerminalCapClipboard => T("Clipboard", "剪贴板", "剪貼簿");

        public string AboutCapReasonRedirected => T(
            "Standard input/output is redirected (non-interactive terminal)",
            "标准输入或输出已重定向（非交互终端）",
            "標準輸入或輸出已重新導向（非互動終端）");

        public string AboutCapReasonDumbTerm => T(
            "Disabled because TERM=dumb",
            "环境变量 TERM=dumb 禁用了终端控制序列",
            "環境變數 TERM=dumb 停用了終端控制序列");

        public string AboutCapReasonVtUnavailable => T(
            "Terminal did not enable ANSI/VT virtual terminal processing",
            "终端未启用或不支持 ANSI/VT 虚拟终端模式",
            "終端未啟用或不支援 ANSI/VT 虛擬終端模式");

        public string AboutCapReasonRequiresVt => T(
            "Requires ANSI/VT support, which is currently disabled",
            "依赖 ANSI/VT 支持，当前终端未启用 VT 模式",
            "相依於 ANSI/VT 支援，目前終端未啟用 VT 模式");

        public string AboutCapReasonTaskbarOptOut => T(
            "Disabled by environment variable SUPERDOWNLOAD_NO_TASKBAR_PROGRESS",
            "已被环境变量 SUPERDOWNLOAD_NO_TASKBAR_PROGRESS 禁用",
            "已被環境變數 SUPERDOWNLOAD_NO_TASKBAR_PROGRESS 停用");

        public string AboutCapReasonTaskbarDisabledByConfig => T(
            "Disabled in settings (EnableTaskbarProgress = false)",
            "已在设置中关闭（EnableTaskbarProgress = false）",
            "已在設定中關閉（EnableTaskbarProgress = false）");

        public string AboutCapReasonTaskbarLimited => T(
            "Terminal is not in the known OSC 9;4 list; progress sequences are sent, but display depends on the terminal",
            "当前终端未在已知 OSC 9;4 支持列表中，已发送进度序列但是否显示取决于终端",
            "目前終端未在已知 OSC 9;4 支援清單中，已傳送進度序列但是否顯示取決於終端");

        public string AboutCapReasonMouseRedirected => T(
            "Standard input is redirected, so mouse events cannot be read",
            "标准输入已重定向，无法接收鼠标事件",
            "標準輸入已重新導向，無法接收滑鼠事件");

        public string AboutCapReasonMouseNonWindows => T(
            "Native console mouse input is currently Windows-only; non-Windows uses keyboard navigation",
            "原生控制台鼠标事件当前仅支持 Windows，当前平台使用键盘交互",
            "原生主控台滑鼠事件目前僅支援 Windows，目前平台使用鍵盤互動");

        public string AboutCapReasonNonUtf8(string encoding) => T(
            $"Console output encoding is {encoding} (not UTF-8); some icons or wide characters may not render properly",
            $"当前终端输出编码为 {encoding}（非 UTF-8），部分图标与宽字符可能显示异常",
            $"目前終端輸出編碼為 {encoding}（非 UTF-8），部分圖示與寬字元可能顯示異常");

        public string AboutCapReasonClipboardNonWindows => T(
            "No native Win32 clipboard API on this OS; copying falls back to external tools (pbcopy/wl-copy/xclip/xsel)",
            "当前非 Windows 平台无原生剪贴板 API，复制时将尝试调用外部工具（pbcopy/wl-copy/xclip/xsel）",
            "目前非 Windows 平台無原生剪貼簿 API，複製時將嘗試呼叫外部工具（pbcopy/wl-copy/xclip/xsel）");

        public string AboutLabelConfigDir => T("Config", "配置", "設定");
        public string AboutLabelLogsDir => T("Logs", "日志", "日誌");
        public string AboutLabelDownloadDir => T("Downloads", "下载", "下載");
        public string AboutLabelRepo => T("Repo", "仓库", "倉庫");
        public string AboutLabelFeedback => T("Feedback", "反馈", "回饋");
        public string AboutOpenSourceFeedback => T(
            "We look forward to your bug reports, feedback, and suggestions — feel free to submit an Issue.",
            "很期待大家发现种种问题和错误，或者是提出意见，并提交到 Issue。",
            "很期待大家發現種種問題和錯誤，或者是提出意見，並提交到 Issue。");
        public string AboutOpenRepoAction => T("Open Repository", "打开仓库主页", "開啟倉庫首頁");
        public string AboutOpenIssuesAction => T("Open Issues", "打开 Issue 页面", "開啟 Issue 頁面");
        public string AboutTempFileHint => T(
            "(temp chunks: *.superdownload.downloading)",
            "（临时块: *.superdownload.downloading）",
            "（暫存塊: *.superdownload.downloading）");

        public string AboutDepsDirectSummary(int directCount, int transitiveCount) => T(
            transitiveCount > 0
                ? $"{directCount} direct ({transitiveCount} transitive hidden, press T to toggle)"
                : $"{directCount} direct",
            transitiveCount > 0
                ? $"直接依赖 {directCount} 项（另有 {transitiveCount} 项传递依赖，按 T 展开）"
                : $"直接依赖 {directCount} 项",
            transitiveCount > 0
                ? $"直接相依 {directCount} 項（另有 {transitiveCount} 項傳遞相依，按 T 展開）"
                : $"直接相依 {directCount} 項");

        public string AboutDepsAllSummary(int directCount, int transitiveCount) => T(
            $"All {directCount + transitiveCount} ({directCount} direct + {transitiveCount} transitive, press T to collapse)",
            $"全部依赖 {directCount + transitiveCount} 项（直接 {directCount} + 传递 {transitiveCount}，按 T 收起）",
            $"全部相依 {directCount + transitiveCount} 項（直接 {directCount} + 傳遞 {transitiveCount}，按 T 收合）");

        public string AboutDepsTransitiveTag => T("[transitive]", "[传递]", "[傳遞]");
        public string AboutDepsUnavailable => T(
            "(.deps.json not found; may be unavailable in single-file/trimmed builds)",
            "（未找到 .deps.json，单文件发布或裁剪模式下可能不可用）",
            "（找不到 .deps.json，單一檔案發佈或裁切模式下可能無法使用）");

        public string AboutBarCopyReport => T("Copy Report", "复制报告", "複製報告");
        public string AboutBarShowAllDeps => T("All Deps", "全部依赖", "全部相依");
        public string AboutBarDirectDeps => T("Direct Deps", "仅直接依赖", "僅直接相依");
        public string AboutBarOpenLogs => T("Open Logs", "打开日志目录", "開啟日誌目錄");
        public string AboutBarOpenConfig => T("Open Config", "打开配置目录", "開啟設定目錄");
        public string AboutBarBack => T("Back", "返回", "返回");

        public string AboutCopiedNotice => T(
            "✓ Diagnostic report copied to clipboard. Ready to paste into a GitHub Issue.",
            "✓ 已将环境体检报告复制到剪贴板，可直接粘贴到 GitHub Issue。",
            "✓ 已將環境檢測報告複製到剪貼簿，可直接貼上到 GitHub Issue。");

        public string AboutCopyFailedNotice => T(
            "!: Failed to copy to clipboard on this terminal/platform.",
            "!: 复制到剪贴板失败（当前终端或系统不支持剪贴板写入）。",
            "!: 複製到剪貼簿失敗（目前終端或系統不支援剪貼簿寫入）。");

        public string AboutOpenedDirNotice(string path) => T(
            $"✓ Opened directory: {path}",
            $"✓ 已打开目录: {path}",
            $"✓ 已開啟目錄: {path}");

        public string AboutOpenDirFailedNotice(string path, string reason) => T(
            $"!: Failed to open directory ({path}): {reason}",
            $"!: 无法打开目录 ({path}): {reason}",
            $"!: 無法開啟目錄 ({path}): {reason}");

        public string AboutOpenedUrlNotice(string url) => T(
            $"✓ Opened link: {url}",
            $"✓ 已打开链接: {url}",
            $"✓ 已開啟連結: {url}");

        public string AboutOpenUrlFailedNotice(string url, string reason) => T(
            $"!: Failed to open link ({url}): {reason}",
            $"!: 无法打开链接 ({url}): {reason}",
            $"!: 無法開啟連結 ({url}): {reason}");
    }
}
