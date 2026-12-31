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
        public string SessionResumableLabel => T("Resumable", "断点续传", "斷點續傳");
        public string SessionMultiThreadLabel => T("Multi-Thread", "多线程", "多執行緒");
        public string SessionYes => T("Yes", "是", "是");
        public string SessionNo => T("No", "否", "否");

        public string SessionResumableYes => T("Resumable: Yes", "断点续传: 是", "斷點續傳: 是");
        public string SessionResumableNo => T("Resumable: No", "断点续传: 否", "斷點續傳: 否");

        public string SessionMultiThreadYes(int chunkCount) => T(
            $"Yes ({chunkCount} chunks)",
            $"是 ({chunkCount} 块)",
            $"是 ({chunkCount} 塊)");

        public string SessionMultiThreadNo => T("No (Single-stream)", "否 (单流)", "否 (單流)");

        public string SessionMultiThreadTag(int chunkCount) => T(
            $"Multi-Thread: Yes ({chunkCount} chunks)",
            $"多线程: 是 ({chunkCount} 块)",
            $"多執行緒: 是 ({chunkCount} 塊)");

        public string SessionSingleStreamTag => T("Multi-Thread: No (Single-stream)", "多线程: 否 (单流)", "多執行緒: 否 (單流)");
        public string SessionProxyShort => T("Proxy", "代理", "代理");

        // Performance Monitor / 性能监视栏
        public string PerfCpuLabel => "CPU";
        public string PerfMemLabel => "Mem";
        public string PerfThreadsLabel => "Thr";
        public string PerfHandlesLabel => "Hnd";
        public string PerfDiskWriteLabel => "DiskW";
        public string PerfGcLabel => "GC";

        // Session Status Bar / 会话状态栏
        public string StatusThreadsActive => T("Thr(Act, Init)", "线程(活跃, 原始)", "執行緒(活躍, 原始)");
        public string StatusIdleShort => T("Idle", "空闲", "閒置");
        public string StatusStealsShort => T("Steals", "窃取", "竊取");
        public string StatusHedgeShort => T("Hedge", "对冲", "對沖");
        public string StatusHedgeSummary(int started, int won) => T(
            $"{started} (W {won})",
            $"{started} (胜 {won})",
            $"{started} (勝 {won})");
        public string StatusMirrorsShort => T("Mirrors", "镜像", "鏡像");
        public string StatusMirrorsSummary(int available, int total) => T(
            $"{available}/{total} OK",
            $"{available}/{total} 可用",
            $"{available}/{total} 可用");
        public string StatusThrottleCooldownTag(int seconds) => T(
            $" ↓Throttle {seconds}s",
            $" ↓限流退避 {seconds}s",
            $" ↓限流退避 {seconds}s");
        public string StatusThrottledTag => T(
            " ↓Throttled",
            " ↓限流降速",
            " ↓限流降速");
        public string StatusDowngradedTag(int count) => count > 1
            ? T($" ↓Downgraded×{count}", $" ↓已降档×{count}", $" ↓已降檔×{count}")
            : T(" ↓Downgraded", " ↓已降档", " ↓已降檔");
        public string StatusChunks => T("Chunks", "分块", "分塊");
        public string StatusLocationLabel => T("Loc", "位置", "位置");
        public string StatusHealthy => T("OK", "正常", "正常");

        public string StatusWarningsCount(int count) => T($"{count}W", $"{count} 警告", $"{count} 警告");
        public string StatusErrorsCount(int count) => T($"{count}E", $"{count} 错误", $"{count} 錯誤");

        // Session Action Bar / 会话底部功能栏
        public string ActionPauseLabel => T("Pause", "暂停", "暫停");
        public string ActionResumeLabel => T("Resume", "继续", "繼續");
        public string ActionBackKeepLabel => T("Back(Keep)", "挂起返回", "掛起返回");
        public string ActionCancelLabel => T("Cancel", "取消", "取消");
        public string ActionExpandLog => T("Expand Logs", "展开日志", "展開日誌");
        public string ActionSpeedLimitLabel => T("Limit", "限速", "限速");
        public string ActionTelemetryLabel => T("Telemetry", "遥测", "遙測");
        public string TelemetryModeDetail => T("Detail", "详细", "詳細");
        public string TelemetryModeSimple => T("Simple", "简洁", "簡潔");

        public string ActionTelemetryModeLabel(bool isDetail) => T(
            isDetail ? "Telemetry:Detail" : "Telemetry:Simple",
            isDetail ? "遥测:详细" : "遥测:简洁",
            isDetail ? "遙測:詳細" : "遙測:簡潔");

        public string SessionTelemetryModeChangedNotice(bool isDetail) => T(
            isDetail ? "Switched to Detail telemetry view" : "Switched to Simple telemetry view",
            isDetail ? "已切换至详细遥测视图" : "已切换至简洁遥测视图",
            isDetail ? "已切換至詳細遙測檢視" : "已切換至簡潔遙測檢視");

        public string SpeedLimitPromptLabel => T(
            "Limit (10M, 500K, 100Mbps, 0=off): ",
            "限速 (如 10M, 500K, 100Mbps, 0=不限): ",
            "限速 (如 10M, 500K, 100Mbps, 0=不限): ");

        // Dynamic Terminal Tab Title / 动态终端标签页标题
        public string TabTitleSettings => T("Settings", "设置", "設定");
        public string TabTitleHistory => T("History", "历史记录", "歷史記錄");
        public string TabTitleAbout => T("About", "关于", "關於");
        public string TabTitleProbing => T("Probing...", "探测中...", "探測中...");
        public string TabTitleConfirm => T("Confirm", "确认", "確認");
        public string TabTitlePreparing => T("Preparing", "准备中", "準備中");
        public string TabTitlePaused => T("Paused", "已暂停", "已暫停");
        public string TabTitleHashing => T("Hashing", "校验中", "校驗中");
        public string TabTitleDone => T("Done", "已完成", "已完成");
        public string TabTitleFailed => T("Failed", "失败", "失敗");

        public string SpeedLimitInvalidInput(string reason) => T(
            $"Invalid limit: {reason}",
            $"无效限速: {reason}",
            $"無效限速: {reason}");

        public string StatusSpeedLimitTag(string formattedLimit) => T(
            $"Lim:{formattedLimit}",
            $"限速:{formattedLimit}",
            $"限速:{formattedLimit}");

        public string StatusSpeedUnlimitedTag => T("Unlimited", "不限速", "不限速");

        public string SessionSpeedLimitChangedNotice(string formattedLimit) => T(
            $"Live speed limit set to {formattedLimit}",
            $"已将实时下载限速调整为 {formattedLimit}",
            $"已將即時下載限速調整為 {formattedLimit}");

        public string SessionSpeedLimitRemovedNotice => T(
            "Live speed limit disabled (unlimited)",
            "已取消实时下载限速（全速下载）",
            "已取消即時下載限速（全速下載）");

        // Full-Screen Log Viewer / 全屏日志查看器
        public string LogViewerTitle(int entryCount, int currentLine, int totalLines) => T(
            $"SuperDownload Full Logs ({entryCount} entries | Line {currentLine}/{totalLines})",
            $"SuperDownload 完整日志 ({entryCount} 条 | 行 {currentLine}/{totalLines})",
            $"SuperDownload 完整日誌 ({entryCount} 筆 | 行 {currentLine}/{totalLines})");

        public string LogViewerEmpty => T("No log entries yet.", "暂无日志记录。", "尚無日誌紀錄。");

        public string LogViewerActionScroll => T("Scroll", "滚动", "捲動");
        public string LogViewerActionPage => T("Page", "翻页", "翻頁");
        public string LogViewerActionHomeEnd => T("Top/End", "首/尾", "首/尾");
        public string LogViewerActionBack => T("Back", "返回", "返回");

        public string LogViewerHint => T(
            "↑↓ Scroll  PgUp/PgDn Page  Esc Back",
            "↑↓ 滚动  PgUp/PgDn 翻页  Esc 返回",
            "↑↓ 捲動  PgUp/PgDn 翻頁  Esc 返回");

        // Hedged Request Racing / 对冲备份竞速日志
        public string FormatHedgedRequestWonBody(
            int winnerWorkerId,
            int originalWorkerId,
            int chunkIndex,
            string readableSize,
            TimeSpan elapsed) => T(
            $"Worker #{winnerWorkerId} won hedged race for Chunk #{chunkIndex} from slow Worker #{originalWorkerId} ({readableSize} in {elapsed.TotalSeconds:F2}s)",
            $"线程 #{winnerWorkerId} 竞速备份胜出，接管慢速线程 #{originalWorkerId} 的分块 #{chunkIndex} ({readableSize}，用时 {elapsed.TotalSeconds:F2}s)",
            $"執行緒 #{winnerWorkerId} 競速備份勝出，接管慢速執行緒 #{originalWorkerId} 的分塊 #{chunkIndex} ({readableSize}，耗時 {elapsed.TotalSeconds:F2}s)");
    }
}
