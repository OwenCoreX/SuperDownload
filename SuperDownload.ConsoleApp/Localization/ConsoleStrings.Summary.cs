using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string SummaryScreenTitle(string fileName) => IsZhCn
            ? $"下载完成 ─ {fileName}"
            : $"Download Complete ─ {fileName}";

        public string SummaryScreenFailureTitle(string fileName) => IsZhCn
            ? $"下载失败 ─ {fileName}"
            : $"Download Failed ─ {fileName}";

        public string SummarySectionGeneral => IsZhCn ? "常规总结" : "General Summary";
        public string SummarySectionHashes => IsZhCn ? "哈希校验" : "Hash Checksums";
        public string SummarySectionWorkers => IsZhCn ? "工人总结" : "Worker Summary";
        public string SummarySectionWorkersWithScale(int barScalePercent) => IsZhCn
            ? $"工人总结 (进度条满格 = {barScalePercent}%)"
            : $"Worker Summary (Bar Full = {barScalePercent}%)";
        public string SummarySectionDiagnostics => IsZhCn ? "错误 / 警告总结" : "Errors & Warnings";

        public string SummaryLabelFileName => IsZhCn ? "文件名" : "File Name";
        public string SummaryLabelFileSize => IsZhCn ? "文件大小" : "File Size";
        public string SummaryLabelServerLocation => IsZhCn ? "服务器位置" : "Server Location";
        public string SummaryLabelPartialProgress => IsZhCn ? "已下载进度" : "Downloaded";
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
            ? $"[!]: 不支持 ({reason})"
            : $"[!]: Unsupported ({reason})";

        public string SummaryNoWorkers => IsZhCn ? "无工人统计数据" : "No worker statistics available";
        public string SummaryWorkerChunksShort(int chunks) => IsZhCn ? $"块:{chunks,3}" : $"C:{chunks,3}";
        public string SummaryWorkerStealsShort(int steals) => IsZhCn ? $"窃:{steals,2}" : $"S:{steals,2}";

        public string SummaryNoDiagnostics => IsZhCn
            ? "无错误或警告"
            : "No errors or warnings";

        public string SummaryDiagnosticsCounts(int warnings, int errors) => IsZhCn
            ? $"警告: {warnings}  |  错误: {errors}"
            : $"Warnings: {warnings}  |  Errors: {errors}";

        public string SummaryDiagnosticsBanner(int warnings, int errors, bool isDualColumn)
        {
            if (IsZhCn)
            {
                string where = isDualColumn ? "请查看右侧错误/警告总结" : "请查看下方错误/警告总结";
                if (warnings > 0 && errors > 0)
                {
                    return $"[!]: 本次下载过程中出现 {warnings} 个警告、{errors} 个错误，{where}";
                }

                if (errors > 0)
                {
                    return $"[!]: 本次下载过程中出现 {errors} 个错误，{where}";
                }

                return $"[!]: 本次下载过程中出现 {warnings} 个警告，{where}";
            }
            else
            {
                string where = isDualColumn ? "see Errors & Warnings on the right" : "see Errors & Warnings below";
                if (warnings > 0 && errors > 0)
                {
                    return $"[!]: {warnings} warning(s) and {errors} error(s) occurred during download — {where}";
                }

                if (errors > 0)
                {
                    return $"[!]: {errors} error(s) occurred during download — {where}";
                }

                return $"[!]: {warnings} warning(s) occurred during download — {where}";
            }
        }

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

        // Redownload conflict confirmation bar
        public string SummaryBarRedownloadKeep => IsZhCn ? "保留旧文件(重命名)" : "Keep Old (Rename)";
        public string SummaryBarRedownloadOverwrite => IsZhCn ? "覆盖旧文件(回收站)" : "Overwrite (Recycle)";
        public string SummaryBarCancelRedownload => IsZhCn ? "取消" : "Cancel";

        // Expected hash verification & clipboard paste-verify
        public string SummaryLabelExpectedHash => IsZhCn ? "预期哈希一致" : "Hash Match";
        public string SummaryLabelExpectedHashValue => IsZhCn ? "预期哈希值" : "Expected Hash";
        public string SummaryLabelExpectedHashSource => IsZhCn ? "哈希来源" : "Hash Source";
        public string SummaryHashMatchYes => IsZhCn ? "是" : "Yes";
        public string SummaryHashMatchNo => IsZhCn ? "否" : "No";

        public string SummaryHashVerifyMatch(string algorithm, string source) => IsZhCn
            ? $"是 ({algorithm}，来源: {source})"
            : $"Yes ({algorithm}, source: {source})";

        public string SummaryHashVerifyMismatch(string algorithm, string expectedHex, string actualHex) => IsZhCn
            ? $"否 ({algorithm}) 预期: {expectedHex} | 实际: {actualHex}"
            : $"No ({algorithm}) Expected: {expectedHex} | Actual: {actualHex}";

        public string SummaryHashVerifyBannerMatch(string algorithm) => IsZhCn
            ? $"完整性校验通过：{algorithm} 与预期哈希完全一致！"
            : $"Integrity Verified: {algorithm} matches expected checksum!";

        public string SummaryHashVerifyBannerMismatch(string algorithm) => IsZhCn
            ? $"[!]: 严重警告：{algorithm} 与预期哈希不匹配，文件可能已损坏或被篡改！"
            : $"[!]: INTEGRITY MISMATCH: {algorithm} does NOT match expected checksum — file may be corrupted or tampered!";

        public string SummaryBarVerifyPaste => IsZhCn ? "粘贴校验" : "Verify Hash";

        public string SummaryVerifyPasteMatched(string algorithm) => IsZhCn
            ? $"剪贴板哈希校验通过 ({algorithm}: 是)"
            : $"Clipboard hash verified ({algorithm}: Yes)";

        public string SummaryVerifyPasteMismatched(string algorithm) => IsZhCn
            ? $"[!]: 剪贴板哈希不匹配 ({algorithm}: 否)"
            : $"[!]: Clipboard hash mismatch ({algorithm}: No)";

        public string SummaryVerifyPasteInvalid => IsZhCn
            ? "剪贴板中未检测到有效哈希值（支持 MD5/SHA1/SHA256/SHA384/SHA512/CRC32）"
            : "No valid hash detected in clipboard (supports MD5/SHA1/SHA256/SHA384/SHA512/CRC32)";

        public string SummaryVerifyPasteNotComputed(string algorithm) => IsZhCn
            ? $"当前任务未计算 {algorithm} 哈希，无法直接比对"
            : $"{algorithm} was not computed for this task";
    }
}
