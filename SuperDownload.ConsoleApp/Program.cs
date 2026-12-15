using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Requests;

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

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };

        using var client = new HttpClient(handler);
        using var cts = new CancellationTokenSource();

        // 1. Total timer: begins before issuing the HEAD metadata request.
        // 1. 总计时器：在发起 HEAD 元数据探测请求之前启动。
        var totalStopwatch = Stopwatch.StartNew();

        var headRequest = new HttpHeadRequest(client);
        string testUrl = args[0];
        string downloadsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Downloads");

        HttpHeadRequestItem headRequestItem = await headRequest.GetHeadAsync(testUrl, cts.Token);

        if (!Directory.Exists(downloadsDir))
        {
            Directory.CreateDirectory(downloadsDir);
        }

        string fileName = headRequestItem.FileName ?? "download.bin";
        string destinationPath = Path.Combine(downloadsDir, fileName);

        var chunkingStrategy = new AdaptiveMicroChunkingStrategy(512 * 1024, 1024 * 1024 * 32);
        var chunks = headRequestItem.ContentLength > 0
            ? chunkingStrategy.CreateChunksList(headRequestItem.ContentLength)
            : [];

        var task = new DownloadTask
        {
            Url = testUrl,
            DestinationPath = destinationPath,
            FileName = fileName,
            MimeType = headRequestItem.MimeType ?? "application/octet-stream",
            ContentLength = headRequestItem.ContentLength,
            SupportsRange = headRequestItem.SupportsRange,
            Chunks = chunks
        };

        Console.WriteLine($"Url: {task.Url}");
        Console.WriteLine($"FileName: {task.FileName}");
        Console.WriteLine($"Initial Chunk Count: {task.Chunks?.Count ?? 0}");
        Console.WriteLine($"FileSize: {task.FileSize}");
        Console.WriteLine($"Destination Path: {task.DestinationPath}");

        var option = new DownloadOption
        {
            MaxDegreeOfParallelism = 64
        };

        var scheduler = new WorkerPoolScheduler(client, option);
        using var engine = new DownloadEngine(scheduler);
        using var ui = new ConsoleUILayout();

        int step = 1;
        int stealCount = 0;
        double maxSpeedBps = 0.0;

        // 2. Transfer timer: starts immediately when the first byte of payload data arrives.
        // 2. 传输计时器：在收到首批有效载荷字节时立即启动。
        var transferStopwatch = new Stopwatch();

        void RefreshStatusBar()
        {
            int totalWorkers = engine.TotalWorkers;
            int activeWorkers = engine.ActiveWorkers;
            ui.UpdateStatusItems(
                ("Workers", totalWorkers.ToString()),
                ("Active Workers", $"{activeWorkers}/{totalWorkers}"),
                ("Idle Workers", Math.Max(0, totalWorkers - activeWorkers).ToString()),
                ("Work Steals", Volatile.Read(ref stealCount).ToString())
            );
        }

        engine.WorkStolen += (sender, steal) =>
        {
            Interlocked.Increment(ref stealCount);
            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            string stolenSize = FileHelper.ToReadableFileSize(steal.StolenBytes);

            ui.WriteLog(
                $"[{timeStamp}] [WORK-STEAL] Worker #{steal.ThiefWorkerId} stole {stolenSize} ({steal.StolenBytes:N0} B) from Worker #{steal.VictimWorkerId} (Chunk #{steal.VictimChunkIndex} -> Chunk #{steal.StolenChunkIndex})",
                ConsoleColor.Yellow);
            RefreshStatusBar();
        };

        engine.ProgressChanged += (sender, report) =>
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

            // Calculate Estimated Time of Arrival (ETA).
            // 计算预计剩余时间 (ETA)。
            string etaStr = "--:--";
            if (report.BytesPerSecond > 1024 && report.TotalBytes > report.DownloadedBytes)
            {
                double remainingSeconds = (double)(report.TotalBytes - report.DownloadedBytes) / report.BytesPerSecond;
                TimeSpan eta = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds));
                etaStr = eta.ToString(@"mm\:ss");
            }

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
            await engine.PauseAsync();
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
            await engine.StartAsync(task, cancellationTokenSource.Token);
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
            await scheduler.DisposeAsync();
        }

        if (downloadSuccess && File.Exists(destinationPath))
        {
            // 3. Compute SHA-256 and print summary report.
            // 3. 计算 SHA-256 校验和并输出汇总报告。
            Console.WriteLine("\n[Hashing] Computing SHA-256 checksum...");
            var hashStopwatch = Stopwatch.StartNew();
            string sha256 = await ComputeSha256Async(destinationPath, cancellationTokenSource.Token);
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
                $"ChunkCount(分块数量): {task.Chunks?.Count ?? 0} (ChunkSize: {FileHelper.ToReadableFileSize(chunkingStrategy.ChunkSize)}, LastChunkSize: {FileHelper.ToReadableFileSize(chunkingStrategy.LastChunkSize)}, Stolen: {stealCount})");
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

    /// <summary>
    /// Computes the SHA-256 hash asynchronously using a 1 MB buffer to minimize memory overhead.
    /// 使用 1 MB 缓冲区异步计算文件的 SHA-256 哈希值，以降低内存开销。
    /// </summary>
    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        using var sha256 = SHA256.Create();
        var fileStreamOptions = new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            BufferSize = 1024 * 1024
        };

        using var stream = new FileStream(filePath, fileStreamOptions);
        byte[] hashBytes = await sha256.ComputeHashAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hashBytes);
    }
}
