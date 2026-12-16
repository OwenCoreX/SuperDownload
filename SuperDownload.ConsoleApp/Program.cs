using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Services;

public class Program
{
    public static async Task Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            Console.WriteLine("Usage: SuperDownload.ConsoleApp <url>");
            return;
        }

        using var cts = new CancellationTokenSource();

        // 1. Total timer: begins before issuing the HEAD metadata request.
        // 1. 总计时器：在发起 HEAD 元数据探测请求之前启动。
        var totalStopwatch = Stopwatch.StartNew();

        string testUrl = args[0];
        string downloadsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Downloads");

        var option = new DownloadOption
        {
            MaxDegreeOfParallelism = 64
        };

        using var ui = new ConsoleUILayout();
        using var loggerFactory = new ConsoleUiLoggerFactory(ui, LogLevel.Warning);
        await using IDownloadService downloadService = new DownloadService(option, loggerFactory: loggerFactory);

        DownloadTask task = await downloadService.PrepareTaskAsync(testUrl, downloadsDir, cancellationToken: cts.Token);

        Console.WriteLine($"Url: {task.Url}");
        Console.WriteLine($"FileName: {task.FileName}");
        Console.WriteLine($"Initial Chunk Count: {task.Chunks?.Count ?? 0}");
        Console.WriteLine($"FileSize: {task.FileSize}");
        Console.WriteLine($"Destination Path: {task.DestinationPath}");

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
                ("State", downloadService.State.ToString()),
                ("Workers", totalWorkers.ToString()),
                ("Active Workers", $"{activeWorkers}/{totalWorkers}"),
                ("Idle Workers", Math.Max(0, totalWorkers - activeWorkers).ToString()),
                ("Work Steals", Volatile.Read(ref stealCount).ToString())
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

            string suffix = string.IsNullOrWhiteSpace(stateEvent.ErrorMessage)
                ? string.Empty
                : $" ({stateEvent.ErrorMessage})";

            ui.WriteLog(
                $"[{timeStamp}] [STATE] {stateEvent.PreviousState} -> {stateEvent.NewState}{suffix}",
                color);
            RefreshStatusBar();
        };

        downloadService.WorkStolen += (sender, steal) =>
        {
            Interlocked.Increment(ref stealCount);
            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            string stolenSize = FileHelper.ToReadableFileSize(steal.StolenBytes);

            ui.WriteLog(
                $"[{timeStamp}] [WORK-STEAL] Worker #{steal.ThiefWorkerId} stole {stolenSize} ({steal.StolenBytes:N0} B) from Worker #{steal.VictimWorkerId} (Chunk #{steal.VictimChunkIndex} -> Chunk #{steal.StolenChunkIndex})",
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
            string totalStr = report.TotalBytes > 0 ? FileHelper.ToReadableFileSize(report.TotalBytes) : "Unknown";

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
                $"[{timeStamp}] [#{step++,03}] [{bar}] {report.ProgressPercentage,6:F2}% | {downloadedStr,10} / {totalStr,-10} | Speed: {speedStr,12} | Elapsed: {elapsedStr} | ETA: {etaStr}");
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
            ui.WriteLog("[Notice] Download operation was cancelled.", ConsoleColor.DarkYellow);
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
            Console.WriteLine("\n[Hashing] Computing SHA-256 checksum...");
            var hashStopwatch = Stopwatch.StartNew();
            string sha256 = await downloadService.ComputeSha256Async(task.DestinationPath, cancellationTokenSource.Token);
            hashStopwatch.Stop();

            totalStopwatch.Stop();

            double transferSeconds = transferStopwatch.Elapsed.TotalSeconds;
            double avgSpeedBps = transferSeconds > 0
                ? (task.ContentLength ?? task.DownloadBytes) / transferSeconds
                : 0.0;

            Console.WriteLine("\n======================= SuperDownload Report =======================");
            Console.WriteLine($"FileName(文件名): {task.FileName}");
            Console.WriteLine($"FileSize(文件大小): {FileHelper.ToReadableFileSize(task.ContentLength)} ({task.ContentLength:N0} bytes)");
            Console.WriteLine(
                $"ChunkCount(分块数量): {task.Chunks?.Count ?? 0} (ChunkSize: {FileHelper.ToReadableFileSize(task.InitialChunkSize)}, LastChunkSize: {FileHelper.ToReadableFileSize(task.LastChunkSize)}, Stolen: {stealCount})");
            Console.WriteLine($"TransferDuration(实际下载耗时): {transferStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"AverageSpeed(平均传输速度): {FileHelper.FormatSpeed(avgSpeedBps)}");
            Console.WriteLine($"PeakSpeed(最大下载速度): {FileHelper.FormatSpeed(maxSpeedBps)}");
            Console.WriteLine($"HashDuration(哈希计算耗时): {hashStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"End-to-End Total(端到端总耗时): {totalStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"SHA-256 Checksum(SHA-256校验和): {sha256}");
            Console.WriteLine("====================================================================");

            Console.ReadKey();
        }
    }
}
