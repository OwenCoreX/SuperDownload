using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Services;

public class Program
{
    public static async Task Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        // Load or generate ./Configurations/settings.superdownload.jsonc on startup.
        // 启动时读取或生成 ./Configurations/settings.superdownload.jsonc 配置文件。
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
        // 当命令行直接传入 URL 参数时，执行单次下载任务。
        if (args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
        {
            await RunNewDownloadAsync(args[0].Trim(), configResult.Settings, strings);
            return;
        }

        // Interactive Download Center loop.
        // 无参数启动时进入交互式主循环。
        string? statusNotice = null;
        while (true)
        {
            configResult = ConsoleSettingsManager.LoadOrCreate();
            strings = ConsoleStrings.FromLanguage(configResult.Settings.Language);
            string saveDirectory = SaveDirectoryResolver.Resolve(configResult.Settings.SaveDirectory);

            IReadOnlyList<IncompleteDownloadInfo> incompleteTasks =
                DownloadCheckpointManager.ScanIncompleteTasks(saveDirectory);

            RenderDownloadCenter(saveDirectory, incompleteTasks, strings);

            if (!string.IsNullOrWhiteSpace(statusNotice))
            {
                var prevFg = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.DarkCyan;
                Console.WriteLine(statusNotice);
                Console.ForegroundColor = prevFg;
                Console.WriteLine();
                statusNotice = null;
            }

            Console.WriteLine(incompleteTasks.Count > 0
                ? strings.DownloadCenterPromptWithResumable
                : strings.DownloadCenterPrompt);

            var taskBar = new DownloadCenterTaskBar(
                new HtopTaskBarItem("F2", strings.TaskBarOpenSettingsLabel, DownloadCenterAction.OpenSettings),
                new HtopTaskBarItem("F3", strings.TaskBarOpenSaveDirLabel, DownloadCenterAction.OpenSaveDirectory),
                new HtopTaskBarItem("Ctrl+Q", strings.TaskBarQuitLabel, DownloadCenterAction.Quit));

            WriteUbuntuTaskPrompt(taskBar.IsVtEnabled);

            DownloadCenterPromptResult promptResult = taskBar.ReadPrompt();
            if (promptResult.Action == DownloadCenterAction.Quit)
            {
                break;
            }

            if (promptResult.Action == DownloadCenterAction.OpenSettings)
            {
                statusNotice = TryOpenSettingsFile(configResult.FilePath, strings);
                ClearConsoleSafe();
                continue;
            }

            if (promptResult.Action == DownloadCenterAction.OpenSaveDirectory)
            {
                statusNotice = TryOpenSaveDirectory(saveDirectory, strings);
                ClearConsoleSafe();
                continue;
            }

            string? rawInput = promptResult.InputText;
            if (rawInput == null)
            {
                // EOF on redirected stdin.
                // 标准输入流结束时正常退出。
                break;
            }

            string input = rawInput.Trim();
            if (string.IsNullOrEmpty(input))
            {
                Console.WriteLine(strings.EmptyTaskNotice);
                WaitEnterAndClear(strings);
                continue;
            }

            if (input.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("quit", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (IsValidHttpUrl(input))
            {
                await RunNewDownloadAsync(input, configResult.Settings, strings);
                WaitEnterAndClear(strings);
                continue;
            }

            if (input.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                await RunBatchResumeAsync(incompleteTasks, configResult.Settings, strings);
                WaitEnterAndClear(strings);
                continue;
            }

            if (TryParseTaskIndices(input, out List<int> indices))
            {
                var selected = new List<IncompleteDownloadInfo>();
                foreach (int idx in indices)
                {
                    if (idx < 1 || idx > incompleteTasks.Count)
                    {
                        Console.WriteLine(strings.InvalidTaskIndexNotice(idx));
                        continue;
                    }

                    selected.Add(incompleteTasks[idx - 1]);
                }

                if (selected.Count > 0)
                {
                    await RunBatchResumeAsync(selected, configResult.Settings, strings);
                }
                else
                {
                    Console.WriteLine(strings.NoValidResumableTasksNotice);
                }

                WaitEnterAndClear(strings);
                continue;
            }

            Console.WriteLine(strings.InvalidTaskInputNotice);
            WaitEnterAndClear(strings);
        }
    }

    private static readonly string[] AsciiBannerLines =
    [
        @"   _____                       ____                      __                __",
        @"  / ___/__  ______  ___  _____/ __ \____ _      ______  / /___  ____ _____/ /",
        @"  \__ \/ / / / __ \/ _ \/ ___/ / / / __ \ | /| / / __ \/ / __ \/ __ `/ __  / ",
        @" ___/ / /_/ / /_/ /  __/ /  / /_/ / /_/ / |/ |/ / / / / / /_/ / /_/ / /_/ /  ",
        @"/____/\__,_/ .___/\___/_/  /_____/\____/|__/|__/_/ /_/_/\____/\__,_/\__,_/   ",
        @"          /_/                                                                "
    ];

    private static void RenderDownloadCenter(
        string saveDirectory,
        IReadOnlyList<IncompleteDownloadInfo> incompleteTasks,
        ConsoleStrings strings)
    {
        var origFg = Console.ForegroundColor;
        WriteGradientAsciiBanner();
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"{strings.DownloadCenterSaveDirLabel}: {saveDirectory}");
        Console.WriteLine();

        if (incompleteTasks.Count > 0)
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine(strings.DownloadCenterIncompleteHeader);

            for (int i = 0; i < incompleteTasks.Count; i++)
            {
                IncompleteDownloadInfo item = incompleteTasks[i];
                string downloaded = FileHelper.ToReadableFileSize(item.DownloadedBytes);
                string total = item.TotalBytes > 0 ? FileHelper.ToReadableFileSize(item.TotalBytes) : strings.UnknownSize;
                string updatedLocal = item.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write($"  [{i + 1}] ");

                Console.ForegroundColor = item.IsIntegrityValid ? ConsoleColor.White : ConsoleColor.Red;
                Console.Write(item.FileName);

                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write(" | ");

                if (item.IsIntegrityValid)
                {
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.Write($"{item.ProgressPercentage,6:F2}%");
                    Console.ForegroundColor = ConsoleColor.Gray;
                    Console.Write($" ({downloaded} / {total})");
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.WriteLine($" | {updatedLocal}");
                }
                else
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"{strings.DownloadCenterTamperedTag} {item.ValidationError}");
                }
            }

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("====================================================================");
        }

        Console.ForegroundColor = origFg;
    }

    private static void WriteGradientAsciiBanner()
    {
        if (Console.IsOutputRedirected)
        {
            foreach (string line in AsciiBannerLines)
            {
                Console.WriteLine(line);
            }
            return;
        }

        bool vtEnabled = DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();
        int maxCols = Math.Max(1, Console.WindowWidth - 1);
        int totalCols = AsciiBannerLines.Max(l => l.Length);

        if (vtEnabled)
        {
            var sb = new StringBuilder(totalCols * 24);
            foreach (string line in AsciiBannerLines)
            {
                sb.Clear();
                int len = Math.Min(line.Length, maxCols);
                for (int x = 0; x < len; x++)
                {
                    char ch = line[x];
                    if (ch == ' ')
                    {
                        sb.Append(' ');
                        continue;
                    }

                    double t = totalCols > 1 ? (double)x / (totalCols - 1) : 0.0;
                    (byte r, byte g, byte b) = InterpolateGreenToBlue(t);
                    sb.Append($"\x1b[38;2;{r};{g};{b}m{ch}");
                }

                sb.Append("\x1b[0m");
                Console.WriteLine(sb.ToString());
            }
            return;
        }

        var origFg = Console.ForegroundColor;
        foreach (string line in AsciiBannerLines)
        {
            int len = Math.Min(line.Length, maxCols);
            for (int x = 0; x < len; x++)
            {
                double t = totalCols > 1 ? (double)x / (totalCols - 1) : 0.0;
                Console.ForegroundColor = t < 0.35
                    ? ConsoleColor.Green
                    : t < 0.70
                        ? ConsoleColor.Cyan
                        : ConsoleColor.Blue;
                Console.Write(line[x]);
            }
            Console.WriteLine();
        }
        Console.ForegroundColor = origFg;
    }

    private static (byte R, byte G, byte B) InterpolateGreenToBlue(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        // Smooth 3-stop gradient: Emerald Green (#00E676) -> Bright Cyan (#00D4FF) -> Royal Blue (#3B82F6).
        // 平滑三段渐变：翠绿 (#00E676) -> 亮青 (#00D4FF) -> 亮蓝 (#3B82F6)。
        if (t <= 0.5)
        {
            double u = t * 2.0;
            byte r = 0;
            byte g = (byte)Math.Round(230 + (212 - 230) * u);
            byte b = (byte)Math.Round(118 + (255 - 118) * u);
            return (r, g, b);
        }
        else
        {
            double u = (t - 0.5) * 2.0;
            byte r = (byte)Math.Round(0 + (59 - 0) * u);
            byte g = (byte)Math.Round(212 + (130 - 212) * u);
            byte b = (byte)Math.Round(255 + (246 - 255) * u);
            return (r, g, b);
        }
    }

    private static void WriteUbuntuTaskPrompt(bool vtEnabled)
    {
        if (Console.IsOutputRedirected)
        {
            Console.Write("new-task@super-download:~$ ");
            return;
        }

        if (vtEnabled)
        {
            // Exact Ubuntu bash PS1 ANSI codes: \033[01;32m (bold green) and \033[01;34m (bold blue),
            // so it matches the terminal's native Ubuntu color palette identically.
            // 使用与 Ubuntu bash PS1 一致的 ANSI 颜色码，完美匹配终端原生 Ubuntu 配色。
            Console.Write("\x1b[01;32mnew-task@super-download\x1b[00m:\x1b[01;34m~\x1b[00m$ ");
            return;
        }

        var origFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("new-task@super-download");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write(":");
        Console.ForegroundColor = ConsoleColor.Blue;
        Console.Write("~");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write("$ ");
        Console.ForegroundColor = origFg;
    }

    private static string TryOpenSaveDirectory(string saveDirectory, ConsoleStrings strings)
    {
        try
        {
            string fullPath = Path.GetFullPath(saveDirectory);
            Directory.CreateDirectory(fullPath);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
                return strings.SaveDirOpenedNotice(fullPath);
            }
            catch when (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{fullPath}\"",
                    UseShellExecute = true
                });
                return strings.SaveDirOpenedNotice(fullPath);
            }
        }
        catch (Exception ex)
        {
            return strings.SaveDirOpenFailedNotice(saveDirectory, ex.Message);
        }
    }

    private static string TryOpenSettingsFile(string filePath, ConsoleStrings strings)
    {
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
                return strings.SettingsFileOpenedNotice(fullPath);
            }
            catch when (OperatingSystem.IsWindows())
            {
                // Fallback to Notepad if .jsonc has no registered default file association on Windows.
                // 若 Windows 未注册 .jsonc 默认关联程序，则回退使用记事本打开。
                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = $"\"{fullPath}\"",
                    UseShellExecute = true
                });
                return strings.SettingsFileOpenedNotice(fullPath);
            }
        }
        catch (Exception ex)
        {
            return strings.SettingsFileOpenFailedNotice(filePath, ex.Message);
        }
    }

    private static void ClearConsoleSafe()
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        try
        {
            Console.ResetColor();
            Console.Clear();
        }
        catch
        {
            // Ignore clear failures on non-interactive terminals.
            // 忽略非交互式终端的清屏异常。
        }
    }

    private static async Task RunBatchResumeAsync(
        IReadOnlyList<IncompleteDownloadInfo> tasksToResume,
        ConsoleAppSettings settings,
        ConsoleStrings strings)
    {
        int executed = 0;
        foreach (IncompleteDownloadInfo info in tasksToResume)
        {
            if (!info.IsIntegrityValid)
            {
                var prevFg = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine(strings.TamperedTaskSkippedNotice(info.FileName, info.ValidationError ?? "Invalid signature"));
                Console.ForegroundColor = prevFg;
                continue;
            }

            executed++;
            await RunResumedDownloadAsync(info, settings, strings);
        }

        if (executed == 0)
        {
            Console.WriteLine(strings.NoValidResumableTasksNotice);
        }
    }

    private static bool TryParseTaskIndices(string input, out List<int> indices)
    {
        indices = [];
        string[] parts = input.Split([',', '，', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var seen = new HashSet<int>();
        foreach (string part in parts)
        {
            if (!int.TryParse(part.Trim(), out int number))
            {
                indices.Clear();
                return false;
            }

            if (seen.Add(number))
            {
                indices.Add(number);
            }
        }

        return indices.Count > 0;
    }

    private static bool IsValidHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static void WaitEnterAndClear(ConsoleStrings strings)
    {
        Console.WriteLine();
        var prevFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(strings.PressEnterToContinue);
        Console.ForegroundColor = prevFg;

        if (!Console.IsInputRedirected)
        {
            Console.ReadLine();
            try
            {
                Console.ResetColor();
                Console.Clear();
            }
            catch
            {
                // Ignore clear failures on non-interactive terminals.
                // 忽略非交互式终端的清屏异常。
            }
        }
    }

    private static async Task RunNewDownloadAsync(
        string url,
        ConsoleAppSettings settings,
        ConsoleStrings strings)
    {
        string saveDirectory = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
        await RunDownloadSessionAsync(
            prepareTaskAsync: async (service, ct) =>
            {
                DownloadTask prepared = await service.PrepareTaskAsync(url, saveDirectory, cancellationToken: ct);
                string originalFileName = prepared.FileName;
                var (uniqueFileName, uniqueFullPath, wasRenamed) =
                    SaveDirectoryResolver.ResolveUniqueFilePath(saveDirectory, originalFileName);

                if (wasRenamed)
                {
                    prepared = CloneTaskWithDestination(prepared, uniqueFileName, uniqueFullPath);
                }

                return (prepared, wasRenamed ? originalFileName : null);
            },
            initialLogName: DeriveUrlLabel(url),
            saveDirectory: saveDirectory,
            settings: settings,
            strings: strings);
    }

    private static async Task RunResumedDownloadAsync(
        IncompleteDownloadInfo info,
        ConsoleAppSettings settings,
        ConsoleStrings strings)
    {
        string saveDirectory = Path.GetDirectoryName(info.DestinationPath)
            ?? SaveDirectoryResolver.Resolve(settings.SaveDirectory);

        await RunDownloadSessionAsync(
            prepareTaskAsync: async (service, ct) =>
            {
                DownloadTask restored = await service.PrepareResumeTaskAsync(info.CheckpointFilePath, ct);
                return (restored, null);
            },
            initialLogName: info.FileName,
            saveDirectory: saveDirectory,
            settings: settings,
            strings: strings);
    }

    private static async Task RunDownloadSessionAsync(
        Func<IDownloadService, CancellationToken, Task<(DownloadTask Task, string? RenamedFrom)>> prepareTaskAsync,
        string initialLogName,
        string saveDirectory,
        ConsoleAppSettings settings,
        ConsoleStrings strings)
    {
        var totalStopwatch = Stopwatch.StartNew();
        bool saveLogEnabled = !string.Equals(settings.SaveDownloadLog?.Trim(), "never", StringComparison.OrdinalIgnoreCase);

        using var fileLogger = DownloadFileLogger.Create(initialLogName, saveLogEnabled);
        using var ui = new ConsoleUILayout(strings.StatusBarFallbackTitle);
        using var loggerFactory = new ConsoleUiLoggerFactory(
            ui,
            coreMinLevel: LogLevel.Warning,
            appMinLevel: LogLevel.Information,
            fileLogger: fileLogger);

        ILogger appLogger = loggerFactory.CreateLogger("Download");
        ILogger stateLogger = loggerFactory.CreateLogger("State");
        ILogger stealLogger = loggerFactory.CreateLogger("WorkSteal");

        DownloadOption option = settings.ToDownloadOption();
        await using IDownloadService downloadService = new DownloadService(option, loggerFactory: loggerFactory);

        using var prepareCts = new CancellationTokenSource();
        DownloadTask? task = null;
        string? renamedFrom = null;

        try
        {
            (task, renamedFrom) = await prepareTaskAsync(downloadService, prepareCts.Token);
        }
        catch (Exception ex)
        {
            string detailedError = strings.FormatDetailedError(ex);
            appLogger.LogError(ex, "{Error}", detailedError);
            if (fileLogger.IsEnabled && !string.IsNullOrWhiteSpace(fileLogger.LogFilePath))
            {
                Console.WriteLine(strings.LogSavedNotice(fileLogger.LogFilePath));
            }
            return;
        }

        if (renamedFrom != null)
        {
            appLogger.LogWarning("{Notice}", strings.DuplicateFileRenamed(renamedFrom, task.FileName));
        }

        if (task.IsResumedTask)
        {
            string dl = FileHelper.ToReadableFileSize(task.DownloadBytes);
            string tot = task.TotalBytes > 0 ? FileHelper.ToReadableFileSize(task.TotalBytes) : strings.UnknownSize;
            appLogger.LogInformation("{Notice}", strings.ResumingTaskNotice(task.FileName, dl, tot, task.ProgressPercentage));
        }

        LogMetadataLine(ui, fileLogger, strings.LabelUrl, task.Url);
        LogMetadataLine(ui, fileLogger, strings.LabelFileName, task.FileName);
        LogMetadataLine(ui, fileLogger, strings.LabelInitialChunkCount, (task.Chunks?.Count ?? 0).ToString());
        LogMetadataLine(ui, fileLogger, strings.LabelFileSize, task.FileSize);
        LogMetadataLine(ui, fileLogger, strings.LabelDestinationPath, Path.GetFullPath(task.DestinationPath));
        LogMetadataLine(ui, fileLogger, strings.LabelProxyMode, settings.DescribeProxyMode(strings.IsZhCn));

        int step = 1;
        int stealCount = 0;
        double maxSpeedBps = 0.0;

        var transferStopwatch = new Stopwatch();
        long priorElapsedMs = task.AccumulatedElapsedMilliseconds;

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

        void SetDownloadingActionBar()
        {
            ui.SetActionBar(
                strings.ActionBarHintDownloading,
                new ConsoleActionButton(ConsoleUiAction.PauseResume, strings.ActionPauseButton, UseSkyBlue: false),
                new ConsoleActionButton(ConsoleUiAction.Cancel, strings.ActionCancelButton, UseSkyBlue: true));
        }

        void SetPausedActionBar()
        {
            ui.SetActionBar(
                strings.ActionBarHintPaused,
                new ConsoleActionButton(ConsoleUiAction.PauseResume, strings.ActionResumeButton, UseSkyBlue: true),
                new ConsoleActionButton(ConsoleUiAction.BackKeepCheckpoint, strings.ActionBackKeepButton, UseSkyBlue: false),
                new ConsoleActionButton(ConsoleUiAction.Cancel, strings.ActionCancelButton, UseSkyBlue: true));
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
                case DownloadState.Cancelled:
                    stateLogger.LogWarning("{Message}", message);
                    break;
                default:
                    stateLogger.LogInformation("{Message}", message);
                    break;
            }

            if (stateEvent.NewState == DownloadState.Paused)
            {
                transferStopwatch.Stop();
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
            if (report.DownloadedBytes > 0 && !transferStopwatch.IsRunning && downloadService.State == DownloadState.Downloading)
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

            string etaStr = report.EstimatedRemainingTime.HasValue
                ? report.EstimatedRemainingTime.Value.ToString(@"mm\:ss")
                : "--:--";

            TimeSpan totalTransferElapsed = TimeSpan.FromMilliseconds(priorElapsedMs) + transferStopwatch.Elapsed;
            string elapsedStr = totalTransferElapsed.TotalHours >= 1
                ? totalTransferElapsed.ToString(@"hh\:mm\:ss")
                : totalTransferElapsed.ToString(@"mm\:ss");

            int currentStep = step++;

            // Fixed-width columns (11 for sizes, 28 for speed+bandwidth) prevent horizontal layout jitter.
            // 固定列宽（大小 11 字符、速度+带宽 28 字符）彻底杜绝速度变化引起的后续文字错位。
            string plainProgress =
                $"[#{currentStep,03}] [{filledBar}{emptyBar}] {report.ProgressPercentage,6:F2}% | {downloadedStr,11} / {totalStr,-11} | {strings.ProgressSpeedLabel}: {speedStr,28} | {strings.ProgressElapsedLabel}: {elapsedStr} | {strings.ProgressEtaLabel}: {etaStr}";
            fileLogger.Write(LogLevel.Information, "Progress", plainProgress);

            ui.WriteColoredSegments(
                ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                ("[INF] ", ConsoleColor.Green),
                ("[Progress] ", ConsoleColor.DarkCyan),
                ($"[#{currentStep,03}] ", ConsoleColor.DarkGray),
                ("[", ConsoleColor.DarkGray),
                (filledBar, ConsoleColor.Green),
                (emptyBar, ConsoleColor.DarkGray),
                ("] ", ConsoleColor.DarkGray),
                ($"{report.ProgressPercentage,6:F2}%", ConsoleColor.Cyan),
                (" | ", ConsoleColor.DarkGray),
                ($"{downloadedStr,11} / {totalStr,-11}", ConsoleColor.White),
                ($" | {strings.ProgressSpeedLabel}: ", ConsoleColor.DarkGray),
                ($"{speedStr,28}", ConsoleColor.Yellow),
                ($" | {strings.ProgressElapsedLabel}: ", ConsoleColor.DarkGray),
                (elapsedStr, ConsoleColor.DarkCyan),
                ($" | {strings.ProgressEtaLabel}: ", ConsoleColor.DarkGray),
                (etaStr, ConsoleColor.DarkCyan));

            RefreshStatusBar();
        };

        TaskCompletionSource<ConsoleUiAction>? pausedWaiter = null;
        int actionBusyFlag = 0;
        bool exitAfterPause = false;

        void HandleUiAction(ConsoleUiAction action)
        {
            DownloadState curState = downloadService.State;

            if (curState == DownloadState.Paused)
            {
                Volatile.Read(ref pausedWaiter)?.TrySetResult(action);
                return;
            }

            if (curState != DownloadState.Downloading && curState != DownloadState.Preparing)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref actionBusyFlag, 1, 0) != 0)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    if (action == ConsoleUiAction.PauseResume)
                    {
                        await downloadService.PauseAsync();
                    }
                    else if (action == ConsoleUiAction.Cancel)
                    {
                        await downloadService.CancelAsync(deletePartialFiles: true);
                    }
                }
                catch
                {
                    // Errors are surfaced via state events and exception handlers.
                    // 异常通过状态事件与主异常处理器统一输出。
                }
                finally
                {
                    Interlocked.Exchange(ref actionBusyFlag, 0);
                }
            });
        }

        ConsoleCancelEventHandler cancelKeyHandler = (s, e) =>
        {
            e.Cancel = true;
            exitAfterPause = true;

            if (downloadService.State == DownloadState.Paused)
            {
                Volatile.Read(ref pausedWaiter)?.TrySetResult(ConsoleUiAction.BackKeepCheckpoint);
            }
            else
            {
                HandleUiAction(ConsoleUiAction.PauseResume);
            }
        };

        Console.CancelKeyPress += cancelKeyHandler;

        bool downloadSuccess = false;
        using var statusTimerCts = new CancellationTokenSource();

        ui.Start();
        SetDownloadingActionBar();
        RefreshStatusBar();

        // Keep the bottom two-row footer responsive and handle terminal resize cleanly.
        // 持续刷新底部双行栏并实时响应窗口尺寸变化。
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
            using var inputMonitor = new ConsoleInputMonitor(ui, HandleUiAction);
            bool isFirstAttempt = true;

            while (true)
            {
                SetDownloadingActionBar();
                RefreshStatusBar();

                if (isFirstAttempt)
                {
                    isFirstAttempt = false;
                    await downloadService.StartAsync(task);
                }
                else
                {
                    await downloadService.ResumeAsync();
                }

                if (task.State == DownloadState.Completed)
                {
                    downloadSuccess = true;
                    break;
                }

                if (task.State == DownloadState.Cancelled || task.State == DownloadState.Failed)
                {
                    break;
                }

                if (task.State == DownloadState.Paused)
                {
                    if (exitAfterPause)
                    {
                        break;
                    }

                    SetPausedActionBar();
                    RefreshStatusBar();

                    var waiter = new TaskCompletionSource<ConsoleUiAction>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Volatile.Write(ref pausedWaiter, waiter);
                    ConsoleUiAction decision = await waiter.Task;
                    Volatile.Write(ref pausedWaiter, null);

                    if (decision == ConsoleUiAction.PauseResume)
                    {
                        continue;
                    }

                    if (decision == ConsoleUiAction.Cancel)
                    {
                        await downloadService.CancelAsync(deletePartialFiles: true);
                        break;
                    }

                    // BackKeepCheckpoint: return to Download Center while preserving *.superdownload.downloading and .json.
                    // 挂起返回：保留 *.superdownload.downloading 与断点 JSON 文件并返回下载中心。
                    break;
                }

                break;
            }
        }
        catch (Exception ex)
        {
            string detailedError = strings.FormatDetailedError(ex);
            appLogger.LogError(ex, "{Error}", detailedError);
        }
        finally
        {
            transferStopwatch.Stop();
            Console.CancelKeyPress -= cancelKeyHandler;
            await statusTimerCts.CancelAsync();
            await statusBarLoop;
            ui.Stop();
        }

        if (task.State == DownloadState.Paused)
        {
            string msg = strings.PausedKeptNotice(Path.GetFullPath(task.CheckpointFilePath));
            fileLogger.Write(LogLevel.Warning, "Download", msg);
            Console.WriteLine($"\n{msg}");
        }
        else if (task.State == DownloadState.Cancelled)
        {
            fileLogger.Write(LogLevel.Warning, "Download", strings.DownloadCancelledNotice);
            Console.WriteLine($"\n{strings.DownloadCancelledNotice}");
        }
        else if (downloadSuccess && File.Exists(task.DestinationPath))
        {
            Console.WriteLine(strings.HashingNotice);
            var hashStopwatch = Stopwatch.StartNew();
            string sha256 = await downloadService.ComputeSha256Async(task.DestinationPath);
            hashStopwatch.Stop();

            totalStopwatch.Stop();

            TimeSpan totalTransferDuration = TimeSpan.FromMilliseconds(task.AccumulatedElapsedMilliseconds);
            if (totalTransferDuration <= TimeSpan.Zero)
            {
                totalTransferDuration = transferStopwatch.Elapsed;
            }

            double transferSeconds = totalTransferDuration.TotalSeconds;
            double avgSpeedBps = transferSeconds > 0
                ? (task.ContentLength ?? task.DownloadBytes) / transferSeconds
                : 0.0;

            string fullFilePath = Path.GetFullPath(task.DestinationPath);
            string fullFolderPath = Path.GetDirectoryName(fullFilePath) ?? saveDirectory;

            var reportLines = new[]
            {
                strings.ReportHeader,
                strings.ReportFileName(task.FileName),
                strings.ReportFileSize(FileHelper.ToReadableFileSize(task.ContentLength), task.ContentLength),
                strings.ReportMultiThread(task.UsedMultiThread),
                strings.ReportChunkCount(
                    task.Chunks?.Count ?? 0,
                    FileHelper.ToReadableFileSize(task.InitialChunkSize),
                    FileHelper.ToReadableFileSize(task.LastChunkSize),
                    stealCount),
                strings.ReportTransferDuration(totalTransferDuration),
                strings.ReportAverageSpeed(FileHelper.FormatSpeedWithBandwidth(avgSpeedBps)),
                strings.ReportPeakSpeed(FileHelper.FormatSpeedWithBandwidth(maxSpeedBps)),
                strings.ReportHashDuration(hashStopwatch.Elapsed),
                strings.ReportEndToEndTotal(totalStopwatch.Elapsed),
                strings.ReportSha256(sha256),
                strings.ReportAbsoluteFilePath(fullFilePath),
                strings.ReportAbsoluteFolderPath(fullFolderPath),
                strings.ReportFooter
            };

            foreach (string line in reportLines)
            {
                Console.WriteLine(line);
                fileLogger.Write(LogLevel.Information, "Report", line.TrimStart('\r', '\n'));
            }

            if (ShouldDisplayWorkerSummary(settings.WorkerSummaryMode, strings))
            {
                PrintWorkerSummary(ui, fileLogger, downloadService.GetWorkerStatistics(), task, strings);
            }
        }

        if (fileLogger.IsEnabled && !string.IsNullOrWhiteSpace(fileLogger.LogFilePath))
        {
            Console.WriteLine(strings.LogSavedNotice(fileLogger.LogFilePath));
        }
    }

    private static bool ShouldDisplayWorkerSummary(string? mode, ConsoleStrings strings)
    {
        string normalized = mode?.Trim().ToLowerInvariant() ?? "ask";
        if (normalized == "always")
        {
            return true;
        }

        if (normalized == "never")
        {
            return false;
        }

        if (Console.IsInputRedirected)
        {
            return false;
        }

        Console.WriteLine();
        Console.WriteLine(strings.PromptShowWorkerSummary);
        string? answer = Console.ReadLine()?.Trim();
        return string.Equals(answer, "Y", StringComparison.OrdinalIgnoreCase);
    }

    private static void LogMetadataLine(ConsoleUILayout ui, DownloadFileLogger fileLogger, string label, string value)
    {
        string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
        fileLogger.Write(LogLevel.Information, "Metadata", $"{label}: {value}");
        ui.WriteColoredSegments(
            ($"[{timeStamp}] ", ConsoleColor.DarkGray),
            ("[INF] ", ConsoleColor.Green),
            ("[Metadata] ", ConsoleColor.DarkCyan),
            ($"{label}: ", ConsoleColor.Gray),
            (value, ConsoleColor.White));
    }

    private static void PrintWorkerSummary(
        ConsoleUILayout ui,
        DownloadFileLogger fileLogger,
        IReadOnlyList<WorkerStatistics> workers,
        DownloadTask task,
        ConsoleStrings strings)
    {
        Console.WriteLine();
        string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string readableFileSize = FileHelper.ToReadableFileSize(task.ContentLength ?? task.DownloadBytes);

        fileLogger.Write(LogLevel.Information, "WorkerSummary", strings.WorkerSummaryTitle);
        ui.WriteColoredSegments(
            ($"[{timeStamp}] ", ConsoleColor.DarkGray),
            ("[INF] ", ConsoleColor.Green),
            ("[WorkerSummary] ", ConsoleColor.Cyan),
            (strings.WorkerSummaryTitle, ConsoleColor.Cyan));

        string fileLine = strings.WorkerSummaryFileLine(task.FileName, readableFileSize);
        fileLogger.Write(LogLevel.Information, "WorkerSummary", fileLine);
        ui.WriteColoredSegments(
            ($"[{timeStamp}] ", ConsoleColor.DarkGray),
            ("[INF] ", ConsoleColor.Green),
            ("[WorkerSummary] ", ConsoleColor.Cyan),
            (fileLine, ConsoleColor.White));

        const int barWidth = 16;
        foreach (WorkerStatistics worker in workers)
        {
            string workerTag = strings.WorkerLabel(worker.WorkerId);

            if (!worker.DidWork)
            {
                fileLogger.Write(LogLevel.Information, "Worker", $"{workerTag,-10} | {strings.WorkerIdleText}");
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

            string plainWorkerLine =
                $"{workerTag,-10} [{filledBar}{emptyBar}] {worker.SharePercentage,6:F2}% | {worker.FormattedDownloadedSize,11} | {strings.WorkerStealsLabel}: {stealsValue} | {strings.WorkerChunksLabel}: {worker.CompletedChunks,3} | {strings.WorkerDurationLabel}: {durationStr}";
            fileLogger.Write(LogLevel.Information, "Worker", plainWorkerLine);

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
                ($"{worker.FormattedDownloadedSize,11}", ConsoleColor.White),
                ($" | {strings.WorkerStealsLabel}: ", ConsoleColor.DarkGray),
                (stealsValue, stealColor),
                ($" | {strings.WorkerChunksLabel}: ", ConsoleColor.DarkGray),
                ($"{worker.CompletedChunks,3}", ConsoleColor.Cyan),
                ($" | {strings.WorkerDurationLabel}: ", ConsoleColor.DarkGray),
                (durationStr, ConsoleColor.DarkCyan));
        }
    }

    private static string DeriveUrlLabel(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            string segment = Path.GetFileName(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(segment))
            {
                return segment;
            }

            if (!string.IsNullOrWhiteSpace(uri.Host))
            {
                return uri.Host;
            }
        }

        return "download";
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
            LastChunkSize = source.LastChunkSize,
            UsedMultiThread = source.UsedMultiThread,
            IsResumedTask = source.IsResumedTask,
            AccumulatedElapsedMilliseconds = source.AccumulatedElapsedMilliseconds
        };
    }
}
