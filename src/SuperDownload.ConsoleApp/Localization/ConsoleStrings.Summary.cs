using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string SummaryScreenTitle(string fileName) => T(
            $"Download Complete ─ {fileName}",
            $"下载完成 ─ {fileName}",
            $"下載完成 ─ {fileName}");

        public string SummaryScreenHtmlWarningTitle(string fileName) => T(
            $"Download Complete (HTML Warning) ─ {fileName}",
            $"下载完成（HTML 警告）─ {fileName}",
            $"下載完成（HTML 警告）─ {fileName}");

        public string SummaryScreenFailureTitle(string fileName) => T(
            $"Download Failed ─ {fileName}",
            $"下载失败 ─ {fileName}",
            $"下載失敗 ─ {fileName}");

        public string SummarySectionAll => T("All", "全部", "全部");
        public string SummarySectionGeneral => T("General Summary", "常规总结", "一般總結");
        public string SummarySectionGeneralShort => T("General", "常规总结", "一般總結");
        public string SummarySectionHashes => T("Hash Checksums", "哈希校验", "雜湊校驗");
        public string SummarySectionWorkers => T("Worker Summary", "分块下载任务详情", "分塊下載任務詳情");
        public string SummarySectionWorkersShort => T("Workers", "分块下载任务详情", "分塊下載任務詳情");
        public string SummarySectionWorkersWithScale(int barScalePercent) => T(
            $"Worker Summary (Bar Full = {barScalePercent}%)",
            $"分块下载任务详情 (进度条满格 = {barScalePercent}%)",
            $"分塊下載任務詳情 (進度條滿格 = {barScalePercent}%)");
        public string SummarySectionDiagnostics => T("Errors & Warnings", "错误 / 警告总结", "錯誤 / 警告總結");
        public string SummarySectionDiagnosticsShort => T("Diagnostics", "错误/警告", "錯誤/警告");
        public string SummarySectionDiagnosticsTab(int issueCount) => issueCount > 0
            ? $"{SummarySectionDiagnosticsShort} ({issueCount})"
            : SummarySectionDiagnosticsShort;

        public string SummaryLabelFileName => T("File Name", "文件名", "檔案名稱");
        public string SummaryLabelFileSize => T("File Size", "文件大小", "檔案大小");
        public string SummaryLabelContentWarning => T("Content Warning", "内容警告", "內容警告");
        public string SummaryHtmlContentDetailValue => T(
            "⚠ HTML webpage detected (possible anti-crawl challenge, login, or error page)",
            "⚠ 检测到 HTML 网页内容（可能是反爬验证页、登录页或错误页）",
            "⚠ 偵測到 HTML 網頁內容（可能是反爬驗證頁、登入頁或錯誤頁）");
        public string SummaryHtmlContentBanner => T(
            "[!]: WARNING: Downloaded content is an HTML webpage (possible anti-crawl verification, login, or error page) — press 3 for Diagnostics",
            "[!]: 警告：下载到的内容是 HTML 网页（可能是反爬验证页、登录页或错误页），请注意甄别！按 3 查看「错误/警告」",
            "[!]: 警告：下載到的內容是 HTML 網頁（可能是反爬驗證頁、登入頁或錯誤頁），請注意甄別！按 3 查看「錯誤/警告」");
        public string SummaryLabelServerLocation => T("Server Location", "服务器位置", "伺服器位置");
        public string SummaryLabelPartialProgress => T("Downloaded", "已下载进度", "已下載進度");
        public string SummaryLabelMultiThread => T("Multi-threaded", "多线程下载", "多執行緒下載");
        public string SummaryLabelChunks => T("Chunks & Steals", "分块与窃取", "分塊與竊取");
        public string SummaryLabelTransferDuration => T("Transfer Time", "实际下载耗时", "實際下載耗時");
        public string SummaryLabelAvgSpeed => T("Average Speed", "平均传输速度", "平均傳輸速度");
        public string SummaryLabelPeakSpeed => T("Peak Speed", "最大下载速度", "最大下載速度");
        public string SummaryLabelHashDuration => T("Hash Time", "哈希计算耗时", "雜湊計算耗時");
        public string SummaryLabelTotalDuration => T("End-to-End Time", "端到端总耗时", "端對端總耗時");
        public string SummaryLabelFilePath => T("File Path", "文件路径", "檔案路徑");
        public string SummaryLabelFolderPath => T("Folder Path", "保存目录", "儲存目錄");
        public string SummaryLabelLogPath => T("Log Path", "日志路径", "日誌路徑");

        public string SummaryMultiThreadYes => T("Yes (Multi-threaded)", "是（多线程分块）", "是（多執行緒分塊）");
        public string SummaryMultiThreadNo => T("No (Single-stream fallback)", "否（单线程回退）", "否（單執行緒回退）");

        public string SummaryChunksDetail(int count, string initialSize, string lastSize, int steals) => T(
            $"{count} chunks (init {initialSize}, last {lastSize}, steals {steals})",
            $"{count} 块（初块 {initialSize}，尾块 {lastSize}，窃取 {steals} 次）",
            $"{count} 塊（初塊 {initialSize}，尾塊 {lastSize}，竊取 {steals} 次）");

        public string SummaryHashesDisabled => T("Hash verification disabled", "已禁用哈希校验", "已停用雜湊校驗");
        public string SummaryHashUnsupported(string reason) => T(
            $"[!]: Unsupported ({reason})",
            $"[!]: 不支持 ({reason})",
            $"[!]: 不支援 ({reason})");

        public string SummaryNoWorkers => T("No worker statistics available", "无工人统计数据", "無工人統計資料");
        public string SummaryWorkerChunksShort(int chunks) => T($"C:{chunks,3}", $"块:{chunks,3}", $"塊:{chunks,3}");
        public string SummaryWorkerStealsShort(int steals) => T($"S:{steals,2}", $"窃:{steals,2}", $"竊:{steals,2}");

        public string SummaryNoDiagnostics => T("No errors or warnings", "无错误或警告", "無錯誤或警告");

        public string SummaryDiagnosticsCounts(int warnings, int errors) => T(
            $"Warnings: {warnings}  |  Errors: {errors}",
            $"警告: {warnings}  |  错误: {errors}",
            $"警告: {warnings}  |  錯誤: {errors}");

        public string SummaryDiagnosticsBanner(int warnings, int errors)
        {
            if (IsZhTw)
            {
                if (warnings > 0 && errors > 0)
                {
                    return $"[!]: 本次下載過程中出現 {warnings} 個警告、{errors} 個錯誤，按 3 切換至「{SummarySectionDiagnosticsShort}」查看詳情";
                }

                if (errors > 0)
                {
                    return $"[!]: 本次下載過程中出現 {errors} 個錯誤，按 3 切換至「{SummarySectionDiagnosticsShort}」查看詳情";
                }

                return $"[i] 已自動恢復：下載途中發生 {warnings} 次輕微警告，檔案已完整下載，按 3 查看「{SummarySectionDiagnosticsShort}」";
            }

            if (IsZhCn)
            {
                if (warnings > 0 && errors > 0)
                {
                    return $"[!]: 本次下载过程中出现 {warnings} 个警告、{errors} 个错误，按 3 切换至「{SummarySectionDiagnosticsShort}」查看详情";
                }

                if (errors > 0)
                {
                    return $"[!]: 本次下载过程中出现 {errors} 个错误，按 3 切换至「{SummarySectionDiagnosticsShort}」查看详情";
                }

                return $"[i] 已自动恢复：下载途中发生 {warnings} 次轻微警告，文件已完整下载，按 3 查看「{SummarySectionDiagnosticsShort}」";
            }
            else
            {
                if (warnings > 0 && errors > 0)
                {
                    return $"[!]: {warnings} warning(s) and {errors} error(s) occurred during download — press 3 for {SummarySectionDiagnosticsShort}";
                }

                if (errors > 0)
                {
                    return $"[!]: {errors} error(s) occurred during download — press 3 for {SummarySectionDiagnosticsShort}";
                }

                return $"[i] Auto-recovered: {warnings} minor warning(s) during download (0 errors) — file complete, press 3 for {SummarySectionDiagnosticsShort}";
            }
        }

        // Bottom htop bar items
        public string SummaryBarDone => T("Done", "完成", "完成");
        public string SummaryBarOpenFile => T("Open File", "打开文件", "開啟檔案");
        public string SummaryBarOpenFolder => T("Open Folder", "打开目录", "開啟目錄");
        public string SummaryBarDelete => T("Delete", "删除", "刪除");
        public string SummaryBarRedownload => T("Redownload", "重新下载", "重新下載");
        public string SummaryBarShowLog => T("Show Log", "显示日志", "顯示日誌");
        public string SummaryBarErrorDetails => T("Error Details", "错误详细信息", "錯誤詳細資訊");
        public string SummaryBarQuit => T("Quit", "退出", "離開");

        public string SummaryErrorDetailsTitle(string fileName) => T(
            $"Error Details ─ {fileName}",
            $"错误详细信息 ─ {fileName}",
            $"錯誤詳細資訊 ─ {fileName}");
        public string SummaryErrorDetailsBarCopy => T("Copy", "复制", "複製");
        public string SummaryErrorDetailsBarBack => T("Back", "返回", "返回");
        public string SummaryErrorDetailsCopiedNotice => T(
            "✓ Copied exception details to clipboard.",
            "✓ 已复制错误详细信息到剪贴板。",
            "✓ 已複製錯誤詳細資訊到剪貼簿。");
        public string SummaryErrorDetailsCopyFailedNotice => T(
            "Failed to copy to clipboard.",
            "复制到剪贴板失败。",
            "複製到剪貼簿失敗。");
        public string SummaryErrorDetailsEmptyNotice => T(
            "No exception details available.",
            "暂无可用的异常详细信息。",
            "暫無可用的異常詳細資訊。");

        // Delete confirmation bar
        public string SummaryBarConfirmDelete => T("Confirm Recycle", "确认移入回收站", "確認移至資源回收筒");
        public string SummaryBarCancelDelete => T("Cancel", "取消", "取消");

        // Redownload conflict confirmation bar
        public string SummaryBarRedownloadKeep => T("Keep Old (Rename)", "保留旧文件(重命名)", "保留舊檔案(重新命名)");
        public string SummaryBarRedownloadOverwrite => T("Overwrite (Recycle)", "覆盖旧文件(回收站)", "覆蓋舊檔案(資源回收筒)");
        public string SummaryBarCancelRedownload => T("Cancel", "取消", "取消");

        // Expected hash verification & clipboard paste-verify
        public string SummaryLabelExpectedHash => T("Hash Match", "预期哈希一致", "預期雜湊一致");
        public string SummaryLabelExpectedHashValue => T("Expected Hash", "预期哈希值", "預期雜湊值");
        public string SummaryLabelExpectedHashSource => T("Hash Source", "哈希来源", "雜湊來源");
        public string SummaryHashMatchYes => T("Yes", "是", "是");
        public string SummaryHashMatchNo => T("No", "否", "否");

        public string SummaryHashVerifyMatch(string algorithm, string source) => T(
            $"Yes ({algorithm}, source: {source})",
            $"是 ({algorithm}，来源: {source})",
            $"是 ({algorithm}，來源: {source})");

        public string SummaryHashVerifyMismatch(string algorithm, string expectedHex, string actualHex) => T(
            $"No ({algorithm}) Expected: {expectedHex} | Actual: {actualHex}",
            $"否 ({algorithm}) 预期: {expectedHex} | 实际: {actualHex}",
            $"否 ({algorithm}) 預期: {expectedHex} | 實際: {actualHex}");

        public string SummaryHashVerifyBannerMatch(string algorithm) => T(
            $"Integrity Verified: {algorithm} matches expected checksum!",
            $"完整性校验通过：{algorithm} 与预期哈希完全一致！",
            $"完整性校驗通過：{algorithm} 與預期雜湊完全一致！");

        public string SummaryHashVerifyBannerMismatch(string algorithm) => T(
            $"[!]: INTEGRITY MISMATCH: {algorithm} does NOT match expected checksum — file may be corrupted or tampered!",
            $"[!]: 严重警告：{algorithm} 与预期哈希不匹配，文件可能已损坏或被篡改！",
            $"[!]: 嚴重警告：{algorithm} 與預期雜湊不符，檔案可能已損毀或被竄改！");

        public string SummaryBarVerifyPaste => T("Verify Hash", "粘贴校验", "貼上校驗");

        public string SummaryVerifyPasteMatched(string algorithm) => T(
            $"Clipboard hash verified ({algorithm}: Yes)",
            $"剪贴板哈希校验通过 ({algorithm}: 是)",
            $"剪貼簿雜湊校驗通過 ({algorithm}: 是)");

        public string SummaryVerifyPasteMismatched(string algorithm) => T(
            $"[!]: Clipboard hash mismatch ({algorithm}: No)",
            $"[!]: 剪贴板哈希不匹配 ({algorithm}: 否)",
            $"[!]: 剪貼簿雜湊不符 ({algorithm}: 否)");

        public string SummaryVerifyPasteInvalid => T(
            "No valid hash detected in clipboard (supports MD5/SHA1/SHA256/SHA384/SHA512/CRC32)",
            "剪贴板中未检测到有效哈希值（支持 MD5/SHA1/SHA256/SHA384/SHA512/CRC32）",
            "剪貼簿中未偵測到有效雜湊值（支援 MD5/SHA1/SHA256/SHA384/SHA512/CRC32）");

        public string SummaryVerifyPasteNotComputed(string algorithm) => T(
            $"{algorithm} was not computed for this task",
            $"当前任务未计算 {algorithm} 哈希，无法直接比对",
            $"目前任務未計算 {algorithm} 雜湊，無法直接比對");
    }
}
