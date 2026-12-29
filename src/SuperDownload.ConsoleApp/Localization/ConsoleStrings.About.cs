namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TaskBarAboutLabel => T("About(A)", "关于(A)", "關於(A)");

        public string AboutScreenTitle => T(
            "SuperDownload.ConsoleApp | About",
            "SuperDownload.ConsoleApp | 关于",
            "SuperDownload.ConsoleApp | 關於");

        public string AboutTagline => T(
            "High-performance Multi-threaded Download Manager",
            "高性能命令行多线程下载器",
            "高效能命令列多執行緒下載器");

        public string AboutSectionIdentity => T("Identity", "基础信息", "基本資訊");
        public string AboutSectionRuntime => T("Runtime & Environment", "运行环境", "執行環境");
        public string AboutSectionHardware => T("Hardware Specs", "环境配置", "硬體規格");
        public string AboutSectionTerminal => T("Terminal Capabilities", "终端能力", "終端能力");
        public string AboutSectionDirectories => T("Key Directories", "关键路径", "關鍵路徑");
        public string AboutSectionDependencies => T("Open-Source Dependencies", "开源依赖", "開源相依性");

        public string AboutLabelProject => T("Project", "项目", "專案");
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

        public string AboutLabelConfigDir => T("Config", "配置", "設定");
        public string AboutLabelLogsDir => T("Logs", "日志", "日誌");
        public string AboutLabelDownloadDir => T("Downloads", "下载", "下載");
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
            "⚠ Failed to copy to clipboard on this terminal/platform.",
            "⚠ 复制到剪贴板失败（当前终端或系统不支持剪贴板写入）。",
            "⚠ 複製到剪貼簿失敗（目前終端或系統不支援剪貼簿寫入）。");

        public string AboutOpenedDirNotice(string path) => T(
            $"✓ Opened directory: {path}",
            $"✓ 已打开目录: {path}",
            $"✓ 已開啟目錄: {path}");

        public string AboutOpenDirFailedNotice(string path, string reason) => T(
            $"⚠ Failed to open directory ({path}): {reason}",
            $"⚠ 无法打开目录 ({path}): {reason}",
            $"⚠ 無法開啟目錄 ({path}): {reason}");
    }
}
