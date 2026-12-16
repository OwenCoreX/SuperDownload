using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Services;

public class Program
{
    public static async Task Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        // Load or generate ./config/settings.superdownload.jsonc on startup.
        // 启动时读取或生成 ./config/settings.superdownload.jsonc 配置文件。
        SettingsLoadResult configResult = ConsoleSettingsManager.LoadOrCreate();
        ConsoleStrings strings = ConsoleStrings.FromLanguage(configResult.Settings.Language);

        if (configResult.WasCreated)
        {
            Console.WriteLine(strings.ConfigCreated(configResult.FilePath));
        }
        else if (!string.IsNullOrWhiteSpace(configResult.WarningMessage))
        {
            Console.WriteLine(strings.ConfigLoadWarning(configResult.FilePath, configResult.WarningMessage));
        }

        // Direct CLI mode when a URL argument is provided.
        // 当命令行传入 URL 参数时，直接执行单次下载。
        if (args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
        {
            await RunDownloadTaskAsync(args[0].Trim(), configResult.Settings, strings);
            return;
        }

        // Interactive loop mode when started without arguments.
        // 无参数启动时进入交互式循环下载模式。
        do
        {
            // Reload configuration before each task so user edits take effect without restarting.
            // 每次任务前重新读取配置，使用户修改配置后无需重启即可生效。
            configResult = ConsoleSettingsManager.LoadOrCreate();
            strings = ConsoleStrings.FromLanguage(configResult.Settings.Language);

            Console.WriteLine(strings.PromptEnterUrl);
            string? inputUrl = Console.ReadLine()?.Trim();

            if (string.IsNullOrWhiteSpace(inputUrl))
            {
                Console.WriteLine(strings.EmptyUrlNotice);
            }
            else if (!IsValidHttpUrl(inputUrl))
            {
                Console.WriteLine(strings.InvalidUrlNotice);
            }
            else
            {
                await RunDownloadTaskAsync(inputUrl, configResult.Settings, strings);
            }
        }
        while (IsContinueDownload(strings));
    }

