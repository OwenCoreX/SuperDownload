namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TaskBarAboutLabel => IsZhCn
            ? "关于(A)"
            : "About(A)";

        public string AboutScreenTitle => IsZhCn
            ? "SuperDownload.ConsoleApp | 关于"
            : "SuperDownload.ConsoleApp | About";

        public string AboutTagline => IsZhCn
            ? "高性能命令行多线程下载器"
            : "High-performance Multi-threaded Download Manager";

        public string AboutSectionIdentity => IsZhCn
            ? "基础信息"
            : "Identity";

        public string AboutSectionRuntime => IsZhCn
            ? "运行环境"
            : "Runtime & Environment";

        public string AboutSectionHardware => IsZhCn
            ? "环境配置"
            : "Hardware Specs";

        public string AboutSectionDirectories => IsZhCn
            ? "关键路径"
            : "Key Directories";

        public string AboutSectionDependencies => IsZhCn
            ? "开源依赖"
            : "Open-Source Dependencies";

        public string AboutLabelProject => IsZhCn ? "项目" : "Project";
        public string AboutLabelVersion => IsZhCn ? "版本" : "Version";
        public string AboutLabelAuthor => IsZhCn ? "版权" : "Copyright";

        public string AboutLabelDotNet => IsZhCn ? ".NET" : ".NET";
        public string AboutLabelOs => IsZhCn ? "系统" : "OS";
        public string AboutLabelDeployment => IsZhCn ? "模式" : "Mode";

        public string AboutLabelCpu => "CPU";
        public string AboutLabelMemory => IsZhCn ? "内存" : "Memory";
        public string AboutLabelGpu => IsZhCn ? "显卡" : "GPU";
        public string AboutLabelNic => IsZhCn ? "网卡" : "NIC";
        public string AboutHardwareUnknown => IsZhCn ? "未知" : "Unknown";

        public string AboutLabelConfigDir => IsZhCn ? "配置" : "Config";
        public string AboutLabelLogsDir => IsZhCn ? "日志" : "Logs";
        public string AboutLabelDownloadDir => IsZhCn ? "下载" : "Downloads";
        public string AboutTempFileHint => IsZhCn
            ? "（临时块: *.superdownload.downloading）"
            : "(temp chunks: *.superdownload.downloading)";

        public string AboutDepsDirectSummary(int directCount, int transitiveCount) => IsZhCn
            ? transitiveCount > 0
                ? $"直接依赖 {directCount} 项（另有 {transitiveCount} 项传递依赖，按 T 展开）"
                : $"直接依赖 {directCount} 项"
            : transitiveCount > 0
                ? $"{directCount} direct ({transitiveCount} transitive hidden, press T to toggle)"
                : $"{directCount} direct";

        public string AboutDepsAllSummary(int directCount, int transitiveCount) => IsZhCn
            ? $"全部依赖 {directCount + transitiveCount} 项（直接 {directCount} + 传递 {transitiveCount}，按 T 收起）"
            : $"All {directCount + transitiveCount} ({directCount} direct + {transitiveCount} transitive, press T to collapse)";

        public string AboutDepsTransitiveTag => IsZhCn ? "[传递]" : "[transitive]";
        public string AboutDepsUnavailable => IsZhCn
            ? "（未找到 .deps.json，单文件发布或裁剪模式下可能不可用）"
            : "(.deps.json not found; may be unavailable in single-file/trimmed builds)";

        public string AboutBarCopyReport => IsZhCn ? "复制报告" : "Copy Report";
        public string AboutBarShowAllDeps => IsZhCn ? "全部依赖" : "All Deps";
        public string AboutBarDirectDeps => IsZhCn ? "仅直接依赖" : "Direct Deps";
        public string AboutBarOpenLogs => IsZhCn ? "打开日志目录" : "Open Logs";
        public string AboutBarOpenConfig => IsZhCn ? "打开配置目录" : "Open Config";
        public string AboutBarBack => IsZhCn ? "返回" : "Back";

        public string AboutCopiedNotice => IsZhCn
            ? "✓ 已将环境体检报告复制到剪贴板，可直接粘贴到 GitHub Issue。"
            : "✓ Diagnostic report copied to clipboard. Ready to paste into a GitHub Issue.";

        public string AboutCopyFailedNotice => IsZhCn
            ? "⚠ 复制到剪贴板失败（当前终端或系统不支持剪贴板写入）。"
            : "⚠ Failed to copy to clipboard on this terminal/platform.";

        public string AboutOpenedDirNotice(string path) => IsZhCn
            ? $"✓ 已打开目录: {path}"
            : $"✓ Opened directory: {path}";

        public string AboutOpenDirFailedNotice(string path, string reason) => IsZhCn
            ? $"⚠ 无法打开目录 ({path}): {reason}"
            : $"⚠ Failed to open directory ({path}): {reason}";
    }
}
