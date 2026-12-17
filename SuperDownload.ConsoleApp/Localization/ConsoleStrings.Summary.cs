using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string SummaryScreenTitle(string fileName) => IsZhCn
            ? $"下载完成 ─ {fileName}"
            : $"Download Complete ─ {fileName}";

        public string SummarySectionGeneral => IsZhCn ? "常规总结" : "General Summary";
        public string SummarySectionHashes => IsZhCn ? "哈希校验" : "Hash Checksums";
        public string SummarySectionWorkers => IsZhCn ? "工人总结" : "Worker Summary";
        public string SummarySectionDiagnostics => IsZhCn ? "错误 / 警告总结" : "Errors & Warnings";

        public string SummaryLabelFileName => IsZhCn ? "文件名" : "File Name";
        public string SummaryLabelFileSize => IsZhCn ? "文件大小" : "File Size";
        public string SummaryLabelMultiThread => IsZhCn ? "多线程下载" : "Multi-threaded";
        public string SummaryLabelChunks => IsZhCn ? "分块与窃取" : "Chunks & Steals";
        public string SummaryLabelTransferDuration => IsZhCn ? "实际下载耗时" : "Transfer Time";
        public string SummaryLabelAvgSpeed => IsZhCn ? "平均传输速度" : "Average Speed";
        public string SummaryLabelPeakSpeed => IsZhCn ? "最大下载速度" : "Peak Speed";
        public string SummaryLabelHashDuration => IsZhCn ? "哈希计算耗时" : "Hash Time";
        public string SummaryLabelTotalDuration => IsZhCn ? "端到端总耗时" : "End-to-End Time";
        public string SummaryLabelFilePath => IsZhCn ? "文件路径" : "File Path";
        public string SummaryLabelFolderPath => IsZhCn ? "保存目录" : "Folder Path";
        public string SummaryLabelLogPath => IsZhCn ? "日志路径" : "Log Path";

        public string SummaryMultiThreadYes => IsZhCn ? "是（多线程分块）" : "Yes (Multi-threaded)";
        public string SummaryMultiThreadNo => IsZhCn ? "否（单线程回退）" : "No (Single-stream fallback)";

        public string SummaryChunksDetail(int count, string initialSize, string lastSize, int steals) => IsZhCn
            ? $"{count} 块（初块 {initialSize}，尾块 {lastSize}，窃取 {steals} 次）"
            : $"{count} chunks (init {initialSize}, last {lastSize}, steals {steals})";

        public string SummaryHashesDisabled => IsZhCn ? "已禁用哈希校验" : "Hash verification disabled";
        public string SummaryHashUnsupported(string reason) => IsZhCn
            ? $"⚠ 不支持 ({reason})"
            : $"⚠ Unsupported ({reason})";

        public string SummaryNoWorkers => IsZhCn ? "无工人统计数据" : "No worker statistics available";
        public string SummaryWorkerChunksShort(int chunks) => IsZhCn ? $"块:{chunks}" : $"C:{chunks}";
        public string SummaryWorkerStealsShort(int steals) => IsZhCn ? $"窃:{steals}" : $"S:{steals}";

        public string SummaryNoDiagnostics => IsZhCn
            ? "✔ 无错误或警告"
            : "✔ No errors or warnings";

        public string SummaryDiagnosticsCounts(int warnings, int errors) => IsZhCn
            ? $"警告: {warnings}  |  错误: {errors}"
            : $"Warnings: {warnings}  |  Errors: {errors}";

        public string SummaryFocusHint => IsZhCn
            ? "←/→/Tab 切换栏  ↑/↓ 滚动"
            : "←/→/Tab Switch Pane  ↑/↓ Scroll";

        // Bottom htop bar items
        public string SummaryBarDone => IsZhCn ? "完成" : "Done";
        public string SummaryBarOpenFile => IsZhCn ? "打开文件" : "Open File";
        public string SummaryBarOpenFolder => IsZhCn ? "打开目录" : "Open Folder";
        public string SummaryBarDelete => IsZhCn ? "删除" : "Delete";
        public string SummaryBarRedownload => IsZhCn ? "重新下载" : "Redownload";
        public string SummaryBarShowLog => IsZhCn ? "显示日志" : "Show Log";
        public string SummaryBarToggleWorkers => IsZhCn ? "工人总结" : "Workers";
        public string SummaryBarQuit => IsZhCn ? "退出" : "Quit";

        // Delete confirmation bar
        public string SummaryBarConfirmDelete => IsZhCn ? "确认移入回收站" : "Confirm Recycle";
        public string SummaryBarCancelDelete => IsZhCn ? "取消" : "Cancel";
    }
}
