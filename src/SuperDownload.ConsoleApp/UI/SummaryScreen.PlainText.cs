using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class SummaryScreen
    {
        private static void WritePlainTextReport(SummaryData data, ConsoleAppSettings settings, ConsoleStrings strings)
        {
            string fileName = data.Task.FileName ?? Path.GetFileName(data.FullFilePath);
            Console.WriteLine(data.IsSuccess ? strings.ReportHeader : strings.SummaryScreenFailureTitle(fileName));
            if (data.IsSuccess && HasHtmlContentWarning(data))
            {
                Console.WriteLine(strings.SummaryHtmlContentBanner);
            }
            if (!data.IsSuccess && data.FailureAdvice != null)
            {
                Console.WriteLine(data.FailureAdvice.Title);
                if (!string.IsNullOrWhiteSpace(data.FailureAdvice.RawMessage))
                {
                    Console.WriteLine(data.FailureAdvice.RawMessage);
                }
            }

            Console.WriteLine(strings.ReportFileName(fileName));

            long? sizeBytes = data.Task.ContentLength ?? (data.Task.DownloadBytes > 0 ? data.Task.DownloadBytes : null);
            Console.WriteLine(strings.ReportFileSize(FileHelper.ToReadableFileSize(sizeBytes), sizeBytes));
            Console.WriteLine(strings.ReportMultiThread(data.Task.UsedMultiThread));

            int chunkCount = data.Task.GetChunksSnapshot().Count;
            if (chunkCount > 0)
            {
                Console.WriteLine(strings.ReportChunkCount(
                    chunkCount,
                    FileHelper.ToReadableFileSize(data.Task.InitialChunkSize),
                    FileHelper.ToReadableFileSize(data.Task.LastChunkSize),
                    data.StealCount));
            }

            Console.WriteLine(strings.ReportTransferDuration(data.TransferDuration));
            Console.WriteLine(strings.ReportAverageSpeed(FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps)));
            Console.WriteLine(strings.ReportPeakSpeed(FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps)));
            Console.WriteLine(strings.ReportHashDuration(data.HashDuration));
            Console.WriteLine(strings.ReportEndToEndTotal(data.TotalDuration));

            if (data.Hashes is { Count: > 0 })
            {
                foreach (HashResult hash in data.Hashes)
                {
                    string value = hash.Supported && !string.IsNullOrWhiteSpace(hash.Hex)
                        ? hash.Hex
                        : strings.SummaryHashUnsupported(hash.Error ?? "Unsupported");
                    Console.WriteLine($"{hash.Algorithm}: {value}");
                }
            }

            Console.WriteLine(strings.ReportAbsoluteFilePath(data.FullFilePath));
            Console.WriteLine(strings.ReportAbsoluteFolderPath(data.FullFolderPath));
            if (!string.IsNullOrWhiteSpace(data.LogFilePath))
            {
                Console.WriteLine($"{strings.SummaryLabelLogPath}: {data.LogFilePath}");
            }

            string workerMode = settings.WorkerSummaryMode?.Trim().ToLowerInvariant() ?? "ask";
            if (workerMode != "never" && data.Workers is { Count: > 0 })
            {
                Console.WriteLine();
                Console.WriteLine(strings.WorkerSummaryTitle);
                foreach (WorkerStatistics w in data.Workers)
                {
                    if (!w.DidWork)
                    {
                        Console.WriteLine($"  #{w.WorkerId:00}  {strings.WorkerIdleText}");
                    }
                    else
                    {
                        Console.WriteLine($"  #{w.WorkerId:00}  {w.SharePercentage,5:F1}%  {w.FormattedDownloadedSize,10}  {strings.WorkerChunksLabel}: {w.CompletedChunks}  {strings.WorkerStealsLabel}: {w.StolenTaskCount}  {strings.WorkerDurationLabel}: {w.ActiveDuration:hh\\:mm\\:ss}");
                    }
                }
            }

            List<DiagnosticEvent> issues = data.Diagnostics?
                .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                .ToList() ?? [];
            if (issues.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine(strings.SummarySectionDiagnostics);
                foreach (DiagnosticEvent diag in issues)
                {
                    string badge = diag.Severity == DiagnosticSeverity.Error ? "[ERR]" : "[WRN]";
                    Console.WriteLine($"  {diag.Time.ToLocalTime():HH:mm:ss} {badge} {strings.FormatDiagnosticMessage(diag)}");
                }
            }

            Console.WriteLine(strings.ReportFooter);
        }

        private static string FormatDuration(TimeSpan elapsed)
        {
            return $"{elapsed:hh\\:mm\\:ss\\.fff}";
        }

        private static bool FileExistsSafe(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static bool DirectoryExistsSafe(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return Directory.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static void GetWindowSize(out int width, out int height)
        {
            try
            {
                width = Math.Max(40, Console.WindowWidth);
                height = Math.Max(12, Console.WindowHeight);
            }
            catch
            {
                width = 120;
                height = 30;
            }
        }

        private static void ClearConsoleSafe()
        {
            AnsiWriter.ClearViewport();
        }

        private static void TryAddEvent(BlockingCollection<ScreenEvent> queue, ScreenEvent ev)
        {
            try
            {
                if (!queue.IsAddingCompleted)
                {
                    queue.Add(ev);
                }
            }
            catch
            {
                // Ignore events arriving during disposal.
            }
        }
    }
}
