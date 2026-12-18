using System;

namespace SuperDownload.ConsoleApp.Localization
{
    /// <summary>
    /// Session screen, performance monitor, and full-screen log viewer localized strings.
    /// 下载会话屏幕、性能监视器与全屏日志查看器的本地化文本。
    /// </summary>
    public sealed partial class ConsoleStrings
    {
        // Session Header / 会话顶部元数据栏
        public string SessionResumableLabel => IsZhCn ? "断点续传" : "Resumable";
        public string SessionMultiThreadLabel => IsZhCn ? "多线程" : "Multi-Thread";
        public string SessionYes => IsZhCn ? "是" : "Yes";
        public string SessionNo => IsZhCn ? "否" : "No";

        public string SessionResumableYes => IsZhCn ? "断点续传: 是" : "Resumable: Yes";
        public string SessionResumableNo => IsZhCn ? "断点续传: 否" : "Resumable: No";

        public string SessionMultiThreadYes(int chunkCount) => IsZhCn
            ? $"是 ({chunkCount} 块)"
            : $"Yes ({chunkCount} chunks)";

        public string SessionMultiThreadNo => IsZhCn ? "否 (单流)" : "No (Single-stream)";

        public string SessionMultiThreadTag(int chunkCount) => IsZhCn
            ? $"多线程: 是 ({chunkCount} 块)"
            : $"Multi-Thread: Yes ({chunkCount} chunks)";

        public string SessionSingleStreamTag => IsZhCn ? "多线程: 否 (单流)" : "Multi-Thread: No (Single-stream)";
        public string SessionProxyShort => IsZhCn ? "代理" : "Proxy";

        // Performance Monitor / 性能监视栏
        public string PerfCpuLabel => "CPU";
        public string PerfMemLabel => "Mem";
        public string PerfThreadsLabel => "Thr";
        public string PerfHandlesLabel => "Hnd";
        public string PerfDiskWriteLabel => "DiskW";
        public string PerfGcLabel => "GC";

        // Session Status Bar / 会话状态栏
        public string StatusThreadsActive => IsZhCn ? "线程(活跃, 原始)" : "Thr(Act, Init)";
        public string StatusIdleShort => IsZhCn ? "空闲" : "Idle";
        public string StatusStealsShort => IsZhCn ? "窃取" : "Steals";
        public string StatusChunks => IsZhCn ? "分块" : "Chunks";
        public string StatusLocationLabel => IsZhCn ? "位置" : "Loc";
        public string StatusHealthy => IsZhCn ? "正常" : "OK";

        public string StatusWarningsCount(int count) => IsZhCn
            ? $"{count} 警告"
            : $"{count}W";

        public string StatusErrorsCount(int count) => IsZhCn
            ? $"{count} 错误"
            : $"{count}E";

        // Session Action Bar / 会话底部功能栏
        public string ActionPauseLabel => IsZhCn ? "暂停" : "Pause";
        public string ActionResumeLabel => IsZhCn ? "继续" : "Resume";
        public string ActionBackKeepLabel => IsZhCn ? "挂起返回" : "Back(Keep)";
        public string ActionCancelLabel => IsZhCn ? "取消" : "Cancel";
        public string ActionExpandLog => IsZhCn ? "展开日志" : "Expand Logs";
        public string ActionSpeedLimitLabel => IsZhCn ? "限速" : "Limit";
        public string ActionTelemetryLabel => IsZhCn ? "遥测" : "Telemetry";
        public string TelemetryModeGeek => IsZhCn ? "详细" : "Detailed";
        public string TelemetryModeCompact => IsZhCn ? "紧凑" : "Compact";

        public string ActionTelemetryModeLabel(bool isGeek) => IsZhCn
            ? (isGeek ? "遥测:详细" : "遥测:紧凑")
            : (isGeek ? "Telemetry:Detailed" : "Telemetry:Compact");

        public string SessionTelemetryModeChangedNotice(bool isGeek) => IsZhCn
            ? (isGeek ? "已切换至详细遥测视图" : "已切换至紧凑遥测视图")
            : (isGeek ? "Switched to Detailed telemetry view" : "Switched to Compact telemetry view");

        public string SpeedLimitPromptLabel => IsZhCn
            ? "限速 (如 10M, 500K, 100Mbps, 0=不限): "
            : "Limit (10M, 500K, 100Mbps, 0=off): ";

        public string SpeedLimitInvalidInput(string reason) => IsZhCn
            ? $"无效限速: {reason}"
            : $"Invalid limit: {reason}";

        public string StatusSpeedLimitTag(string formattedLimit) => IsZhCn
            ? $"限速:{formattedLimit}"
            : $"Lim:{formattedLimit}";

        public string StatusSpeedUnlimitedTag => IsZhCn
            ? "不限速"
            : "Unlimited";

        public string SessionSpeedLimitChangedNotice(string formattedLimit) => IsZhCn
            ? $"已将实时下载限速调整为 {formattedLimit}"
            : $"Live speed limit set to {formattedLimit}";

        public string SessionSpeedLimitRemovedNotice => IsZhCn
            ? "已取消实时下载限速（全速下载）"
            : "Live speed limit disabled (unlimited)";

        // Full-Screen Log Viewer / 全屏日志查看器
        public string LogViewerTitle(int entryCount, int currentLine, int totalLines) => IsZhCn
            ? $"SuperDownload 完整日志 ({entryCount} 条 | 行 {currentLine}/{totalLines})"
            : $"SuperDownload Full Logs ({entryCount} entries | Line {currentLine}/{totalLines})";

        public string LogViewerEmpty => IsZhCn
            ? "暂无日志记录。"
            : "No log entries yet.";

        public string LogViewerActionScroll => IsZhCn ? "滚动" : "Scroll";
        public string LogViewerActionPage => IsZhCn ? "翻页" : "Page";
        public string LogViewerActionHomeEnd => IsZhCn ? "首/尾" : "Top/End";
        public string LogViewerActionBack => IsZhCn ? "返回" : "Back";

        public string LogViewerHint => IsZhCn
            ? "↑↓ 滚动  PgUp/PgDn 翻页  Esc 返回"
            : "↑↓ Scroll  PgUp/PgDn Page  Esc Back";

        // Hedged Request Racing / 对冲备份竞速日志
        public string FormatHedgedRequestWonBody(
            int winnerWorkerId,
            int originalWorkerId,
            int chunkIndex,
            string readableSize,
            TimeSpan elapsed) => IsZhCn
            ? $"线程 #{winnerWorkerId} 竞速备份胜出，接管慢速线程 #{originalWorkerId} 的分块 #{chunkIndex} ({readableSize}，用时 {elapsed.TotalSeconds:F2}s)"
            : $"Worker #{winnerWorkerId} won hedged race for Chunk #{chunkIndex} from slow Worker #{originalWorkerId} ({readableSize} in {elapsed.TotalSeconds:F2}s)";
    }
}
