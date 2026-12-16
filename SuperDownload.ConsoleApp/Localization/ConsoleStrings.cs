using System;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Localization
{
    /// <summary>
    /// Provides localized strings for SuperDownload.ConsoleApp (supports zh-cn and en-us).
    /// 为 SuperDownload.ConsoleApp 提供本地化文本支持（支持 zh-cn 与 en-us）。
    /// </summary>
    public sealed class ConsoleStrings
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

        public string PromptEnterUrl => IsZhCn
            ? "请输入下载文件的 URL:"
            : "Please enter the download URL:";

        public string EmptyUrlNotice => IsZhCn
            ? "提示: 输入的 URL 不能为空！"
            : "Notice: URL cannot be empty!";

        public string InvalidUrlNotice => IsZhCn
            ? "提示: 请输入有效的 HTTP/HTTPS URL！"
            : "Notice: Please enter a valid HTTP/HTTPS URL!";

        public string PromptContinueDownload => IsZhCn
            ? "是否继续下载？(Y/N)"
            : "Continue downloading? (Y/N)";

        public string DuplicateFileRenamed(string originalName, string newName) => IsZhCn
            ? $"[提示] 检测到同名文件 \"{originalName}\"，已自动重命名为 \"{newName}\"。"
            : $"[Notice] Duplicate file \"{originalName}\" detected; automatically renamed to \"{newName}\".";

        public string DownloadFailedNotice(string errorMessage) => IsZhCn
            ? $"[错误] 下载失败: {errorMessage}"
            : $"[Error] Download failed: {errorMessage}";

        public string ConfigCreated(string path) => IsZhCn
            ? $"[配置] 已生成默认配置文件: {path}"
            : $"[Config] Generated default configuration file: {path}";

        public string ConfigLoadWarning(string path, string reason) => IsZhCn
            ? $"[配置] 读取配置文件失败 ({path}): {reason}，已回退至默认设置。"
            : $"[Config] Failed to load configuration ({path}): {reason}. Falling back to defaults.";

        public string LabelUrl => IsZhCn ? "下载地址" : "Url";
        public string LabelFileName => IsZhCn ? "文件名" : "FileName";
        public string LabelInitialChunkCount => IsZhCn ? "初始分块数量" : "Initial Chunk Count";
        public string LabelFileSize => IsZhCn ? "文件大小" : "FileSize";
        public string LabelDestinationPath => IsZhCn ? "保存路径" : "Destination Path";

        public string StatusBarFallbackTitle => IsZhCn ? " SuperDownload 状态栏" : " SuperDownload Status Bar";
        public string StatusState => IsZhCn ? "状态" : "State";
        public string StatusWorkers => IsZhCn ? "工作线程" : "Workers";
        public string StatusActiveWorkers => IsZhCn ? "活跃线程" : "Active Workers";
        public string StatusIdleWorkers => IsZhCn ? "空闲线程" : "Idle Workers";
        public string StatusWorkSteals => IsZhCn ? "工作窃取" : "Work Steals";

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

        public string DownloadCancelledNotice => IsZhCn
            ? "下载操作已取消。"
            : "Download operation was cancelled.";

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
            ? "工人工作总结"
            : "Worker Summary";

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
