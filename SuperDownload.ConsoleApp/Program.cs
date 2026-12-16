using System;
using System.Diagnostics;
using System.IO;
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
        Console.OutputEncoding = System.Text.Encoding.UTF8;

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

        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            Console.WriteLine(strings.Usage);
            return;
        }

        using var cts = new CancellationTokenSource();

        // 1. Total timer: begins before issuing the HEAD metadata request.
        // 1. 总计时器：在发起 HEAD 元数据探测请求之前启动。
        var totalStopwatch = Stopwatch.StartNew();

        string testUrl = args[0];
        string downloadsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Downloads");

        DownloadOption option = configResult.Settings.ToDownloadOption();

        using var ui = new ConsoleUILayout(strings.StatusBarFallbackTitle);
        using var loggerFactory = new ConsoleUiLoggerFactory(ui, LogLevel.Warning);
        await using IDownloadService downloadService = new DownloadService(option, loggerFactory: loggerFactory);

        DownloadTask task = await downloadService.PrepareTaskAsync(testUrl, downloadsDir, cancellationToken: cts.Token);

        Console.WriteLine($"{strings.LabelUrl}: {task.Url}");
        Console.WriteLine($"{strings.LabelFileName}: {task.FileName}");
        Console.WriteLine($"{strings.LabelInitialChunkCount}: {task.Chunks?.Count ?? 0}");
        Console.WriteLine($"{strings.LabelFileSize}: {task.FileSize}");
        Console.WriteLine($"{strings.LabelDestinationPath}: {task.DestinationPath}");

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
            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            ConsoleColor color = stateEvent.NewState switch
            {
                DownloadState.Completed => ConsoleColor.Green,
                DownloadState.Failed => ConsoleColor.Red,
                DownloadState.Paused or DownloadState.Pausing => ConsoleColor.DarkYellow,
                _ => ConsoleColor.Cyan
            };

            ui.WriteLog(
                strings.FormatStateChanged(timeStamp, stateEvent.PreviousState, stateEvent.NewState, stateEvent.ErrorMessage),
                color);
            RefreshStatusBar();
        };

        downloadService.WorkStolen += (sender, steal) =>
        {
            Interlocked.Increment(ref stealCount);
            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            string stolenSize = FileHelper.ToReadableFileSize(steal.StolenBytes);

            ui.WriteLog(
                strings.FormatWorkStolen(
                    timeStamp,
                    steal.ThiefWorkerId,
                    steal.VictimWorkerId,
                    stolenSize,
                    steal.StolenBytes,
                    steal.VictimChunkIndex,
                    steal.StolenChunkIndex),
                ConsoleColor.Yellow);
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
            string bar = new string('=', filled) + new string('-', Math.Max(0, barWidth - filled));

            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            string speedStr = FileHelper.FormatSpeed(report.BytesPerSecond);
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

            ui.WriteLog(
                strings.FormatProgressLine(
                    timeStamp,
                    step++,
                    bar,
                    report.ProgressPercentage,
                    downloadedStr,
                    totalStr,
                    speedStr,
                    elapsedStr,
                    etaStr));
            RefreshStatusBar();
        };

        using var cancellationTokenSource = new CancellationTokenSource();
        Console.CancelKeyPress += async (s, e) =>
        {
            e.Cancel = true;
            await downloadService.PauseAsync();
            cancellationTokenSource.Cancel();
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
            ui.WriteLog(strings.DownloadCancelledNotice, ConsoleColor.DarkYellow);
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
            // 3. Compute SHA-256 and print summary report.
            // 3. 计算 SHA-256 校验和并输出汇总报告。
            Console.WriteLine(strings.HashingNotice);
            var hashStopwatch = Stopwatch.StartNew();
            string sha256 = await downloadService.ComputeSha256Async(task.DestinationPath, cancellationTokenSource.Token);
            hashStopwatch.Stop();

            totalStopwatch.Stop();

            double transferSeconds = transferStopwatch.Elapsed.TotalSeconds;
            double avgSpeedBps = transferSeconds > 0
                ? (task.ContentLength ?? task.DownloadBytes) / transferSeconds
                : 0.0;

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
            Console.WriteLine(strings.ReportAverageSpeed(FileHelper.FormatSpeed(avgSpeedBps)));
            Console.WriteLine(strings.ReportPeakSpeed(FileHelper.FormatSpeed(maxSpeedBps)));
            Console.WriteLine(strings.ReportHashDuration(hashStopwatch.Elapsed));
            Console.WriteLine(strings.ReportEndToEndTotal(totalStopwatch.Elapsed));
            Console.WriteLine(strings.ReportSha256(sha256));
            Console.WriteLine(strings.ReportFooter);

            Console.ReadKey();
        }
    }
}