    private static bool IsValidHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static bool IsContinueDownload(ConsoleStrings strings)
    {
        Console.WriteLine();
        Console.WriteLine(strings.PromptContinueDownload);
        string? userInput = Console.ReadLine()?.Trim();
        return string.Equals(userInput, "Y", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RunDownloadTaskAsync(
        string url,
        ConsoleAppSettings settings,
        ConsoleStrings strings)
    {
        // 1. Total timer: begins before issuing the HEAD metadata request.
        // 1. 总计时器：在发起 HEAD 元数据探测请求之前启动。
        var totalStopwatch = Stopwatch.StartNew();

        string saveDirectory = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
        Directory.CreateDirectory(saveDirectory);

        DownloadOption option = settings.ToDownloadOption();

        using var ui = new ConsoleUILayout(strings.StatusBarFallbackTitle);
        using var loggerFactory = new ConsoleUiLoggerFactory(ui, coreMinLevel: LogLevel.Warning, appMinLevel: LogLevel.Information);
        ILogger appLogger = loggerFactory.CreateLogger("Download");
        ILogger stateLogger = loggerFactory.CreateLogger("State");
        ILogger stealLogger = loggerFactory.CreateLogger("WorkSteal");
        await using IDownloadService downloadService = new DownloadService(option, loggerFactory: loggerFactory);

        using var cancellationTokenSource = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = async (s, e) =>
        {
            e.Cancel = true;
            try
            {
                await downloadService.PauseAsync();
            }
            catch
            {
                // Ignore pause errors during cancellation.
                // 取消期间忽略暂停异常。
            }

            cancellationTokenSource.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;

        try
        {
            DownloadTask task = await downloadService.PrepareTaskAsync(
                url,
                saveDirectory,
                cancellationToken: cancellationTokenSource.Token);

            // Auto-rename duplicate files by appending (1), (2), ... without modifying Core.
            // 在不修改 Core 的前提下，检测到同名文件时自动追加 (1)、(2)... 重命名。
            string originalFileName = task.FileName;
            var (uniqueFileName, uniqueFullPath, wasRenamed) =
                SaveDirectoryResolver.ResolveUniqueFilePath(saveDirectory, originalFileName);

            if (wasRenamed)
            {
                task = CloneTaskWithDestination(task, uniqueFileName, uniqueFullPath);
                Console.WriteLine(strings.DuplicateFileRenamed(originalFileName, uniqueFileName));
            }

            Console.WriteLine($"{strings.LabelUrl}: {task.Url}");
            Console.WriteLine($"{strings.LabelFileName}: {task.FileName}");
            Console.WriteLine($"{strings.LabelInitialChunkCount}: {task.Chunks?.Count ?? 0}");
            Console.WriteLine($"{strings.LabelFileSize}: {task.FileSize}");
            Console.WriteLine($"{strings.LabelDestinationPath}: {Path.GetFullPath(task.DestinationPath)}");

            int step = 1;
            int stealCount = 0;
            double maxSpeedBps = 0.0;

            // 2. Transfer timer: starts immediately when the first byte of payload data arrives.
            // 2. 传输计时器：在收到首批有效载荷字节时立即启动。
            var transferStopwatch = new Stopwatch();

            void RefreshStatusBar()
            {
                int totalWorkers = downloadService.TotalWorkers;
                int activeWorkers = downloadService.ActiveWorkers;
                ui.UpdateStatusItems(
                    (strings.StatusState, strings.FormatDownloadState(downloadService.State)),
                    (strings.StatusWorkers, totalWorkers.ToString()),
                    (strings.StatusActiveWorkers, $"{activeWorkers}/{totalWorkers}"),
                    (strings.StatusIdleWorkers, Math.Max(0, totalWorkers - activeWorkers).ToString()),
                    (strings.StatusWorkSteals, Volatile.Read(ref stealCount).ToString())
                );
            }

            downloadService.StateChanged += (sender, stateEvent) =>
            {
                string message = strings.FormatStateChangedBody(
                    stateEvent.PreviousState,
                    stateEvent.NewState,
                    stateEvent.ErrorMessage);

                switch (stateEvent.NewState)
                {
                    case DownloadState.Failed:
                        stateLogger.LogError("{Message}", message);
                        break;
                    case DownloadState.Paused:
                    case DownloadState.Pausing:
                        stateLogger.LogWarning("{Message}", message);
                        break;
                    default:
                        stateLogger.LogInformation("{Message}", message);
                        break;
                }

                RefreshStatusBar();
            };

            downloadService.WorkStolen += (sender, steal) =>
            {
                Interlocked.Increment(ref stealCount);
                string stolenSize = FileHelper.ToReadableFileSize(steal.StolenBytes);
                string message = strings.FormatWorkStolenBody(
                    steal.ThiefWorkerId,
                    steal.VictimWorkerId,
                    stolenSize,
                    steal.StolenBytes,
                    steal.VictimChunkIndex,
                    steal.StolenChunkIndex);

                stealLogger.LogWarning("{Message}", message);
                RefreshStatusBar();
            };

            downloadService.ProgressChanged += (sender, report) =>
            {
                if (report.DownloadedBytes > 0 && !transferStopwatch.IsRunning)
                {
                    transferStopwatch.Start();
                }

                maxSpeedBps = Math.Max(maxSpeedBps, report.BytesPerSecond);

                const int barWidth = 16;
                int filled = (int)Math.Clamp((report.ProgressPercentage / 100.0) * barWidth, 0, barWidth);
                string filledBar = new string('=', filled);
                string emptyBar = new string('-', Math.Max(0, barWidth - filled));

                string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
                string speedStr = FileHelper.FormatSpeedWithBandwidth(report.BytesPerSecond);
                string downloadedStr = FileHelper.ToReadableFileSize(report.DownloadedBytes);
                string totalStr = report.TotalBytes > 0 ? FileHelper.ToReadableFileSize(report.TotalBytes) : strings.UnknownSize;

                // Format Estimated Time of Arrival (ETA) from Core report.
                // 格式化来自 Core 上报的预计剩余时间 (ETA)。
                string etaStr = report.EstimatedRemainingTime.HasValue
                    ? report.EstimatedRemainingTime.Value.ToString(@"mm\:ss")
                    : "--:--";

                // Current elapsed transfer time.
                // 当前已耗费的传输时间。
                string elapsedStr = transferStopwatch.IsRunning
                    ? transferStopwatch.Elapsed.ToString(@"mm\:ss")
                    : "00:00";

                ui.WriteColoredSegments(
                    ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                    ("[INF] ", ConsoleColor.Green),
                    ("[Progress] ", ConsoleColor.DarkCyan),
                    ($"[#{step++,03}] ", ConsoleColor.DarkGray),
                    ("[", ConsoleColor.DarkGray),
                    (filledBar, ConsoleColor.Green),
                    (emptyBar, ConsoleColor.DarkGray),
                    ("] ", ConsoleColor.DarkGray),
                    ($"{report.ProgressPercentage,6:F2}%", ConsoleColor.Cyan),
                    (" | ", ConsoleColor.DarkGray),
                    ($"{downloadedStr,10} / {totalStr,-10}", ConsoleColor.White),
                    ($" | {strings.ProgressSpeedLabel}: ", ConsoleColor.DarkGray),
                    ($"{speedStr,24}", ConsoleColor.Yellow),
                    ($" | {strings.ProgressElapsedLabel}: ", ConsoleColor.DarkGray),
                    (elapsedStr, ConsoleColor.DarkCyan),
                    ($" | {strings.ProgressEtaLabel}: ", ConsoleColor.DarkGray),
                    (etaStr, ConsoleColor.DarkCyan));

                RefreshStatusBar();
            };

            bool downloadSuccess = false;
            using var statusTimerCts = new CancellationTokenSource();

            ui.Start();
            RefreshStatusBar();

            // Keep the bottom green taskbar responsive even between progress ticks.
            // 即使在进度采样间隔之间，也持续刷新底部绿色任务栏。
            var statusBarLoop = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
                try
                {
                    while (await timer.WaitForNextTickAsync(statusTimerCts.Token))
                    {
                        RefreshStatusBar();
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                    // 正常退出。
                }
            });

            try
            {
                await downloadService.StartAsync(task, cancellationToken: cancellationTokenSource.Token);
                downloadSuccess = task.State == DownloadState.Completed;
            }
            catch (OperationCanceledException)
            {
                appLogger.LogWarning("{Message}", strings.DownloadCancelledNotice);
            }
            finally
            {
                transferStopwatch.Stop();
                await statusTimerCts.CancelAsync();
                await statusBarLoop;
                ui.Stop();
            }

            if (downloadSuccess && File.Exists(task.DestinationPath))
            {
                // 3. Compute SHA-256 and print summary report with absolute file & folder paths.
                // 3. 计算 SHA-256 校验和并输出包含文件与目录绝对路径的汇总报告。
                Console.WriteLine(strings.HashingNotice);
                var hashStopwatch = Stopwatch.StartNew();
                string sha256 = await downloadService.ComputeSha256Async(task.DestinationPath, cancellationTokenSource.Token);
                hashStopwatch.Stop();

                totalStopwatch.Stop();

                double transferSeconds = transferStopwatch.Elapsed.TotalSeconds;
                double avgSpeedBps = transferSeconds > 0
                    ? (task.ContentLength ?? task.DownloadBytes) / transferSeconds
                    : 0.0;

                string fullFilePath = Path.GetFullPath(task.DestinationPath);
                string fullFolderPath = Path.GetDirectoryName(fullFilePath) ?? saveDirectory;

                Console.WriteLine(strings.ReportHeader);
                Console.WriteLine(strings.ReportFileName(task.FileName));
                Console.WriteLine(strings.ReportFileSize(FileHelper.ToReadableFileSize(task.ContentLength), task.ContentLength));
                Console.WriteLine(
                    strings.ReportChunkCount(
                        task.Chunks?.Count ?? 0,
                        FileHelper.ToReadableFileSize(task.InitialChunkSize),
                        FileHelper.ToReadableFileSize(task.LastChunkSize),
                        stealCount));
                Console.WriteLine(strings.ReportTransferDuration(transferStopwatch.Elapsed));
                Console.WriteLine(strings.ReportAverageSpeed(FileHelper.FormatSpeedWithBandwidth(avgSpeedBps)));
                Console.WriteLine(strings.ReportPeakSpeed(FileHelper.FormatSpeedWithBandwidth(maxSpeedBps)));
                Console.WriteLine(strings.ReportHashDuration(hashStopwatch.Elapsed));
                Console.WriteLine(strings.ReportEndToEndTotal(totalStopwatch.Elapsed));
                Console.WriteLine(strings.ReportSha256(sha256));
                Console.WriteLine(strings.ReportAbsoluteFilePath(fullFilePath));
                Console.WriteLine(strings.ReportAbsoluteFolderPath(fullFolderPath));
                Console.WriteLine(strings.ReportFooter);

                PrintWorkerSummary(ui, downloadService.GetWorkerStatistics(), task, strings);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine(strings.DownloadCancelledNotice);
        }
        catch (Exception ex)
        {
            Console.WriteLine(strings.DownloadFailedNotice(ex.Message));
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static void PrintWorkerSummary(
        ConsoleUILayout ui,
        System.Collections.Generic.IReadOnlyList<WorkerStatistics> workers,
        DownloadTask task,
        ConsoleStrings strings)
    {
        Console.WriteLine();
        string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string readableFileSize = FileHelper.ToReadableFileSize(task.ContentLength ?? task.DownloadBytes);

        ui.WriteColoredSegments(
            ($"[{timeStamp}] ", ConsoleColor.DarkGray),
            ("[INF] ", ConsoleColor.Green),
            ("[WorkerSummary] ", ConsoleColor.Cyan),
            ($"=== {strings.WorkerSummaryTitle} ===", ConsoleColor.Cyan));

        ui.WriteColoredSegments(
            ($"[{timeStamp}] ", ConsoleColor.DarkGray),
            ("[INF] ", ConsoleColor.Green),
            ("[WorkerSummary] ", ConsoleColor.Cyan),
            (strings.WorkerSummaryFileLine(task.FileName, readableFileSize), ConsoleColor.White));

        const int barWidth = 16;
        foreach (WorkerStatistics worker in workers)
        {
            string workerTag = strings.WorkerLabel(worker.WorkerId);

            if (!worker.DidWork)
            {
                ui.WriteColoredSegments(
                    ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                    ("[INF] ", ConsoleColor.DarkGray),
                    ("[Worker] ", ConsoleColor.DarkGray),
                    ($"{workerTag,-10}", ConsoleColor.DarkGray),
                    (" | ", ConsoleColor.DarkGray),
                    (strings.WorkerIdleText, ConsoleColor.DarkGray));
                continue;
            }

            int filled = (int)Math.Clamp((worker.SharePercentage / 100.0) * barWidth, 0, barWidth);
            string filledBar = new string('=', filled);
            string emptyBar = new string('-', Math.Max(0, barWidth - filled));
            string durationStr = worker.ActiveDuration.TotalHours >= 1
                ? worker.ActiveDuration.ToString(@"hh\:mm\:ss\.fff")
                : worker.ActiveDuration.ToString(@"mm\:ss\.fff");
            string stealsValue = strings.FormatWorkerStealsValue(worker.StolenTaskCount, worker.FormattedStolenSize);
            ConsoleColor stealColor = worker.StolenTaskCount > 0 ? ConsoleColor.Yellow : ConsoleColor.DarkGray;

            ui.WriteColoredSegments(
                ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                ("[INF] ", ConsoleColor.Green),
                ("[Worker] ", ConsoleColor.Cyan),
                ($"{workerTag,-10}", ConsoleColor.White),
                (" [", ConsoleColor.DarkGray),
                (filledBar, ConsoleColor.Green),
                (emptyBar, ConsoleColor.DarkGray),
                ("] ", ConsoleColor.DarkGray),
                ($"{worker.SharePercentage,6:F2}%", ConsoleColor.Cyan),
                (" | ", ConsoleColor.DarkGray),
                ($"{worker.FormattedDownloadedSize,10}", ConsoleColor.White),
                ($" | {strings.WorkerStealsLabel}: ", ConsoleColor.DarkGray),
                (stealsValue, stealColor),
                ($" | {strings.WorkerChunksLabel}: ", ConsoleColor.DarkGray),
                ($"{worker.CompletedChunks,3}", ConsoleColor.Cyan),
                ($" | {strings.WorkerDurationLabel}: ", ConsoleColor.DarkGray),
                (durationStr, ConsoleColor.DarkCyan));
        }
    }

    private static DownloadTask CloneTaskWithDestination(
        DownloadTask source,
        string newFileName,
        string newDestinationPath)
    {
        return new DownloadTask
        {
            Id = source.Id,
            Url = source.Url,
            DestinationPath = newDestinationPath,
            FileName = newFileName,
            MimeType = source.MimeType,
            Etag = source.Etag,
            LastModified = source.LastModified,
            ContentLength = source.ContentLength,
            SupportsRange = source.SupportsRange,
            CreatedAt = source.CreatedAt,
            State = source.State,
            ErrorMessage = source.ErrorMessage,
            Chunks = source.Chunks,
            InitialChunkSize = source.InitialChunkSize,
            LastChunkSize = source.LastChunkSize
        };
    }
}
