using System;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Localization
{
    /// <summary>
    /// Provides localized strings for SuperDownload.ConsoleApp (supports system auto-detect, en-us, zh-cn, and zh-tw).
    /// 为 SuperDownload.ConsoleApp 提供本地化文本支持（支持 system 自动探测、en-us、zh-cn 与 zh-tw）。
    /// </summary>
    public sealed partial class ConsoleStrings
    {
        public string LanguageCode { get; }
        public bool IsZhCn => string.Equals(LanguageCode, "zh-cn", StringComparison.OrdinalIgnoreCase);
        public bool IsZhTw => string.Equals(LanguageCode, "zh-tw", StringComparison.OrdinalIgnoreCase);
        public bool IsZh => IsZhCn || IsZhTw;

        private ConsoleStrings(string languageCode)
        {
            LanguageCode = languageCode;
        }

        public string T(string enUs, string zhCn, string zhTw) =>
            IsZhTw ? zhTw : (IsZhCn ? zhCn : enUs);

        public static ConsoleStrings FromLanguage(string? language)
        {
            return new ConsoleStrings(ResolveLanguageCode(language));
        }

        /// <summary>
        /// Resolves a configured language string ("system", "en-us", "zh-cn", "zh-tw") to a canonical code.
        /// 将配置的语言标识（"system"、"en-us"、"zh-cn"、"zh-tw"）解析为规范语言代码。
        /// </summary>
        public static string ResolveLanguageCode(string? language)
        {
            if (string.IsNullOrWhiteSpace(language) ||
                language.Trim().Equals("system", StringComparison.OrdinalIgnoreCase))
            {
                return DetectSystemLanguageCode();
            }

            return NormalizeLanguageTag(language.Trim());
        }

        /// <summary>
        /// Detects the operating system UI language (Windows API on Windows, CultureInfo / POSIX env vars elsewhere).
        /// 探测操作系统界面语言（Windows 使用原生 API，其他平台使用 CultureInfo 与 POSIX 环境变量）。
        /// </summary>
        public static string DetectSystemLanguageCode()
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    ushort langId = GetUserDefaultUILanguage();
                    if (langId != 0)
                    {
                        var uiCulture = CultureInfo.GetCultureInfo(langId);
                        return NormalizeLanguageTag(uiCulture.Name);
                    }
                }
                catch
                {
                    // Fall back to CultureInfo.CurrentUICulture below.
                }
            }

            string? cultureName = CultureInfo.CurrentUICulture.Name;
            if (!string.IsNullOrWhiteSpace(cultureName))
            {
                return NormalizeLanguageTag(cultureName);
            }

            string? envLang = Environment.GetEnvironmentVariable("LC_ALL")
                ?? Environment.GetEnvironmentVariable("LC_MESSAGES")
                ?? Environment.GetEnvironmentVariable("LANG");
            if (!string.IsNullOrWhiteSpace(envLang))
            {
                return NormalizeLanguageTag(envLang);
            }

            return "en-us";
        }

        private static string NormalizeLanguageTag(string raw)
        {
            string normalized = raw.Replace('_', '-').Split('.')[0].Split('@')[0].Trim().ToLowerInvariant();
            if (normalized is "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" ||
                normalized.StartsWith("zh-hant-", StringComparison.Ordinal) ||
                normalized.StartsWith("zh-tw-", StringComparison.Ordinal) ||
                normalized.StartsWith("zh-hk-", StringComparison.Ordinal) ||
                normalized.StartsWith("zh-mo-", StringComparison.Ordinal))
            {
                return "zh-tw";
            }

            if (normalized is "zh" or "zh-cn" or "zh-sg" or "zh-hans" ||
                normalized.StartsWith("zh-", StringComparison.Ordinal))
            {
                return "zh-cn";
            }

            return "en-us";
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll")]
        private static partial ushort GetUserDefaultUILanguage();

        public string Usage => T(
            "Usage: SuperDownload.ConsoleApp <url>",
            "用法: SuperDownload.ConsoleApp <url>",
            "用法: SuperDownload.ConsoleApp <url>");

        public string DownloadCenterTitle => "SuperDownload.ConsoleApp";

        public string DownloadCenterSaveDirLabel => T(
            "Save Directory",
            "保存目录",
            "儲存目錄");

        public string DownloadCenterIncompleteHeader => T(
            "Incomplete Tasks (Resumable):",
            "未完成任务列表（断点续传）:",
            "未完成任務清單（斷點續傳）:");

        public string DownloadCenterNoIncompleteTasks => T(
            "No incomplete tasks found in the save directory.",
            "当前下载目录没有未完成的任务。",
            "目前下載目錄沒有未完成的任務。");

        public string DownloadCenterTamperedTag => T(
            "[TAMPERED/INVALID]",
            "[校验失败/已篡改]",
            "[校驗失敗/已竄改]");

        public string DownloadCenterPromptPrefix => T(
            "Type, paste, or ",
            "请键入、粘贴，或",
            "請鍵入、貼上，或");

        public string DownloadCenterPromptRightClickHighlight => T(
            "right-click to paste",
            "使用右键粘贴",
            "使用右鍵貼上");

        public string DownloadCenterPromptSuffix => T(
            " a downloadable URL (http/https URL, exit to quit):",
            "可下载的URL (http/https 链接, exit 退出):",
            "可下載的URL (http/https 連結, exit 離開):");

        public string DownloadCenterPromptSuffixWithResumable => T(
            " a downloadable URL (index e.g. 1 or 1,2, 'all' to resume all, 'exit' to quit):",
            "可下载的URL (编号如 1 或 1,2、all 全部续传、exit 退出):",
            "可下載的URL (編號如 1 或 1,2、all 全部續傳、exit 離開):");

        public string DownloadCenterPrompt =>
            $"{DownloadCenterPromptPrefix}{DownloadCenterPromptRightClickHighlight}{DownloadCenterPromptSuffix}";

        public string DownloadCenterPromptWithResumable =>
            $"{DownloadCenterPromptPrefix}{DownloadCenterPromptRightClickHighlight}{DownloadCenterPromptSuffixWithResumable}";

        public string StartupClipboardProbingPrompt => T(
            "Probing this URL...",
            "正在探测此URL...",
            "正在探測此URL...");

        public string TaskBarOpenSettingsLabel => T(
            "Settings(.jsonc)",
            "打开设置文件(.jsonc)",
            "開啟設定檔(.jsonc)");

        public string TaskBarOpenSaveDirLabel => T(
            "Open Save Dir",
            "打开保存目录",
            "開啟儲存目錄");

        public string TaskBarHistoryLabel => T(
            "History",
            "历史",
            "歷史紀錄");

        public string TaskBarQuitLabel => T(
            "Quit",
            "退出",
            "離開");

        public string TaskBarClearLabel => T(
            "Clear",
            "清空",
            "清空");

        public string TaskBarMaskDataLabel => T(
            "Mask Data: ",
            "脱敏数据: ",
            "脫敏資料: ");

        public string TaskBarYes => T("Yes", "是", "是");
        public string TaskBarNo => T("No", "否", "否");

        public string StartupClipboardPrivacyNotice => T(
            "Privacy & Security: We just read your clipboard once to detect whether the copied content is a target download URL.",
            "隐私与安全性: 我们刚才读取了一次剪切板，以用于探测复制的内容是否为目标下载任务的 URL。",
            "隱私與安全性: 我們剛才讀取了一次剪貼簿，以用於探測複製的內容是否為目標下載任務的 URL。");

        public string MouseInteractionHint => T(
            "Tip: Bottom buttons, top tabs, and [↗] links all support direct mouse clicks (or their keyboard shortcuts).",
            "提示: 底部按钮、顶部页签与 [↗] 链接均支持鼠标直接点击，或按对应快捷键操作。",
            "提示: 底部按鈕、頂部頁籤與 [↗] 連結均支援滑鼠直接點擊，或按對應快捷鍵操作。");

        public string SettingsFileOpenedNotice(string path) => T(
            $"[Settings] Opened configuration file: {path}",
            $"[设置] 已打开配置文件: {path}",
            $"[設定] 已開啟設定檔: {path}");

        public string SettingsFileOpenFailedNotice(string path, string reason) => T(
            $"[Settings] Failed to open configuration file ({path}): {reason}",
            $"[设置] 无法打开配置文件 ({path}): {reason}",
            $"[設定] 無法開啟設定檔 ({path}): {reason}");

        public string SaveDirOpenedNotice(string path) => T(
            $"[Folder] Opened save directory: {path}",
            $"[目录] 已打开保存目录: {path}",
            $"[目錄] 已開啟儲存目錄: {path}");

        public string SaveDirOpenFailedNotice(string path, string reason) => T(
            $"[Folder] Failed to open save directory ({path}): {reason}",
            $"[目录] 无法打开保存目录 ({path}): {reason}",
            $"[目錄] 無法開啟儲存目錄 ({path}): {reason}");

        public string EmptyTaskNotice => T(
            "Notice: Task input cannot be empty!",
            "提示: 输入的任务不能为空！",
            "提示: 輸入的任務不能為空！");

        public string InvalidTaskInputNotice => T(
            "Notice: Unrecognized input. Enter a valid HTTP/HTTPS URL, task index (e.g. 1 or 1,2), 'all', or 'exit'.",
            "提示: 无法识别的输入。请输入有效 HTTP/HTTPS 链接、未完成任务编号（如 1 或 1,2）、all 或 exit。",
            "提示: 無法識別的輸入。請輸入有效 HTTP/HTTPS 連結、未完成任務編號（如 1 或 1,2）、all 或 exit。");

        public string InvalidTaskIndexNotice(int index) => T(
            $"Notice: Task index {index} is out of range and was skipped.",
            $"提示: 编号 {index} 超出范围，已跳过。",
            $"提示: 編號 {index} 超出範圍，已略過。");

        public string TamperedTaskSkippedNotice(string fileName, string reason) => T(
            $"[Integrity Block] Cannot resume \"{fileName}\": checkpoint file was tampered with or corrupted ({reason}).",
            $"[安全拦截] 无法续传 \"{fileName}\"：断点校验文件已被篡改或损坏 ({reason})。",
            $"[安全攔截] 無法續傳 \"{fileName}\"：斷點校驗檔已被竄改或損毀 ({reason})。");

        public string NoValidResumableTasksNotice => T(
            "Notice: No valid resumable tasks available.",
            "提示: 没有可恢复的有效未完成任务。",
            "提示: 沒有可恢復的有效未完成任務。");

        public string PressAnyKeyToContinue => T(
            "Press any key to continue...",
            "按任意键继续...",
            "按任意鍵繼續...");

        public string PressEnterToContinue => PressAnyKeyToContinue;

        public string PromptShowWorkerSummary => T(
            "Show Worker Summary? (Y/N)",
            "是否显示工人工作总结？(Y/N)",
            "是否顯示工人工作總結？(Y/N)");

        public string ConfigCreated(string path) => T(
            $"[Config] Generated default configuration file: {path}",
            $"[配置] 已生成默认配置文件: {path}",
            $"[設定] 已產生預設設定檔: {path}");

        public string ConfigLoadWarning(string path, string reason) => T(
            $"[Config] Failed to load configuration ({path}): {reason}. Falling back to defaults.",
            $"[配置] 读取配置文件失败 ({path}): {reason}，已回退至默认设置。",
            $"[設定] 讀取設定檔失敗 ({path}): {reason}，已回退至預設設定。");

        public string DuplicateFileRenamed(string originalName, string newName) => T(
            $"Duplicate file \"{originalName}\" detected; automatically renamed to \"{newName}\".",
            $"检测到同名文件 \"{originalName}\"，已自动重命名为 \"{newName}\"。",
            $"偵測到同名檔案 \"{originalName}\"，已自動重新命名為 \"{newName}\"。");

        public string ResumingTaskNotice(string fileName, string downloaded, string total, double progress) => T(
            $"Checkpoint verified; resuming \"{fileName}\" ({downloaded} / {total}, {progress:F2}%).",
            $"断点校验通过，正在续传 \"{fileName}\"（已完成 {downloaded} / {total}, {progress:F2}%）。",
            $"斷點校驗通過，正在續傳 \"{fileName}\"（已完成 {downloaded} / {total}, {progress:F2}%）。");

        public string PausedKeptNotice(string checkpointPath) => T(
            $"Task paused; checkpoint saved to: {checkpointPath}",
            $"任务已暂停，断点已保存至: {checkpointPath}",
            $"任務已暫停，斷點已儲存至: {checkpointPath}");

        public string DownloadCancelledNotice => T(
            "Download task canceled and temporary files cleaned up.",
            "下载任务已取消，临时文件已清理。",
            "下載任務已取消，暫存檔已清理。");

        public string LogSavedNotice(string logFilePath) => T(
            $"Download log saved: {logFilePath}",
            $"下载日志已保存: {logFilePath}",
            $"下載日誌已儲存: {logFilePath}");

        public string FormatDetailedError(Exception ex)
        {
            if (ex is DownloadException dex)
            {
                string httpPart = dex.StatusCode.HasValue
                    ? $"HTTP {(int)dex.StatusCode.Value} ({dex.StatusCode.Value}) | "
                    : string.Empty;
                return T(
                    $"Download failed [{dex.Category}] {httpPart}{FormatExceptionMessage(dex)}",
                    $"下载失败 [{dex.Category}] {httpPart}{FormatExceptionMessage(dex)}",
                    $"下載失敗 [{dex.Category}] {httpPart}{FormatExceptionMessage(dex)}");
            }

            if (ex is System.Net.Http.HttpRequestException hre)
            {
                string httpPart = hre.StatusCode.HasValue
                    ? $"HTTP {(int)hre.StatusCode.Value} ({hre.StatusCode.Value}) | "
                    : string.Empty;
                return T(
                    $"HTTP request failed {httpPart}{FormatExceptionMessage(hre)}",
                    $"网络请求失败 {httpPart}{FormatExceptionMessage(hre)}",
                    $"網路請求失敗 {httpPart}{FormatExceptionMessage(hre)}");
            }

            return T(
                $"Download failed [{ex.GetType().Name}] {FormatExceptionMessage(ex)}",
                $"下载失败 [{ex.GetType().Name}] {FormatExceptionMessage(ex)}",
                $"下載失敗 [{ex.GetType().Name}] {FormatExceptionMessage(ex)}");
        }

        public string LabelUrl => T("Url", "下载地址", "下載網址");
        public string LabelFileName => T("FileName", "文件名", "檔案名稱");
        public string LabelInitialChunkCount => T("Initial Chunk Count", "初始分块数量", "初始分塊數量");
        public string LabelFileSize => T("FileSize", "文件大小", "檔案大小");
        public string LabelDestinationPath => T("Destination Path", "保存路径", "儲存路徑");
        public string LabelProxyMode => T("Proxy Mode", "代理模式", "代理模式");

        public string StatusBarFallbackTitle => T(" SuperDownload Status Bar", " SuperDownload 状态栏", " SuperDownload 狀態列");
        public string StatusState => T("State", "状态", "狀態");
        public string StatusWorkers => T("Workers", "工作线程", "工作執行緒");
        public string StatusActiveWorkers => T("Active Workers", "活跃线程", "活躍執行緒");
        public string StatusIdleWorkers => T("Idle Workers", "空闲线程", "閒置執行緒");
        public string StatusWorkSteals => T("Work Steals", "工作窃取", "工作竊取");

        public string ActionPauseButton => T(" [P] Pause ", " [P] 暂停 ", " [P] 暫停 ");
        public string ActionResumeButton => T(" [P] Resume ", " [P] 继续 ", " [P] 繼續 ");
        public string ActionBackKeepButton => T(" [B] Back (Keep) ", " [B] 挂起返回 ", " [B] 掛起返回 ");
        public string ActionCancelButton => T(" [C] Cancel ", " [C] 取消 ", " [C] 取消 ");
        public string ActionBarHintDownloading => T(
            " Click buttons or press P(Pause) / C(Cancel) ",
            " 点击按钮或按 P(暂停) / C(取消) ",
            " 點擊按鈕或按 P(暫停) / C(取消) ");
        public string ActionBarHintPaused => T(
            " Paused: Click or press P(Resume) / B(Keep & Back) / C(Cancel) ",
            " 已暂停: 点击或按 P(继续) / B(保留断点返回) / C(取消) ",
            " 已暫停: 點擊或按 P(繼續) / B(保留斷點返回) / C(取消) ");

        public string FormatDownloadState(DownloadState state)
        {
            if (!IsZh)
            {
                return state.ToString();
            }

            return state switch
            {
                DownloadState.Idle => IsZhTw ? "閒置" : "空闲",
                DownloadState.Preparing => IsZhTw ? "準備中" : "准备中",
                DownloadState.Downloading => IsZhTw ? "下載中" : "下载中",
                DownloadState.Pausing => IsZhTw ? "暫停中" : "暂停中",
                DownloadState.Paused => IsZhTw ? "已暫停" : "已暂停",
                DownloadState.Completed => "已完成",
                DownloadState.Failed => IsZhTw ? "已失敗" : "已失败",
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
            return T(
                $"Worker #{thiefWorkerId} stole {stolenSize} ({stolenBytes:N0} B) from Worker #{victimWorkerId} (Chunk #{victimChunkIndex} -> Chunk #{stolenChunkIndex})",
                $"线程 #{thiefWorkerId} 从线程 #{victimWorkerId} 窃取了 {stolenSize} ({stolenBytes:N0} B)（分块 #{victimChunkIndex} -> 分块 #{stolenChunkIndex}）",
                $"執行緒 #{thiefWorkerId} 從執行緒 #{victimWorkerId} 竊取了 {stolenSize} ({stolenBytes:N0} B)（分塊 #{victimChunkIndex} -> 分塊 #{stolenChunkIndex}）");
        }

        public string UnknownSize => T("Unknown", "未知", "未知");
        public string ProgressSpeedLabel => T("Speed", "速度", "速度");
        public string ProgressElapsedLabel => T("Elapsed", "已用", "已用");
        public string ProgressEtaLabel => T("ETA", "剩余", "剩餘");

        public string HashingNotice => T(
            "\n[Hashing] Computing SHA-256 checksum...",
            "\n[校验] 正在计算 SHA-256 校验和...",
            "\n[校驗] 正在計算 SHA-256 校驗碼...");

        public string ReportHeader => T(
            "\n======================= SuperDownload Report =======================",
            "\n======================= SuperDownload 下载报告 =======================",
            "\n======================= SuperDownload 下載報告 =======================");

        public string ReportFooter =>
            "====================================================================";

        public string ReportFileName(string fileName) => T(
            $"FileName: {fileName}",
            $"文件名: {fileName}",
            $"檔案名稱: {fileName}");

        public string ReportFileSize(string readableSize, long? bytes) => T(
            $"FileSize: {readableSize} ({bytes:N0} bytes)",
            $"文件大小: {readableSize} ({bytes:N0} 字节)",
            $"檔案大小: {readableSize} ({bytes:N0} 位元組)");

        public string ReportMultiThread(bool usedMultiThread) => T(
            $"Multi-threaded Download: {(usedMultiThread ? "Yes" : "No (Single-stream fallback)")}",
            $"多线程下载: {(usedMultiThread ? "是" : "否（已回退单线程下载）")}",
            $"多執行緒下載: {(usedMultiThread ? "是" : "否（已回退單執行緒下載）")}");

        public string ReportChunkCount(int count, string initialChunkSize, string lastChunkSize, int stealCount) => T(
            $"ChunkCount: {count} (ChunkSize: {initialChunkSize}, LastChunkSize: {lastChunkSize}, Stolen: {stealCount})",
            $"分块数量: {count}（初始分块: {initialChunkSize}，尾块: {lastChunkSize}，工作窃取: {stealCount}）",
            $"分塊數量: {count}（初始分塊: {initialChunkSize}，尾塊: {lastChunkSize}，工作竊取: {stealCount}）");

        public string ReportTransferDuration(TimeSpan elapsed) => T(
            $"TransferDuration: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"实际下载耗时: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"實際下載耗時: {elapsed:hh\\:mm\\:ss\\.fff}");

        public string ReportAverageSpeed(string avgSpeed) => T(
            $"AverageSpeed: {avgSpeed}",
            $"平均传输速度: {avgSpeed}",
            $"平均傳輸速度: {avgSpeed}");

        public string ReportPeakSpeed(string peakSpeed) => T(
            $"PeakSpeed: {peakSpeed}",
            $"最大下载速度: {peakSpeed}",
            $"最大下載速度: {peakSpeed}");

        public string ReportHashDuration(TimeSpan elapsed) => T(
            $"HashDuration: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"哈希计算耗时: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"雜湊計算耗時: {elapsed:hh\\:mm\\:ss\\.fff}");

        public string ReportEndToEndTotal(TimeSpan elapsed) => T(
            $"End-to-End Total: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"端到端总耗时: {elapsed:hh\\:mm\\:ss\\.fff}",
            $"端對端總耗時: {elapsed:hh\\:mm\\:ss\\.fff}");

        public string ReportSha256(string sha256) => T(
            $"SHA-256 Checksum: {sha256}",
            $"SHA-256 校验和: {sha256}",
            $"SHA-256 校驗碼: {sha256}");

        public string ReportAbsoluteFilePath(string fullFilePath) => T(
            $"File Path: {fullFilePath}",
            $"文件绝对路径: {fullFilePath}",
            $"檔案絕對路徑: {fullFilePath}");

        public string ReportAbsoluteFolderPath(string fullFolderPath) => T(
            $"Folder Path: {fullFolderPath}",
            $"目录绝对路径: {fullFolderPath}",
            $"目錄絕對路徑: {fullFolderPath}");

        public string WorkerSummaryTitle => T(
            "#Worker Summary",
            "#工人工作总结",
            "#工人工作總結");

        public string WorkerSummaryFileLine(string fileName, string readableSize) => T(
            $"File: {fileName} | Size: {readableSize}",
            $"文件: {fileName} | 大小: {readableSize}",
            $"檔案: {fileName} | 大小: {readableSize}");

        public string WorkerLabel(int workerId) => T(
            $"Worker #{workerId:00}",
            $"工人 #{workerId:00}",
            $"工人 #{workerId:00}");

        public string WorkerIdleText => T(
            "Idle (no work performed)",
            "未参与工作",
            "未參與工作");

        public string WorkerChunksLabel => T("Chunks", "分块", "分塊");
        public string WorkerStealsLabel => T("Steals", "窃取", "竊取");
        public string WorkerDurationLabel => T("Duration", "耗时", "耗時");

        public string FormatWorkerStealsValue(int stealCount, string stolenSize) => T(
            $"{stealCount,2} ({stolenSize,10})",
            $"{stealCount,2} 次 ({stolenSize,10})",
            $"{stealCount,2} 次 ({stolenSize,10})");
    }
}
