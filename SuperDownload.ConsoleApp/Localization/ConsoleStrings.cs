using System;
using System.Net;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Localization
{
    /// <summary>
    /// Provides localized strings for SuperDownload.ConsoleApp (supports zh-cn and en-us).
    /// 为 SuperDownload.ConsoleApp 提供本地化文本支持（支持 zh-cn 与 en-us）。
    /// </summary>
    public sealed partial class ConsoleStrings
    {
        public string LanguageCode { get; }
        public bool IsZhCn => string.Equals(LanguageCode, "zh-cn", StringComparison.OrdinalIgnoreCase);

        private ConsoleStrings(string languageCode)
        {
            LanguageCode = languageCode;
        }

        public static ConsoleStrings FromLanguage(string? language)
        {
            if (!string.IsNullOrWhiteSpace(language) &&
                language.Trim().Equals("zh-cn", StringComparison.OrdinalIgnoreCase))
            {
                return new ConsoleStrings("zh-cn");
            }

            return new ConsoleStrings("en-us");
        }

        public string Usage => IsZhCn
            ? "用法: SuperDownload.ConsoleApp <url>"
            : "Usage: SuperDownload.ConsoleApp <url>";

        public string DownloadCenterTitle => "SuperDownload.ConsoleApp";

        public string DownloadCenterSaveDirLabel => IsZhCn
            ? "保存目录"
            : "Save Directory";

        public string DownloadCenterIncompleteHeader => IsZhCn
            ? "未完成任务列表（断点续传）:"
            : "Incomplete Tasks (Resumable):";

        public string DownloadCenterNoIncompleteTasks => IsZhCn
            ? "当前下载目录没有未完成的任务。"
            : "No incomplete tasks found in the save directory.";

        public string DownloadCenterTamperedTag => IsZhCn
            ? "[校验失败/已篡改]"
            : "[TAMPERED/INVALID]";

        public string DownloadCenterPrompt => IsZhCn
            ? "请输入任务 (http/https 链接, exit 退出):"
            : "Enter task (http/https URL, exit to quit):";

        public string DownloadCenterPromptWithResumable => IsZhCn
            ? "请输入任务 (http/https 链接、编号如 1 或 1,2、all 全部续传、exit 退出):"
            : "Enter task (http/https URL, index e.g. 1 or 1,2, 'all' to resume all, 'exit' to quit):";

        public string TaskBarOpenSettingsLabel => IsZhCn
            ? "打开设置文件(.jsonc)"
            : "Settings(.jsonc)";

        public string TaskBarOpenSaveDirLabel => IsZhCn
            ? "打开保存目录"
            : "Open Save Dir";

        public string TaskBarHistoryLabel => IsZhCn
            ? "历史"
            : "History";

        public string TaskBarQuitLabel => IsZhCn
            ? "退出"
            : "Quit";

        public string SettingsFileOpenedNotice(string path) => IsZhCn
            ? $"[设置] 已打开配置文件: {path}"
            : $"[Settings] Opened configuration file: {path}";

        public string SettingsFileOpenFailedNotice(string path, string reason) => IsZhCn
            ? $"[设置] 无法打开配置文件 ({path}): {reason}"
            : $"[Settings] Failed to open configuration file ({path}): {reason}";

        public string SaveDirOpenedNotice(string path) => IsZhCn
            ? $"[目录] 已打开保存目录: {path}"
            : $"[Folder] Opened save directory: {path}";

        public string SaveDirOpenFailedNotice(string path, string reason) => IsZhCn
            ? $"[目录] 无法打开保存目录 ({path}): {reason}"
            : $"[Folder] Failed to open save directory ({path}): {reason}";

        public string EmptyTaskNotice => IsZhCn
            ? "提示: 输入的任务不能为空！"
            : "Notice: Task input cannot be empty!";

        public string InvalidTaskInputNotice => IsZhCn
            ? "提示: 无法识别的输入。请输入有效 HTTP/HTTPS 链接、未完成任务编号（如 1 或 1,2）、all 或 exit。"
            : "Notice: Unrecognized input. Enter a valid HTTP/HTTPS URL, task index (e.g. 1 or 1,2), 'all', or 'exit'.";

        public string InvalidTaskIndexNotice(int index) => IsZhCn
            ? $"提示: 编号 {index} 超出范围，已跳过。"
            : $"Notice: Task index {index} is out of range and was skipped.";

        public string TamperedTaskSkippedNotice(string fileName, string reason) => IsZhCn
            ? $"[安全拦截] 无法续传 \"{fileName}\"：断点校验文件已被篡改或损坏 ({reason})。"
            : $"[Integrity Block] Cannot resume \"{fileName}\": checkpoint file was tampered with or corrupted ({reason}).";

        public string NoValidResumableTasksNotice => IsZhCn
            ? "提示: 没有可恢复的有效未完成任务。"
            : "Notice: No valid resumable tasks available.";

        public string PressAnyKeyToContinue => IsZhCn
            ? "按任意键继续..."
            : "Press any key to continue...";

        public string PressEnterToContinue => PressAnyKeyToContinue;

        public string PromptShowWorkerSummary => IsZhCn
            ? "是否显示工人工作总结？(Y/N)"
            : "Show Worker Summary? (Y/N)";

        public string ConfigCreated(string path) => IsZhCn
            ? $"[配置] 已生成默认配置文件: {path}"
            : $"[Config] Generated default configuration file: {path}";

        public string ConfigLoadWarning(string path, string reason) => IsZhCn
            ? $"[配置] 读取配置文件失败 ({path}): {reason}，已回退至默认设置。"
            : $"[Config] Failed to load configuration ({path}): {reason}. Falling back to defaults.";

        public string DuplicateFileRenamed(string originalName, string newName) => IsZhCn
            ? $"检测到同名文件 \"{originalName}\"，已自动重命名为 \"{newName}\"。"
            : $"Duplicate file \"{originalName}\" detected; automatically renamed to \"{newName}\".";

        public string ResumingTaskNotice(string fileName, string downloaded, string total, double progress) => IsZhCn
            ? $"断点校验通过，正在续传 \"{fileName}\"（已完成 {downloaded} / {total}, {progress:F2}%）。"
            : $"Checkpoint verified; resuming \"{fileName}\" ({downloaded} / {total}, {progress:F2}%).";

        public string PausedKeptNotice(string checkpointPath) => IsZhCn
            ? $"任务已暂停，断点已保存至: {checkpointPath}"
            : $"Task paused; checkpoint saved to: {checkpointPath}";

        public string DownloadCancelledNotice => IsZhCn
            ? "下载任务已取消，临时文件已清理。"
            : "Download task cancelled and temporary files cleaned up.";

        public string LogSavedNotice(string logFilePath) => IsZhCn
            ? $"下载日志已保存: {logFilePath}"
            : $"Download log saved: {logFilePath}";

        public string FormatDetailedError(Exception ex)
        {
            if (ex is DownloadException dex)
            {
                string httpPart = dex.StatusCode.HasValue
                    ? $"HTTP {(int)dex.StatusCode.Value} ({dex.StatusCode.Value}) | "
                    : string.Empty;
                return IsZhCn
                    ? $"下载失败 [{dex.Category}] {httpPart}{dex.Message}"
                    : $"Download failed [{dex.Category}] {httpPart}{dex.Message}";
            }

            if (ex is System.Net.Http.HttpRequestException hre)
            {
                string httpPart = hre.StatusCode.HasValue
                    ? $"HTTP {(int)hre.StatusCode.Value} ({hre.StatusCode.Value}) | "
                    : string.Empty;
                return IsZhCn
                    ? $"网络请求失败 {httpPart}{hre.Message}"
                    : $"HTTP request failed {httpPart}{hre.Message}";
            }

            return IsZhCn
                ? $"下载失败 [{ex.GetType().Name}] {ex.Message}"
                : $"Download failed [{ex.GetType().Name}] {ex.Message}";
        }

        public string LabelUrl => IsZhCn ? "下载地址" : "Url";
        public string LabelFileName => IsZhCn ? "文件名" : "FileName";
        public string LabelInitialChunkCount => IsZhCn ? "初始分块数量" : "Initial Chunk Count";
        public string LabelFileSize => IsZhCn ? "文件大小" : "FileSize";
        public string LabelDestinationPath => IsZhCn ? "保存路径" : "Destination Path";
        public string LabelProxyMode => IsZhCn ? "代理模式" : "Proxy Mode";

        public string StatusBarFallbackTitle => IsZhCn ? " SuperDownload 状态栏" : " SuperDownload Status Bar";
        public string StatusState => IsZhCn ? "状态" : "State";
        public string StatusWorkers => IsZhCn ? "工作线程" : "Workers";
        public string StatusActiveWorkers => IsZhCn ? "活跃线程" : "Active Workers";
        public string StatusIdleWorkers => IsZhCn ? "空闲线程" : "Idle Workers";
        public string StatusWorkSteals => IsZhCn ? "工作窃取" : "Work Steals";

        public string ActionPauseButton => IsZhCn ? " [P] 暂停 " : " [P] Pause ";
        public string ActionResumeButton => IsZhCn ? " [P] 继续 " : " [P] Resume ";
        public string ActionBackKeepButton => IsZhCn ? " [B] 挂起返回 " : " [B] Back (Keep) ";
        public string ActionCancelButton => IsZhCn ? " [C] 取消 " : " [C] Cancel ";
        public string ActionBarHintDownloading => IsZhCn
            ? " 点击按钮或按 P(暂停) / C(取消) "
            : " Click buttons or press P(Pause) / C(Cancel) ";
        public string ActionBarHintPaused => IsZhCn
            ? " 已暂停: 点击或按 P(继续) / B(保留断点返回) / C(取消) "
            : " Paused: Click or press P(Resume) / B(Keep & Back) / C(Cancel) ";

        public string FormatDownloadState(DownloadState state)
        {
            if (!IsZhCn)
            {
                return state.ToString();
            }

            return state switch
            {
                DownloadState.Idle => "空闲",
                DownloadState.Preparing => "准备中",
                DownloadState.Downloading => "下载中",
                DownloadState.Pausing => "暂停中",
                DownloadState.Paused => "已暂停",
                DownloadState.Completed => "已完成",
                DownloadState.Failed => "已失败",
                DownloadState.Cancelled => "已取消",
                _ => state.ToString()
            };
        }

        public string FormatStateChangedBody(DownloadState previousState, DownloadState newState, string? errorMessage)
        {
            string suffix = string.IsNullOrWhiteSpace(errorMessage) ? string.Empty : $" ({errorMessage})";
            string prevText = FormatDownloadState(previousState);
            string nextText = FormatDownloadState(newState);

            return $"{prevText} -> {nextText}{suffix}";
        }

        public string FormatWorkStolenBody(
            int thiefWorkerId,
            int victimWorkerId,
            string stolenSize,
            long stolenBytes,
            int victimChunkIndex,
            int stolenChunkIndex)
        {
            return IsZhCn
                ? $"线程 #{thiefWorkerId} 从线程 #{victimWorkerId} 窃取了 {stolenSize} ({stolenBytes:N0} B)（分块 #{victimChunkIndex} -> 分块 #{stolenChunkIndex}）"
                : $"Worker #{thiefWorkerId} stole {stolenSize} ({stolenBytes:N0} B) from Worker #{victimWorkerId} (Chunk #{victimChunkIndex} -> Chunk #{stolenChunkIndex})";
        }

        public string UnknownSize => IsZhCn ? "未知" : "Unknown";
        public string ProgressSpeedLabel => IsZhCn ? "速度" : "Speed";
        public string ProgressElapsedLabel => IsZhCn ? "已用" : "Elapsed";
        public string ProgressEtaLabel => IsZhCn ? "剩余" : "ETA";

        public string HashingNotice => IsZhCn
            ? "\n[校验] 正在计算 SHA-256 校验和..."
            : "\n[Hashing] Computing SHA-256 checksum...";

        public string ReportHeader => IsZhCn
            ? "\n======================= SuperDownload 下载报告 ======================="
            : "\n======================= SuperDownload Report =======================";

        public string ReportFooter =>
            "====================================================================";

        public string ReportFileName(string fileName) => IsZhCn
            ? $"文件名: {fileName}"
            : $"FileName: {fileName}";

        public string ReportFileSize(string readableSize, long? bytes) => IsZhCn
            ? $"文件大小: {readableSize} ({bytes:N0} 字节)"
            : $"FileSize: {readableSize} ({bytes:N0} bytes)";

        public string ReportMultiThread(bool usedMultiThread) => IsZhCn
            ? $"多线程下载: {(usedMultiThread ? "是" : "否（已回退单线程下载）")}"
            : $"Multi-threaded Download: {(usedMultiThread ? "Yes" : "No (Single-stream fallback)")}";

        public string ReportChunkCount(int count, string initialChunkSize, string lastChunkSize, int stealCount) => IsZhCn
            ? $"分块数量: {count}（初始分块: {initialChunkSize}，尾块: {lastChunkSize}，工作窃取: {stealCount}）"
            : $"ChunkCount: {count} (ChunkSize: {initialChunkSize}, LastChunkSize: {lastChunkSize}, Stolen: {stealCount})";

        public string ReportTransferDuration(TimeSpan elapsed) => IsZhCn
            ? $"实际下载耗时: {elapsed:hh\\:mm\\:ss\\.fff}"
            : $"TransferDuration: {elapsed:hh\\:mm\\:ss\\.fff}";

        public string ReportAverageSpeed(string avgSpeed) => IsZhCn
            ? $"平均传输速度: {avgSpeed}"
            : $"AverageSpeed: {avgSpeed}";

        public string ReportPeakSpeed(string peakSpeed) => IsZhCn
            ? $"最大下载速度: {peakSpeed}"
            : $"PeakSpeed: {peakSpeed}";

        public string ReportHashDuration(TimeSpan elapsed) => IsZhCn
            ? $"哈希计算耗时: {elapsed:hh\\:mm\\:ss\\.fff}"
            : $"HashDuration: {elapsed:hh\\:mm\\:ss\\.fff}";

        public string ReportEndToEndTotal(TimeSpan elapsed) => IsZhCn
            ? $"端到端总耗时: {elapsed:hh\\:mm\\:ss\\.fff}"
            : $"End-to-End Total: {elapsed:hh\\:mm\\:ss\\.fff}";

        public string ReportSha256(string sha256) => IsZhCn
            ? $"SHA-256 校验和: {sha256}"
            : $"SHA-256 Checksum: {sha256}";

        public string ReportAbsoluteFilePath(string fullFilePath) => IsZhCn
            ? $"文件绝对路径: {fullFilePath}"
            : $"File Path: {fullFilePath}";

        public string ReportAbsoluteFolderPath(string fullFolderPath) => IsZhCn
            ? $"目录绝对路径: {fullFolderPath}"
            : $"Folder Path: {fullFolderPath}";

        public string WorkerSummaryTitle => IsZhCn
            ? "#工人工作总结"
            : "#Worker Summary";

        public string WorkerSummaryFileLine(string fileName, string readableSize) => IsZhCn
            ? $"文件: {fileName} | 大小: {readableSize}"
            : $"File: {fileName} | Size: {readableSize}";

        public string WorkerLabel(int workerId) => IsZhCn
            ? $"工人 #{workerId:00}"
            : $"Worker #{workerId:00}";

        public string WorkerIdleText => IsZhCn
            ? "未参与工作"
            : "Idle (no work performed)";

        public string WorkerChunksLabel => IsZhCn ? "分块" : "Chunks";
        public string WorkerStealsLabel => IsZhCn ? "窃取" : "Steals";
        public string WorkerDurationLabel => IsZhCn ? "耗时" : "Duration";

        public string FormatWorkerStealsValue(int stealCount, string stolenSize) => IsZhCn
            ? $"{stealCount,2} 次 ({stolenSize,10})"
            : $"{stealCount,2} ({stolenSize,10})";
    }
}
