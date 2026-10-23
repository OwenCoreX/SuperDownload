using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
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

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };

        using var client = new HttpClient(handler);
        using var cts = new CancellationTokenSource();

        // 1. Total timer: Begins before issuing the HEAD metadata request
        var totalStopwatch = Stopwatch.StartNew();

        var headRequest = new HttpHeadRequest(client);
        string testUrl = args[0];
        string downloadsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Downloads");

        HttpHeadRequestItem headRequestItem = await headRequest.GetHeadAsync(testUrl, cts.Token);

        if (!Directory.Exists(downloadsDir))
        {
            Directory.CreateDirectory(downloadsDir);
        }

        string destinationPath = Path.Combine(downloadsDir, headRequestItem.FileName);

        var chunkingStrategy = new AdaptiveMicroChunkingStrategy(512 * 1024, 1024 * 1024 * 32);
        var chunks = headRequestItem.ContentLength > 0
            ? chunkingStrategy.CreateChunksList(headRequestItem.ContentLength)
            : [];

        var task = new DownloadTask
        {
            Url = testUrl,
            DestinationPath = destinationPath,
            FileName = headRequestItem.FileName,
            ContentLength = headRequestItem.ContentLength,
            SupportsRange = headRequestItem.SupportsRange,
            Chunks = chunks
        };

        Console.WriteLine($"Url: {task.Url}");
        Console.WriteLine($"FileName: {task.FileName}");
        Console.WriteLine($"Chunk Count: {task.Chunks?.Count ?? 0}");
        Console.WriteLine($"FileSize: {task.FileSize}");
        Console.WriteLine($"Destination Path: {task.DestinationPath}");

        var option = new DownloadOption
        {
            MaxDegreeOfParallelism = 64
        };

        var scheduler = new WorkerPoolScheduler(client, option);
        using var engine = new DownloadEngine(scheduler);

        int step = 1;
        double maxSpeedMB = 0.0;

        // 2. Transfer timer: Starts immediately when the first byte of payload data arrives
        var transferStopwatch = new Stopwatch();

        engine.ProgressChanged += (sender, report) =>
        {
            if (report.DownloadedBytes > 0 && !transferStopwatch.IsRunning)
            {
                transferStopwatch.Start();
            }

            double speedMB = report.BytesPerSecond / (1024.0 * 1024.0);
            double downloadedMB = report.DownloadedBytes / (1024.0 * 1024.0);
            double totalMB = report.TotalBytes / (1024.0 * 1024.0);

            maxSpeedMB = Math.Max(maxSpeedMB, speedMB);

            const int barWidth = 16;
            int filled = (int)Math.Clamp((report.ProgressPercentage / 100.0) * barWidth, 0, barWidth);
            string bar = new string('=', filled) + new string('-', Math.Max(0, barWidth - filled));

            string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");

            // Calculate Estimated Time of Arrival (ETA)
            string etaStr = "--:--";
            if (report.BytesPerSecond > 1024 && report.TotalBytes > report.DownloadedBytes)
            {
                double remainingSeconds = (double)(report.TotalBytes - report.DownloadedBytes) / report.BytesPerSecond;
                TimeSpan eta = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds));
                etaStr = eta.ToString(@"mm\:ss");
            }

            // Current elapsed transfer time
            string elapsedStr = transferStopwatch.IsRunning
                ? transferStopwatch.Elapsed.ToString(@"mm\:ss")
                : "00:00";

            Console.WriteLine(
                $"[{timeStamp}] [#{step++,03}] [{bar}] {report.ProgressPercentage,6:F2}% | {downloadedMB,7:F2} / {totalMB:F2} MB | Speed: {speedMB,6:F2} MB/s | Elapsed: {elapsedStr} | ETA: {etaStr}");
        };

        using var cancellationTokenSource = new CancellationTokenSource();
        Console.CancelKeyPress += async (s, e) =>
        {
            e.Cancel = true;
            await engine.PauseAsync();
            cancellationTokenSource.Cancel();
        };

        bool downloadSuccess = false;

        try
        {
            await engine.StartAsync(task, cancellationTokenSource.Token);
            downloadSuccess = true;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("\n[Notice] Download operation was cancelled.");
        }
        finally
        {
            transferStopwatch.Stop();
            await scheduler.DisposeAsync();
        }

        if (downloadSuccess && File.Exists(destinationPath))
        {
            // 3. Compute SHA-256 and print summary
            Console.WriteLine("\n[Hashing] Computing SHA-256 checksum...");
            var hashStopwatch = Stopwatch.StartNew();
            string sha256 = await ComputeSha256Async(destinationPath, cancellationTokenSource.Token);
            hashStopwatch.Stop();

            totalStopwatch.Stop();

            double transferSeconds = transferStopwatch.Elapsed.TotalSeconds;
            double avgSpeedMB = transferSeconds > 0
                ? ((task.ContentLength ?? 0) / (1024.0 * 1024.0)) / transferSeconds
                : 0.0;

            Console.WriteLine("\n======================= SuperDownload Report =======================");
            Console.WriteLine($"File Name: {task.FileName}");
            Console.WriteLine($"File Size: {headRequestItem.FileSize} ({task.ContentLength:N0} bytes)");
            Console.WriteLine(
                $"Chunk Count: {task.Chunks?.Count ?? 0} (ChunkSize:{FileHelper.ToReadableFileSize(chunkingStrategy.ChunkSize)}, LastChunkSize:{FileHelper.ToReadableFileSize(chunkingStrategy.LastChunkSize)})");
            Console.WriteLine($"Transfer Duration (实际下载耗时): {transferStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"Average Speed (平均传输速度): {avgSpeedMB:F2} MB/s");
            Console.WriteLine($"Peak Speed (最大下载速度): {maxSpeedMB:F2} MB/s");
            Console.WriteLine($"Hash Duration (哈希计算耗时): {hashStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"End-to-End Total (端到端总耗时): {totalStopwatch.Elapsed:hh\\:mm\\:ss\\.fff}");
            Console.WriteLine($"SHA-256 Checksum: {sha256}");
            Console.WriteLine("==============================================================================");

            Console.ReadKey();
        }
    }

    /// <summary>
    /// Computes the SHA-256 hash asynchronously using a 1 MB buffer to minimize memory overhead.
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