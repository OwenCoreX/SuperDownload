using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Services;

public class Program
{
    private enum SessionFlowOutcome
    {
        ReturnHome,
        RedownloadKeep,
        RedownloadOverwrite,
        QuitApp
    }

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

        // Direct CLI mode when a URL or curl command argument is provided (non-interactive).
        // 当命令行直接传入 URL 或 curl 命令参数时，以非交互模式执行单次下载任务。
        if (args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
        {
            string rawCliInput = args.Length == 1 ? args[0].Trim() : string.Join(' ', args).Trim();
            ParsedInputResult cliParsed = InputUrlParser.Parse(rawCliInput, strings.IsZhCn);
            if (cliParsed.IsValid)
            {
                if (!string.IsNullOrWhiteSpace(cliParsed.Notice))
                {
                    Console.WriteLine(cliParsed.Notice);
                }

                ConsoleAppSettings cliSettings = ApplyParsedInputOverrides(configResult.Settings, cliParsed);
                await RunNewDownloadFlowAsync(
                    cliParsed.PrimaryUrl,
                    cliSettings,
                    strings,
                    isInteractive: false,
                    initialMirrors: cliParsed.MirrorUrls);
            }
            else
            {
                await RunNewDownloadFlowAsync(args[0].Trim(), configResult.Settings, strings, isInteractive: false);
            }

            return;
        }

        bool isInteractive = !Console.IsInputRedirected && !Console.IsOutputRedirected;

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
                new HtopTaskBarItem("F3", strings.TaskBarEditSettingsLabel, DownloadCenterAction.EditSettings),
                new HtopTaskBarItem("F4", strings.TaskBarOpenSaveDirLabel, DownloadCenterAction.OpenSaveDirectory),
                new HtopTaskBarItem("F5", strings.TaskBarHistoryLabel, DownloadCenterAction.OpenHistory),
                new HtopTaskBarItem("Ctrl+V", strings.TaskBarPasteLabel, DownloadCenterAction.Paste),
                new HtopTaskBarItem("Ctrl+Q", strings.TaskBarQuitLabel, DownloadCenterAction.Quit),
                new HtopTaskBarItem("Alt+A", strings.TaskBarAboutLabel, DownloadCenterAction.OpenAbout));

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

            if (promptResult.Action == DownloadCenterAction.EditSettings)
            {
                SettingsEditorResult editorResult = SettingsEditorScreen.Show(
                    configResult.Settings,
                    configResult.FilePath,
                    strings);

                if (editorResult.Saved)
                {
                    ConsoleStrings updatedStrings = ConsoleStrings.FromLanguage(editorResult.UpdatedSettings.Language);
                    statusNotice = editorResult.RestartRecommended
                        ? updatedStrings.SettingsEditorSavedRestartNotice
                        : updatedStrings.SettingsEditorSavedHotReloadNotice;
                }

                ClearConsoleSafe();
                continue;
            }

            if (promptResult.Action == DownloadCenterAction.OpenSaveDirectory)
            {
                statusNotice = TryOpenSaveDirectory(saveDirectory, strings);
                ClearConsoleSafe();
                continue;
            }

            if (promptResult.Action == DownloadCenterAction.OpenHistory)
            {
                HistoryScreenResult historyResult = HistoryScreen.Show(strings);
                ClearConsoleSafe();
                if (historyResult.Action == HistoryAction.Redownload &&
                    historyResult.SelectedEntry != null &&
                    !string.IsNullOrWhiteSpace(historyResult.SelectedEntry.Url))
                {
                    SessionFlowOutcome outcome = await RunNewDownloadFlowAsync(
                        historyResult.SelectedEntry.Url,
                        configResult.Settings,
                        strings,
                        isInteractive,
                        initialMirrors: historyResult.SelectedEntry.MirrorUrls);
                    if (outcome == SessionFlowOutcome.QuitApp)
                    {
                        return;
                    }
                }

                continue;
            }

            if (promptResult.Action == DownloadCenterAction.OpenAbout)
            {
                AboutScreen.Show(saveDirectory, strings);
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
                WaitAnyKeyAndClear(strings);
                continue;
            }

            if (input.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("quit", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (input.Equals("about", StringComparison.OrdinalIgnoreCase))
            {
                AboutScreen.Show(saveDirectory, strings);
                ClearConsoleSafe();
                continue;
            }

            if (input.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                SessionFlowOutcome outcome = await RunBatchResumeAsync(incompleteTasks, configResult.Settings, strings, isInteractive);
                if (outcome == SessionFlowOutcome.QuitApp)
                {
                    return;
                }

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
                    SessionFlowOutcome outcome = await RunBatchResumeAsync(selected, configResult.Settings, strings, isInteractive);
                    if (outcome == SessionFlowOutcome.QuitApp)
                    {
                        return;
                    }
                }
                else
                {
                    Console.WriteLine(strings.NoValidResumableTasksNotice);
                    WaitAnyKeyAndClear(strings);
                }

                continue;
            }

            ParsedInputResult parsedInput = InputUrlParser.Parse(input, strings.IsZhCn);
            if (parsedInput.IsValid)
            {
                if (!string.IsNullOrWhiteSpace(parsedInput.Notice))
                {
                    var prevFg = Console.ForegroundColor;
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.WriteLine(parsedInput.Notice);
                    Console.ForegroundColor = prevFg;
                }

                ConsoleAppSettings taskSettings = ApplyParsedInputOverrides(configResult.Settings, parsedInput);
                SessionFlowOutcome outcome = await RunNewDownloadFlowAsync(
                    parsedInput.PrimaryUrl,
                    taskSettings,
                    strings,
                    isInteractive,
                    initialMirrors: parsedInput.MirrorUrls);
                if (outcome == SessionFlowOutcome.QuitApp)
                {
                    return;
                }

                continue;
            }

            Console.WriteLine(strings.InvalidTaskInputNotice);
            WaitAnyKeyAndClear(strings);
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
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(saveDirectory);
        }
        catch (Exception ex)
        {
            return strings.SaveDirOpenFailedNotice(saveDirectory, ex.Message);
        }

        return ShellLauncher.OpenFolder(fullPath, createIfMissing: true, out string? error)
            ? strings.SaveDirOpenedNotice(fullPath)
            : strings.SaveDirOpenFailedNotice(saveDirectory, error ?? "Unknown error");
    }

    private static string TryOpenSettingsFile(string filePath, ConsoleStrings strings)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (Exception ex)
        {
            return strings.SettingsFileOpenFailedNotice(filePath, ex.Message);
        }

        return ShellLauncher.OpenFile(fullPath, fallbackToNotepadOnWindows: true, out string? error)
            ? strings.SettingsFileOpenedNotice(fullPath)
            : strings.SettingsFileOpenFailedNotice(filePath, error ?? "Unknown error");
    }

    private static void TryOpenFile(string filePath)
    {
        ShellLauncher.OpenFile(filePath, fallbackToNotepadOnWindows: false, out _);
    }

    private static void TryOpenFolderAndSelectFile(string fullFilePath, string fullFolderPath)
    {
        ShellLauncher.OpenFolderAndSelectFile(fullFilePath, fullFolderPath);
    }

    private static void TryOpenLogFile(string? logFilePath)
    {
        ShellLauncher.OpenFile(logFilePath, fallbackToNotepadOnWindows: true, out _);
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
        }
    }

    private static async Task<SessionFlowOutcome> RunBatchResumeAsync(
        IReadOnlyList<IncompleteDownloadInfo> tasksToResume,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive)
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
            SessionFlowOutcome outcome = await RunResumedDownloadFlowAsync(info, settings, strings, isInteractive);
            if (outcome == SessionFlowOutcome.QuitApp)
            {
                return SessionFlowOutcome.QuitApp;
            }
        }

        if (executed == 0)
        {
            Console.WriteLine(strings.NoValidResumableTasksNotice);
            if (isInteractive)
            {
                WaitAnyKeyAndClear(strings);
            }
        }

        return SessionFlowOutcome.ReturnHome;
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

    private static void WaitAnyKeyAndClear(ConsoleStrings strings)
    {
        Console.WriteLine();
        var prevFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(strings.PressAnyKeyToContinue);
        Console.ForegroundColor = prevFg;

        if (!Console.IsInputRedirected)
        {
            try
            {
                Console.ReadKey(intercept: true);
            }
            catch
            {
                Console.ReadLine();
            }

            ClearConsoleSafe();
        }
    }

    private static async Task<SessionFlowOutcome> RunNewDownloadFlowAsync(
        string initialUrl,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive,
        IReadOnlyList<string>? initialMirrors = null)
    {
        string saveDirectory = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
        string? pendingUrl = initialUrl;
        bool overwriteExisting = false;

        while (!string.IsNullOrWhiteSpace(pendingUrl))
        {
            string currentUrl = pendingUrl;
            pendingUrl = null;

            HttpHeadRequestItem? probe = null;
            string? confirmedFileName = null;
            ConsoleAppSettings effectiveSettings = settings;
            List<string> activeMirrors = initialMirrors != null ? [.. initialMirrors] : [];
            List<string> compatibleMirrors = [];
            ExpectedHashInfo? manualExpectedHash = null;
            ExpectedHashInfo? activeExpectedHash = null;

            if (isInteractive)
            {
                // Probe -> ConfirmScreen loop with Retry support.
                // 探测 -> 确认界面循环（支持重试）。
                while (true)
                {
                    ClearConsoleSafe();
                    WriteProbingNotice(currentUrl, strings);

                    probe = await ProbeUrlAsync(currentUrl, effectiveSettings);
                    compatibleMirrors = [];
                    if (probe.IsSuccess && activeMirrors.Count > 0)
                    {
                        compatibleMirrors = await ProbeCompatibleMirrorsAsync(activeMirrors, probe, effectiveSettings);
                    }

                    activeExpectedHash = manualExpectedHash ?? probe.DetectedExpectedHash;
                    int estimatedChunks = EstimateChunkCount(probe, effectiveSettings);
                    string initialFileName = !string.IsNullOrWhiteSpace(probe.FileName)
                        ? probe.FileName
                        : DeriveUrlLabel(currentUrl);

                    ConfirmResult confirmResult = ConfirmScreen.Show(
                        probe: probe,
                        saveDirectory: saveDirectory,
                        initialFileName: initialFileName,
                        settings: effectiveSettings,
                        strings: strings,
                        readOnlyFileName: false,
                        resumeProgressPercent: null,
                        estimatedChunkCount: estimatedChunks,
                        initialMirrors: activeMirrors,
                        compatibleMirrorCount: compatibleMirrors.Count,
                        initialExpectedHash: activeExpectedHash);

                    if (confirmResult.Action == ConfirmAction.Cancel)
                    {
                        ClearConsoleSafe();
                        return SessionFlowOutcome.ReturnHome;
                    }

                    effectiveSettings = ApplyConfirmOverrides(effectiveSettings, confirmResult);

                    if (confirmResult.MirrorUrlsOverride != null)
                    {
                        activeMirrors = [.. confirmResult.MirrorUrlsOverride];
                    }

                    if (confirmResult.ExpectedHashOverride != null)
                    {
                        manualExpectedHash = confirmResult.ExpectedHashOverride;
                        activeExpectedHash = manualExpectedHash;
                    }

                    if (confirmResult.Action == ConfirmAction.Retry)
                    {
                        continue;
                    }

                    confirmedFileName = confirmResult.FileName;
                    break;
                }
            }

            bool skipUniqueRename = overwriteExisting;
            overwriteExisting = false;

            SessionFlowOutcome outcome = await RunDownloadSessionAsync(
                prepareTaskAsync: async (service, ct) =>
                {
                    HttpHeadRequestItem effectiveProbe = probe ?? await service.ProbeAsync(currentUrl, ct);
                    if (!isInteractive && activeMirrors.Count > 0 && effectiveProbe.IsSuccess)
                    {
                        IReadOnlyList<MirrorProbeResult> mirrorResults = await service.ProbeMirrorsAsync(activeMirrors, effectiveProbe, ct);
                        compatibleMirrors = mirrorResults
                            .Where(r => r.IsCompatible)
                            .OrderBy(r => r.LatencyMs ?? double.MaxValue)
                            .Select(r => r.Url)
                            .ToList();
                    }

                    DownloadTask prepared = await service.PrepareTaskAsync(
                        effectiveProbe,
                        saveDirectory,
                        customFileName: confirmedFileName,
                        cancellationToken: ct);

                    if (compatibleMirrors.Count > 0)
                    {
                        foreach (string mirrorUrl in compatibleMirrors)
                        {
                            if (!prepared.MirrorUrls.Contains(mirrorUrl, StringComparer.Ordinal))
                            {
                                prepared.MirrorUrls.Add(mirrorUrl);
                            }
                        }
                    }

                    ExpectedHashInfo? finalExpectedHash = activeExpectedHash ?? effectiveProbe.DetectedExpectedHash ?? prepared.ExpectedHash;
                    if (finalExpectedHash != null)
                    {
                        prepared.ExpectedHash = finalExpectedHash;
                    }

                    string? renamedFrom = null;
                    if (!skipUniqueRename)
                    {
                        string originalFileName = prepared.FileName;
                        var (uniqueFileName, uniqueFullPath, wasRenamed) =
                            SaveDirectoryResolver.ResolveUniqueFilePath(saveDirectory, originalFileName);

                        if (wasRenamed)
                        {
                            prepared = CloneTaskWithDestination(prepared, uniqueFileName, uniqueFullPath);
                            renamedFrom = originalFileName;
                        }
                    }

                    return (prepared, renamedFrom, effectiveProbe);
                },
                initialLogName: confirmedFileName ?? DeriveUrlLabel(currentUrl),
                saveDirectory: saveDirectory,
                settings: effectiveSettings,
                strings: strings,
                isInteractive: isInteractive);

            if (outcome == SessionFlowOutcome.RedownloadKeep)
            {
                pendingUrl = currentUrl;
                overwriteExisting = false;
                continue;
            }

            if (outcome == SessionFlowOutcome.RedownloadOverwrite)
            {
                pendingUrl = currentUrl;
                overwriteExisting = true;
                continue;
            }

            return outcome;
        }

        return SessionFlowOutcome.ReturnHome;
    }

    private static async Task<SessionFlowOutcome> RunResumedDownloadFlowAsync(
        IncompleteDownloadInfo info,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive)
    {
        string saveDirectory = Path.GetDirectoryName(info.DestinationPath)
            ?? SaveDirectoryResolver.Resolve(settings.SaveDirectory);

        ConsoleAppSettings effectiveSettings = settings;
        List<string> activeMirrors = [];
        List<string> compatibleMirrors = [];
        ExpectedHashInfo? manualExpectedHash = null;
        ExpectedHashInfo? activeExpectedHash = info.ExpectedHash;

        if (isInteractive)
        {
            while (true)
            {
                ClearConsoleSafe();
                WriteProbingNotice(info.Url, strings);

                HttpHeadRequestItem liveProbe = await ProbeUrlAsync(info.Url, effectiveSettings);
                HttpHeadRequestItem resumeProbe = BuildResumeConfirmProbe(info, liveProbe);

                if (resumeProbe.IsSuccess && activeMirrors.Count > 0)
                {
                    compatibleMirrors = await ProbeCompatibleMirrorsAsync(activeMirrors, resumeProbe, effectiveSettings);
                }
                else
                {
                    compatibleMirrors = [];
                }

                activeExpectedHash = manualExpectedHash ?? info.ExpectedHash ?? resumeProbe.DetectedExpectedHash;
                int estimatedChunks = info.ChunkCount > 0
                    ? info.ChunkCount
                    : EstimateChunkCount(resumeProbe, effectiveSettings);

                ConfirmResult confirm = ConfirmScreen.Show(
                    probe: resumeProbe,
                    saveDirectory: saveDirectory,
                    initialFileName: info.FileName,
                    settings: effectiveSettings,
                    strings: strings,
                    readOnlyFileName: true,
                    resumeProgressPercent: info.ProgressPercentage,
                    estimatedChunkCount: estimatedChunks,
                    initialMirrors: activeMirrors,
                    compatibleMirrorCount: compatibleMirrors.Count,
                    initialExpectedHash: activeExpectedHash);

                if (confirm.Action == ConfirmAction.Cancel)
                {
                    ClearConsoleSafe();
                    return SessionFlowOutcome.ReturnHome;
                }

                effectiveSettings = ApplyConfirmOverrides(effectiveSettings, confirm);

                if (confirm.MirrorUrlsOverride != null)
                {
                    activeMirrors = [.. confirm.MirrorUrlsOverride];
                }

                if (confirm.ExpectedHashOverride != null)
                {
                    manualExpectedHash = confirm.ExpectedHashOverride;
                    activeExpectedHash = manualExpectedHash;
                    try
                    {
                        DownloadCheckpointManager.UpdateExpectedHash(info.CheckpointFilePath, manualExpectedHash);
                    }
                    catch
                    {
                        // Best-effort immediate persistence; PrepareResumeTaskAsync will validate the checkpoint on start.
                    }
                }

                if (confirm.Action == ConfirmAction.Retry)
                {
                    continue;
                }

                break;
            }
        }

        SessionFlowOutcome outcome = await RunDownloadSessionAsync(
            prepareTaskAsync: async (service, ct) =>
            {
                DownloadTask restored = await service.PrepareResumeTaskAsync(info.CheckpointFilePath, ct);

                if (compatibleMirrors.Count > 0)
                {
                    foreach (string mirrorUrl in compatibleMirrors)
                    {
                        if (!restored.MirrorUrls.Contains(mirrorUrl, StringComparer.Ordinal))
                        {
                            restored.MirrorUrls.Add(mirrorUrl);
                        }
                    }
                }

                ExpectedHashInfo? finalExpectedHash = activeExpectedHash ?? restored.ExpectedHash;
                if (finalExpectedHash != null)
                {
                    restored.ExpectedHash = finalExpectedHash;
                }

                return (restored, null, null);
            },
            initialLogName: info.FileName,
            saveDirectory: saveDirectory,
            settings: effectiveSettings,
            strings: strings,
            isInteractive: isInteractive);

        if (outcome == SessionFlowOutcome.RedownloadKeep)
        {
            return await RunNewDownloadFlowAsync(info.Url, settings, strings, isInteractive);
        }

        if (outcome == SessionFlowOutcome.RedownloadOverwrite)
        {
            return await RunNewDownloadFlowAsync(info.Url, settings, strings, isInteractive);
        }

        return outcome;
    }

    private static HttpHeadRequestItem BuildResumeConfirmProbe(
        IncompleteDownloadInfo info,
        HttpHeadRequestItem liveProbe)
    {
        DateTimeOffset? fallbackLastModified = info.LastModifiedUtc.HasValue && info.LastModifiedUtc.Value != default
            ? new DateTimeOffset(DateTime.SpecifyKind(info.LastModifiedUtc.Value, DateTimeKind.Utc))
            : null;

        if (!liveProbe.IsSuccess)
        {
            return new HttpHeadRequestItem
            {
                Url = info.Url,
                FinalUrl = info.Url,
                FileName = info.FileName,
                MimeType = !string.IsNullOrWhiteSpace(info.MimeType) ? info.MimeType : null,
                ETag = !string.IsNullOrWhiteSpace(info.Etag) ? info.Etag : null,
                LastModified = fallbackLastModified,
                ContentLength = info.TotalBytes > 0 ? info.TotalBytes : null,
                SupportsRange = info.SupportsRange,
                DetectedExpectedHash = info.ExpectedHash,
                IsDownloadable = true,
                IsSuccess = true,
                HttpStatusCode = liveProbe.HttpStatusCode,
                ErrorMessage = liveProbe.ErrorMessage
            };
        }

        return new HttpHeadRequestItem
        {
            Url = !string.IsNullOrWhiteSpace(liveProbe.Url) ? liveProbe.Url : info.Url,
            FinalUrl = !string.IsNullOrWhiteSpace(liveProbe.FinalUrl) ? liveProbe.FinalUrl : info.Url,
            IsDownloadable = liveProbe.IsDownloadable,
            MimeType = !string.IsNullOrWhiteSpace(liveProbe.MimeType) ? liveProbe.MimeType : info.MimeType,
            FileName = !string.IsNullOrWhiteSpace(info.FileName) ? info.FileName : liveProbe.FileName,
            ContentLength = liveProbe.ContentLength is > 0
                ? liveProbe.ContentLength
                : (info.TotalBytes > 0 ? info.TotalBytes : null),
            SupportsRange = liveProbe.SupportsRange || info.SupportsRange,
            ETag = !string.IsNullOrWhiteSpace(liveProbe.ETag) ? liveProbe.ETag : info.Etag,
            LastModified = liveProbe.LastModified ?? fallbackLastModified,
            ContentMd5 = liveProbe.ContentMd5,
            DigestHeader = liveProbe.DigestHeader,
            ReprDigestHeader = liveProbe.ReprDigestHeader,
            CosMetaMd5 = liveProbe.CosMetaMd5,
            OssMetaMd5 = liveProbe.OssMetaMd5,
            DetectedExpectedHash = info.ExpectedHash ?? liveProbe.DetectedExpectedHash,
            DetectedMirrorUrls = liveProbe.DetectedMirrorUrls,
            RemoteIp = liveProbe.RemoteIp,
            ServerLocation = liveProbe.ServerLocation,
            IsSuccess = true,
            HttpStatusCode = liveProbe.HttpStatusCode,
            ErrorCategory = liveProbe.ErrorCategory,
            ErrorMessage = liveProbe.ErrorMessage,
            HttpHeadersString = liveProbe.HttpHeadersString,
            RequestHeadersString = liveProbe.RequestHeadersString,
            HttpVersion = liveProbe.HttpVersion,
            RedirectHops = liveProbe.RedirectHops,
            HasHttpsToHttpDowngrade = liveProbe.HasHttpsToHttpDowngrade,
            HttpRawResponseMessage = liveProbe.HttpRawResponseMessage
        };
    }

    private static async Task<HttpHeadRequestItem> ProbeUrlAsync(string url, ConsoleAppSettings settings)
    {
        try
        {
            DownloadOption option = settings.ToDownloadOption();
            await using IDownloadService probeService = new DownloadService(option);
            return await probeService.ProbeAsync(url);
        }
        catch (Exception ex)
        {
            return new HttpHeadRequestItem
            {
                Url = url,
                IsSuccess = false,
                IsDownloadable = false,
                ErrorMessage = ex.Message
            };
        }
    }

    private static async Task<List<string>> ProbeCompatibleMirrorsAsync(
        IReadOnlyList<string> mirrorUrls,
        HttpHeadRequestItem primaryProbe,
        ConsoleAppSettings settings)
    {
        if (mirrorUrls.Count == 0 || !primaryProbe.IsSuccess)
        {
            return [];
        }

        try
        {
            DownloadOption option = settings.ToDownloadOption();
            await using IDownloadService probeService = new DownloadService(option);
            IReadOnlyList<MirrorProbeResult> results = await probeService.ProbeMirrorsAsync(mirrorUrls, primaryProbe);
            return results
                .Where(r => r.IsCompatible)
                .OrderBy(r => r.LatencyMs ?? double.MaxValue)
                .Select(r => r.Url)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static ConsoleAppSettings ApplyParsedInputOverrides(ConsoleAppSettings baseSettings, ParsedInputResult parsed)
    {
        bool hasAnyOverride =
            parsed.Headers.Count > 0 ||
            !string.IsNullOrWhiteSpace(parsed.Referer) ||
            !string.IsNullOrWhiteSpace(parsed.Cookie) ||
            !string.IsNullOrWhiteSpace(parsed.UserAgent) ||
            !string.IsNullOrWhiteSpace(parsed.Authorization);

        if (!hasAnyOverride)
        {
            return baseSettings;
        }

        ConsoleAppSettings effective = baseSettings.Clone();
        effective.Download ??= new DownloadSettings();
        effective.Download.CustomHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, string> kv in parsed.Headers)
        {
            if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            effective.Download.CustomHeaders[kv.Key] = kv.Value;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Referer))
        {
            effective.Download.Referer = parsed.Referer;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Cookie))
        {
            effective.Download.Cookie = parsed.Cookie;
        }

        if (!string.IsNullOrWhiteSpace(parsed.UserAgent))
        {
            effective.Download.UserAgent = parsed.UserAgent;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Authorization))
        {
            effective.Download.Authorization = parsed.Authorization;
        }

        return effective;
    }

    private static ConsoleAppSettings ApplyConfirmOverrides(ConsoleAppSettings baseSettings, ConfirmResult confirmResult)
    {
        bool hasAnyOverride =
            confirmResult.ProxyModeOverride != null ||
            confirmResult.ProxyUrlOverride != null ||
            confirmResult.AllowInsecureTlsOverride.HasValue ||
            confirmResult.CustomHeadersOverride != null;

        if (!hasAnyOverride)
        {
            return baseSettings;
        }

        ConsoleAppSettings effective = baseSettings.Clone();
        effective.Download ??= new DownloadSettings();

        if (!string.IsNullOrWhiteSpace(confirmResult.ProxyModeOverride))
        {
            effective.Download.ProxyMode = confirmResult.ProxyModeOverride;
            effective.Download.ProxyUrl = confirmResult.ProxyUrlOverride;
        }
        else if (confirmResult.ProxyUrlOverride != null)
        {
            effective.Download.ProxyUrl = confirmResult.ProxyUrlOverride;
        }

        if (confirmResult.AllowInsecureTlsOverride.HasValue)
        {
            effective.Download.AllowInsecureTls = confirmResult.AllowInsecureTlsOverride.Value;
        }

        if (confirmResult.CustomHeadersOverride != null)
        {
            effective.Download.CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            effective.Download.Referer = null;
            effective.Download.Cookie = null;
            effective.Download.Authorization = null;

            foreach (KeyValuePair<string, string> kv in confirmResult.CustomHeadersOverride)
            {
                if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Referer = kv.Value;
                }
                else if (kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Cookie = kv.Value;
                }
                else if (kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Authorization = kv.Value;
                }
                else if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.UserAgent = kv.Value;
                }
                else
                {
                    effective.Download.CustomHeaders[kv.Key] = kv.Value;
                }
            }
        }

        return effective;
    }

    private static int EstimateChunkCount(HttpHeadRequestItem probe, ConsoleAppSettings settings)
    {
        if (!probe.IsSuccess || !probe.SupportsRange || !probe.ContentLength.HasValue || probe.ContentLength.Value <= 0)
        {
            return 0;
        }

        DownloadOption option = settings.ToDownloadOption();
        var strategy = new AdaptiveMicroChunkingStrategy(option.MinChunkSize, option.MaxChunkSize);
        return strategy.CreateChunksList(probe.ContentLength.Value).Count;
    }

    private static void WriteProbingNotice(string url, ConsoleStrings strings)
    {
        string text = strings.IsZhCn
            ? $"正在探测远端文件元数据: {url}"
            : $"Probing remote metadata: {url}";

        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(text);
            return;
        }

        var prevFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(text);
        Console.ForegroundColor = prevFg;
    }

    private static async Task<SessionFlowOutcome> RunDownloadSessionAsync(
        Func<IDownloadService, CancellationToken, Task<(DownloadTask Task, string? RenamedFrom, HttpHeadRequestItem? Probe)>> prepareTaskAsync,
        string initialLogName,
        string saveDirectory,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive)
    {
        var totalStopwatch = Stopwatch.StartNew();
        bool saveLogEnabled = !string.Equals(settings.SaveDownloadLog?.Trim(), "never", StringComparison.OrdinalIgnoreCase);

        using var fileLogger = DownloadFileLogger.Create(initialLogName, saveLogEnabled);
        using var screen = new DownloadSessionScreen(strings, settings.PerformanceBarStyle, settings.TelemetryMode);
        using var loggerFactory = new ConsoleUILoggerFactory(
            screen,
            coreMinLevel: LogLevel.Warning,
            appMinLevel: LogLevel.Information,
            fileLogger: fileLogger);

        ILogger appLogger = loggerFactory.CreateLogger("Download");
        ILogger stateLogger = loggerFactory.CreateLogger("State");
        ILogger stealLogger = loggerFactory.CreateLogger("WorkSteal");
        ILogger hedgeLogger = loggerFactory.CreateLogger("Hedge");

        DownloadOption option = settings.ToDownloadOption();
        await using IDownloadService downloadService = new DownloadService(option, loggerFactory: loggerFactory);

        using var prepareCts = new CancellationTokenSource();
        DownloadTask? task = null;
        string? renamedFrom = null;
        HttpHeadRequestItem? probe = null;

        try
        {
            (task, renamedFrom, probe) = await prepareTaskAsync(downloadService, prepareCts.Token);
        }
        catch (Exception ex)
        {
            ErrorAdvice advice = ErrorAdvisor.Describe(ex, strings);
            WriteErrorAdviceToFileLog(fileLogger, advice, ex);
            RenderErrorAdviceToConsole(advice, strings, fileLogger.LogFilePath, isInteractive);
            return SessionFlowOutcome.ReturnHome;
        }

        // Write full unredacted HTTP probe metadata into file log.
        // 将完整无脱敏的 HTTP 探测元数据写入文件日志。
        if (probe != null)
        {
            fileLogger.WriteHttpProbe(probe);
        }

        string proxyLabel = settings.DescribeProxyMode(strings.IsZhCn);
        fileLogger.WriteBlock("Metadata",
        [
            $"{strings.LabelUrl}: {task.Url}",
            $"{strings.LabelFileName}: {task.FileName}",
            $"{strings.LabelInitialChunkCount}: {task.Chunks?.Count ?? 0}",
            $"{strings.LabelFileSize}: {task.FileSize}",
            $"{strings.LabelDestinationPath}: {Path.GetFullPath(task.DestinationPath)}",
            $"{strings.LabelProxyMode}: {proxyLabel}"
        ]);

        // Start full-frame session screen (clears Home / ConfirmScreen completely).
        // 启动全帧下载会话屏幕（彻底清空主界面 / 确认界面）。
        screen.Start();

        var headerLock = new object();
        SessionHeaderInfo? lastHeader = null;
        void RefreshHeader(bool? multiThreadOverride = null)
        {
            bool multiThread = multiThreadOverride ?? task.UsedMultiThread;
            var nextHeader = new SessionHeaderInfo(
                FileName: task.FileName,
                FileSize: task.FileSize,
                SupportsRange: task.SupportsRange,
                MultiThread: multiThread,
                ChunkCount: multiThread ? task.GetChunksSnapshot().Count : 0,
                ProxyLabel: proxyLabel);

            lock (headerLock)
            {
                if (Equals(nextHeader, lastHeader))
                {
                    return;
                }

                lastHeader = nextHeader;
            }

            screen.SetHeader(nextHeader);
        }

        bool willUseMultiThread = task.UsedMultiThread ||
                                  (task.SupportsRange && task.ContentLength is > 0 && (task.Chunks?.Count ?? 0) > 0);
        RefreshHeader(willUseMultiThread);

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

        int step = 1;
        int stealCount = 0;
        double maxSpeedBps = 0.0;
        long lastDownloadedBytes = task.DownloadBytes;
        double lastProgressPercent = task.ProgressPercentage;
        string? stateTextOverride = null;

        var transferStopwatch = new Stopwatch();
        long priorElapsedMs = task.AccumulatedElapsedMilliseconds;
        var perfMonitor = new PerformanceMonitor();

        void RefreshStatusBar()
        {
            int totalWorkers = downloadService.TotalWorkers;
            int activeWorkers = downloadService.ActiveWorkers;
            (int completedChunks, int totalChunks) = downloadService.GetChunkProgress();
            string stateText = Volatile.Read(ref stateTextOverride) ?? strings.FormatDownloadState(downloadService.State);
            DownloadTelemetrySnapshot downloadTelemetry = downloadService.GetTelemetrySnapshot();
            SchedulerTelemetrySnapshot schedulerTelemetry = downloadService.GetSchedulerTelemetrySnapshot();

            screen.UpdateStatus(new SessionStatusInfo(
                StateText: stateText,
                TotalWorkers: totalWorkers,
                ActiveWorkers: activeWorkers,
                IdleWorkers: Math.Max(0, totalWorkers - activeWorkers),
                StealCount: Volatile.Read(ref stealCount),
                CompletedChunks: completedChunks,
                TotalChunks: totalChunks,
                WarningCount: downloadService.Diagnostics.WarningCount,
                ErrorCount: downloadService.Diagnostics.ErrorCount,
                LastHttpStatusCode: downloadService.Diagnostics.LastHttpStatusCode,
                SpeedLimitBytesPerSecond: downloadService.CurrentSpeedLimitBytesPerSecond,
                HttpVersion: downloadService.Diagnostics.LastHttpVersion,
                TlsInfo: downloadService.Diagnostics.LastTlsInfo,
                DownloadTelemetry: downloadTelemetry,
                SchedulerTelemetry: schedulerTelemetry,
                ProgressPercent: Volatile.Read(ref lastProgressPercent)));
        }

        void SetDownloadingActions()
        {
            screen.SetActions(
                new HtopItem("P", strings.ActionPauseLabel, "pause"),
                new HtopItem("L", strings.ActionSpeedLimitLabel, "speed_limit"),
                new HtopItem("T", strings.ActionTelemetryModeLabel(screen.IsGeekTelemetryMode), "telemetry_mode"),
                new HtopItem("C", strings.ActionCancelLabel, "cancel"),
                new HtopItem("E", strings.ActionExpandLog, "expand"));
        }

        void SetPausedActions()
        {
            screen.SetActions(
                new HtopItem("P", strings.ActionResumeLabel, "pause"),
                new HtopItem("L", strings.ActionSpeedLimitLabel, "speed_limit"),
                new HtopItem("T", strings.ActionTelemetryModeLabel(screen.IsGeekTelemetryMode), "telemetry_mode"),
                new HtopItem("B", strings.ActionBackKeepLabel, "back"),
                new HtopItem("C", strings.ActionCancelLabel, "cancel"),
                new HtopItem("E", strings.ActionExpandLog, "expand"));
        }

        downloadService.Diagnostics.Raised += (sender, evt) =>
        {
            string ts = evt.Time.ToLocalTime().ToString("HH:mm:ss");
            (string tag, Rgb tagRgb, ConsoleColor tagFallback, Rgb msgRgb, ConsoleColor msgFallback) = evt.Severity switch
            {
                DiagnosticSeverity.Error => ("ERR", UIColors.Red, ConsoleColor.Red, UIColors.Red, ConsoleColor.Red),
                DiagnosticSeverity.Warning => ("WRN", UIColors.Orange, ConsoleColor.DarkYellow, UIColors.Yellow, ConsoleColor.Yellow),
                _ => ("INF", UIColors.Green, ConsoleColor.Green, UIColors.White, ConsoleColor.White)
            };

            string extra = string.Empty;
            if (evt.HttpStatusCode.HasValue)
            {
                extra += $" [HTTP {evt.HttpStatusCode.Value}]";
            }
            if (evt.ChunkIndex.HasValue)
            {
                extra += $" [Chunk #{evt.ChunkIndex.Value}]";
            }

            string body = $"{evt.Message}{extra}";
            string plain = $"[{ts}] [{tag}] [Diag] {body}";

            LogLevel logLevel = evt.Severity switch
            {
                DiagnosticSeverity.Error => LogLevel.Error,
                DiagnosticSeverity.Warning => LogLevel.Warning,
                _ => LogLevel.Information
            };
            fileLogger.Write(
                logLevel,
                "Diagnostic",
                $"[{evt.Kind}] {body}",
                evt.Severity >= DiagnosticSeverity.Error ? evt.Exception : null);
            if (evt.Severity == DiagnosticSeverity.Warning && evt.Exception != null)
            {
                fileLogger.Write(LogLevel.Debug, "Diagnostic", $"[{evt.Kind}] Exception details for {body}", evt.Exception);
            }

            ColoredSegment[] segs =
            [
                new ColoredSegment($"[{ts}] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment(tag, Fg: tagRgb, Bold: evt.Severity >= DiagnosticSeverity.Warning, FallbackFg: tagFallback),
                new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment("Diag", Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment(body, Fg: msgRgb, FallbackFg: msgFallback)
            ];
            screen.AppendLog(segs, plain);

            if (evt.Severity == DiagnosticSeverity.Error && evt.Exception != null)
            {
                ErrorAdvice diagAdvice = ErrorAdvisor.Describe(evt.Exception, strings);
                string topSuggestion = diagAdvice.Suggestions.Count > 0
                    ? diagAdvice.Suggestions[0]
                    : diagAdvice.Title;
                string hintTag = strings.IsZhCn ? "建议" : "TIP";
                string hintBody = $"{diagAdvice.Title} -> {topSuggestion}";
                string hintPlain = $"[{ts}] [{hintTag}] [Diag] {hintBody}";
                ColoredSegment[] hintSegs =
                [
                    new ColoredSegment($"[{ts}] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(hintTag, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                    new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("Diag", Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(hintBody, Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                ];
                screen.AppendLog(hintSegs, hintPlain);
            }

            if (evt.Kind == DiagnosticKind.SingleStreamFallback)
            {
                RefreshHeader(multiThreadOverride: false);
            }
            RefreshStatusBar();
        };

        downloadService.Diagnostics.ChunkFirstResponse += (sender, info) =>
        {
            fileLogger.Write(
                LogLevel.Information,
                "ChunkResponse",
                $"Chunk #{info.ChunkIndex} | HTTP {info.StatusCode} | HTTP/{info.Version} | Content-Range: {info.ContentRange ?? "-"}");
        };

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

            if (stateEvent.NewState != DownloadState.Preparing)
            {
                RefreshHeader();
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

            stealLogger.LogDebug("{Message}", message);
            RefreshStatusBar();
        };

        downloadService.HedgedRequestWon += (sender, hedge) =>
        {
            string readableSize = FileHelper.ToReadableFileSize(hedge.BytesDownloaded);
            string body = strings.FormatHedgedRequestWonBody(
                hedge.WinnerWorkerId,
                hedge.OriginalWorkerId,
                hedge.ChunkIndex,
                readableSize,
                hedge.Elapsed);

            hedgeLogger.LogDebug("{Message}", body);
            RefreshStatusBar();
        };

        downloadService.ProgressChanged += (sender, report) =>
        {
            if (report.DownloadedBytes > 0 && !transferStopwatch.IsRunning && downloadService.State == DownloadState.Downloading)
            {
                transferStopwatch.Start();
            }

            Interlocked.Exchange(ref lastDownloadedBytes, report.DownloadedBytes);
            Volatile.Write(ref lastProgressPercent, report.ProgressPercentage);
            maxSpeedBps = Math.Max(maxSpeedBps, report.BytesPerSecond);
            screen.AddSpeedSample(report.BytesPerSecond);

            TimeSpan totalTransferElapsed = TimeSpan.FromMilliseconds(priorElapsedMs) + transferStopwatch.Elapsed;
            string elapsedStr = totalTransferElapsed.TotalHours >= 1
                ? totalTransferElapsed.ToString(@"hh\:mm\:ss")
                : totalTransferElapsed.ToString(@"mm\:ss");

            string etaStr = report.EstimatedRemainingTime.HasValue
                ? report.EstimatedRemainingTime.Value.ToString(@"mm\:ss")
                : "--:--";

            int currentStep = Interlocked.Increment(ref step) - 1;
            string speedFull = FileHelper.FormatSpeedWithBandwidth(report.BytesPerSecond);
            string downloadedFull = FileHelper.ToReadableFileSize(report.DownloadedBytes);
            string totalFull = report.TotalBytes > 0 ? FileHelper.ToReadableFileSize(report.TotalBytes) : strings.UnknownSize;

            // Always mirror detailed progress to file log.
            // 始终将详细进度写入文件日志。
            string plainProgress =
                $"[#{currentStep,03}] {report.ProgressPercentage,6:F2}% | {downloadedFull} / {totalFull} | {strings.ProgressSpeedLabel}: {speedFull} | {strings.ProgressElapsedLabel}: {elapsedStr} | {strings.ProgressEtaLabel}: {etaStr}";
            fileLogger.Write(LogLevel.Information, "Progress", plainProgress);

            // Update full-width IDM worker-segmented progress bar + compact transfer stats row.
            // 原地刷新全宽 IDM 多线程分色进度条与紧凑传输指标行。
            int windowWidth = 80;
            if (!Console.IsOutputRedirected)
            {
                try { windowWidth = Console.WindowWidth; } catch { }
            }

            int bucketCount = Math.Clamp(
                Console.IsOutputRedirected ? 40 : Math.Max(16, windowWidth - 12),
                16,
                200);
            byte[] buckets = downloadService.GetProgressBuckets(bucketCount);
            IReadOnlyList<ColoredSegment> transferStatsSegments = BuildTransferStatsSegments(
                report.DownloadedBytes,
                report.TotalBytes,
                report.BytesPerSecond,
                elapsedStr,
                etaStr,
                strings);
            screen.SetProgressBar(report.ProgressPercentage, buckets, transferStatsSegments);

            RefreshStatusBar();
        };

        TaskCompletionSource<string>? pausedWaiter = null;
        int actionBusyFlag = 0;
        bool exitAfterPause = false;

        void HandleSessionAction(string actionId)
        {
            if (string.Equals(actionId, "speed_limit", StringComparison.OrdinalIgnoreCase))
            {
                screen.OpenSpeedLimitPrompt(downloadService.CurrentSpeedLimitBytesPerSecond, nextLimit =>
                {
                    downloadService.SetSpeedLimit(nextLimit);
                    string notice = nextLimit > 0
                        ? strings.SessionSpeedLimitChangedNotice(FileHelper.FormatSpeed(nextLimit))
                        : strings.SessionSpeedLimitRemovedNotice;
                    appLogger.LogInformation("{Notice}", notice);
                    RefreshStatusBar();
                });
                return;
            }

            if (string.Equals(actionId, "telemetry_mode", StringComparison.OrdinalIgnoreCase))
            {
                bool isGeek = screen.ToggleTelemetryMode();
                appLogger.LogInformation("{Notice}", strings.SessionTelemetryModeChangedNotice(isGeek));
                if (downloadService.State == DownloadState.Paused)
                {
                    SetPausedActions();
                }
                else
                {
                    SetDownloadingActions();
                }

                RefreshStatusBar();
                return;
            }

            DownloadState curState = downloadService.State;

            if (curState == DownloadState.Paused)
            {
                Volatile.Read(ref pausedWaiter)?.TrySetResult(actionId);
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
                    if (string.Equals(actionId, "pause", StringComparison.OrdinalIgnoreCase))
                    {
                        await downloadService.PauseAsync();
                    }
                    else if (string.Equals(actionId, "cancel", StringComparison.OrdinalIgnoreCase))
                    {
                        await downloadService.CancelAsync(deletePartialFiles: true);
                    }
                }
                catch
                {
                    // Errors surface via state events and exception handlers.
                }
                finally
                {
                    Interlocked.Exchange(ref actionBusyFlag, 0);
                }
            });
        }

        screen.ActionInvoked += HandleSessionAction;

        ConsoleCancelEventHandler cancelKeyHandler = (s, e) =>
        {
            e.Cancel = true;
            exitAfterPause = true;

            if (downloadService.State == DownloadState.Paused)
            {
                Volatile.Read(ref pausedWaiter)?.TrySetResult("back");
            }
            else
            {
                HandleSessionAction("pause");
            }
        };

        Console.CancelKeyPress += cancelKeyHandler;

        bool downloadSuccess = false;
        Exception? downloadException = null;
        IReadOnlyList<HashResult> hashResults = Array.Empty<HashResult>();
        var hashStopwatch = new Stopwatch();

        using var monitorCts = new CancellationTokenSource();
        SetDownloadingActions();
        RefreshStatusBar();
        screen.UpdatePerformance(perfMonitor.Sample(Volatile.Read(ref lastDownloadedBytes), task.DestinationPath));

        // Background telemetry timer: 250ms status bar refresh, 1000ms performance bar sampling.
        // 后台遥测定时器：每 250ms 刷新状态栏，每 1000ms 采样系统性能栏。
        Task telemetryLoop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            int tick = 0;
            try
            {
                while (await timer.WaitForNextTickAsync(monitorCts.Token))
                {
                    tick++;
                    RefreshStatusBar();

                    if (tick % 4 == 0)
                    {
                        PerformanceSnapshot snap = perfMonitor.Sample(Volatile.Read(ref lastDownloadedBytes), task.DestinationPath);
                        screen.UpdatePerformance(snap);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        });

        try
        {
            bool isFirstAttempt = true;

            while (true)
            {
                SetDownloadingActions();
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

                    SetPausedActions();
                    RefreshStatusBar();

                    var waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Volatile.Write(ref pausedWaiter, waiter);
                    string decision = await waiter.Task;
                    Volatile.Write(ref pausedWaiter, null);

                    if (string.Equals(decision, "pause", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.Equals(decision, "cancel", StringComparison.OrdinalIgnoreCase))
                    {
                        await downloadService.CancelAsync(deletePartialFiles: true);
                        break;
                    }

                    // "back": return to Download Center while preserving checkpoint.
                    // 挂起返回：保留断点文件并返回下载中心。
                    break;
                }

                break;
            }

            // Post-download multi-hash verification with live hashing progress bar inside DownloadSessionScreen.
            // 下载完成后在会话屏幕内实时显示多算法哈希校验进度条。
            bool isUserSuppliedHash = task.ExpectedHash != null &&
                string.Equals(task.ExpectedHash.Source, "User", StringComparison.OrdinalIgnoreCase);
            bool shouldVerifyExpectedHash = task.ExpectedHash != null &&
                (isUserSuppliedHash || !string.Equals(settings.ServerHashVerifyMode, "never", StringComparison.OrdinalIgnoreCase));

            if (downloadSuccess && File.Exists(task.DestinationPath))
            {
                List<string> algorithms = [.. (settings.HashAlgorithms ?? [])];
                if (shouldVerifyExpectedHash &&
                    task.ExpectedHash != null &&
                    !string.IsNullOrWhiteSpace(task.ExpectedHash.Algorithm) &&
                    !algorithms.Any(a => string.Equals(a, task.ExpectedHash.Algorithm, StringComparison.OrdinalIgnoreCase)))
                {
                    algorithms.Add(task.ExpectedHash.Algorithm);
                }

                if (algorithms.Count > 0)
                {
                    Volatile.Write(ref stateTextOverride, strings.IsZhCn ? "校验中" : "Hashing");
                    RefreshStatusBar();

                    string algoSummary = string.Join(", ", algorithms);
                    IReadOnlyList<ColoredSegment> hashStatsSegments = BuildHashingStatsSegments(algoSummary, strings);
                    screen.SetProgressBar(0.0, null, hashStatsSegments);

                    hashStopwatch.Start();
                    var hashProgress = new Progress<double>(pct =>
                    {
                        double percent = Math.Clamp(pct * 100.0, 0.0, 100.0);
                        screen.SetProgressBar(percent, null, hashStatsSegments);
                    });

                    hashResults = await downloadService.ComputeHashesAsync(
                        task.DestinationPath,
                        algorithms,
                        hashProgress);
                    hashStopwatch.Stop();

                    screen.SetProgressBar(100.0, null, hashStatsSegments);
                }
            }
        }
        catch (Exception ex)
        {
            downloadException = ex;
            appLogger.LogError(ex, "{Error}", strings.FormatDetailedError(ex));
        }
        finally
        {
            transferStopwatch.Stop();
            totalStopwatch.Stop();
            screen.ActionInvoked -= HandleSessionAction;
            Console.CancelKeyPress -= cancelKeyHandler;
            await monitorCts.CancelAsync();
            try { await telemetryLoop; } catch { }
            screen.Stop();
        }

        // Clear the download session logs from the terminal cleanly.
        // 停止会话后清空下载过程日志。
        ClearConsoleSafe();

        if (downloadException == null && task.State == DownloadState.Paused)
        {
            string msg = strings.PausedKeptNotice(Path.GetFullPath(task.CheckpointFilePath));
            fileLogger.Write(LogLevel.Warning, "Download", msg);
            Console.WriteLine(msg);
            if (fileLogger.IsEnabled && !string.IsNullOrWhiteSpace(fileLogger.LogFilePath))
            {
                Console.WriteLine(strings.LogSavedNotice(fileLogger.LogFilePath));
            }

            if (isInteractive)
            {
                WaitAnyKeyAndClear(strings);
            }

            return SessionFlowOutcome.ReturnHome;
        }

        if (downloadException == null && task.State == DownloadState.Cancelled)
        {
            fileLogger.Write(LogLevel.Warning, "Download", strings.DownloadCancelledNotice);
            Console.WriteLine(strings.DownloadCancelledNotice);
            if (fileLogger.IsEnabled && !string.IsNullOrWhiteSpace(fileLogger.LogFilePath))
            {
                Console.WriteLine(strings.LogSavedNotice(fileLogger.LogFilePath));
            }

            if (isInteractive)
            {
                WaitAnyKeyAndClear(strings);
            }

            return SessionFlowOutcome.ReturnHome;
        }

        bool isFailure = downloadException != null || (!downloadSuccess && task.State == DownloadState.Failed);
        if (!isFailure && (!downloadSuccess || !File.Exists(task.DestinationPath)))
        {
            return SessionFlowOutcome.ReturnHome;
        }

        TimeSpan totalTransferDuration = TimeSpan.FromMilliseconds(task.AccumulatedElapsedMilliseconds);
        if (totalTransferDuration <= TimeSpan.Zero)
        {
            totalTransferDuration = transferStopwatch.Elapsed;
        }

        double transferSeconds = totalTransferDuration.TotalSeconds;
        long transferredBytes = isFailure ? task.DownloadBytes : (task.ContentLength ?? task.DownloadBytes);
        double avgSpeedBps = transferSeconds > 0
            ? transferredBytes / transferSeconds
            : 0.0;

        string fullFilePath = Path.GetFullPath(task.DestinationPath);
        string fullFolderPath = Path.GetDirectoryName(fullFilePath) ?? saveDirectory;
        IReadOnlyList<WorkerStatistics> workers = downloadService.GetWorkerStatistics();
        IReadOnlyList<DiagnosticEvent> diagnostics = downloadService.Diagnostics.Snapshot();
        string? finalServerLocation = downloadService.GetTelemetrySnapshot().ServerLocation
            ?? task.ServerLocation
            ?? probe?.ServerLocation;

        // Release worker pool and HTTP connections before entering the interactive summary screen
        // so exiting or returning home is instantaneous and never blocks on lingering network teardown.
        // 在进入交互式总结界面前立即释放线程池与 HTTP 连接，确保点击退出或返回主页时瞬间响应、绝不卡死。
        await downloadService.DisposeAsync();

        ErrorAdvice? failureAdvice = null;
        if (isFailure)
        {
            Exception failureException = downloadException
                ?? diagnostics.LastOrDefault(e => e.Exception != null)?.Exception
                ?? new InvalidOperationException(string.IsNullOrWhiteSpace(task.ErrorMessage) ? "Download failed." : task.ErrorMessage);
            failureAdvice = ErrorAdvisor.Describe(failureException, strings);
            WriteErrorAdviceToFileLog(fileLogger, failureAdvice, failureException);
        }

        bool verifyOnSummary = task.ExpectedHash != null &&
            (string.Equals(task.ExpectedHash.Source, "User", StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(settings.ServerHashVerifyMode, "never", StringComparison.OrdinalIgnoreCase));
        HashVerificationResult? hashVerification = !isFailure && verifyOnSummary
            ? ExpectedHashExtractor.Verify(task.ExpectedHash, hashResults)
            : null;

        var summaryData = new SummaryData(
            Task: task,
            FullFilePath: fullFilePath,
            FullFolderPath: fullFolderPath,
            LogFilePath: fileLogger.IsEnabled ? fileLogger.LogFilePath : null,
            TransferDuration: totalTransferDuration,
            HashDuration: hashStopwatch.Elapsed,
            TotalDuration: totalStopwatch.Elapsed,
            AverageSpeedBps: avgSpeedBps,
            PeakSpeedBps: maxSpeedBps,
            StealCount: Volatile.Read(ref stealCount),
            Hashes: hashResults,
            Workers: workers,
            Diagnostics: diagnostics,
            IsSuccess: !isFailure,
            FailureAdvice: failureAdvice,
            HashVerification: hashVerification,
            ServerLocation: finalServerLocation);

        // Record completed or failed download in persistent history store.
        // 将已完成或失败的下载任务写入持久化历史记录。
        try
        {
            var hashMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (HashResult hr in hashResults)
            {
                if (hr.Supported && !string.IsNullOrWhiteSpace(hr.Hex))
                {
                    hashMap[hr.Algorithm] = hr.Hex;
                }
            }

            string verifyStatus = hashVerification is { HasExpected: true }
                ? (hashVerification.IsMatch ? "Match" : "Mismatch")
                : "None";

            DownloadHistoryStore.Append(new DownloadHistoryEntry
            {
                Id = string.IsNullOrWhiteSpace(task.Id) ? Guid.NewGuid().ToString("N") : task.Id,
                TimestampUtc = DateTimeOffset.UtcNow,
                FileName = task.FileName ?? Path.GetFileName(fullFilePath),
                Url = task.Url,
                MirrorUrls = [.. task.MirrorUrls],
                DestinationPath = fullFilePath,
                TotalBytes = task.ContentLength ?? task.DownloadBytes,
                DownloadedBytes = transferredBytes,
                AverageSpeedBps = avgSpeedBps,
                DurationMs = (long)Math.Round(totalTransferDuration.TotalMilliseconds),
                IsSuccess = !isFailure,
                ErrorSummary = isFailure
                    ? (failureAdvice?.Title ?? downloadException?.Message ?? task.ErrorMessage)
                    : null,
                Hashes = hashMap,
                ExpectedHashAlgorithm = task.ExpectedHash?.Algorithm,
                ExpectedHashValue = task.ExpectedHash?.HexValue,
                HashVerificationStatus = verifyStatus
            });
        }
        catch
        {
            // Never fail the summary flow if history persistence encounters an I/O error.
        }

        // GUARANTEED full file logging: always write report, hashes, all worker stats, and all diagnostics.
        // 保证完整写入文件日志：无论界面布局或 workerSummaryMode 如何设置，始终写入完整报告、哈希、全部工人统计与诊断告警。
        WriteFullSummaryToFileLog(fileLogger, summaryData, strings);

        if (!isInteractive)
        {
            if (isFailure && failureAdvice != null)
            {
                RenderErrorAdviceToConsole(failureAdvice, strings, summaryData.LogFilePath, isInteractive: false);
            }
            else
            {
                WriteNonInteractiveSummary(summaryData, strings);
            }

            return SessionFlowOutcome.ReturnHome;
        }

        // Interactive SummaryScreen action loop.
        // 交互式下载完成总结界面操作循环。
        while (true)
        {
            SummaryAction action = SummaryScreen.Show(summaryData, settings, strings);
            switch (action)
            {
                case SummaryAction.OpenFile:
                    TryOpenFile(fullFilePath);
                    break;

                case SummaryAction.OpenFolder:
                    TryOpenFolderAndSelectFile(fullFilePath, fullFolderPath);
                    break;

                case SummaryAction.ShowLog:
                    TryOpenLogFile(summaryData.LogFilePath);
                    break;

                case SummaryAction.DeleteFile:
                    RecycleBin.TryMoveToRecycleBin(fullFilePath, out _);
                    break;

                case SummaryAction.Done:
                    ClearConsoleSafe();
                    return SessionFlowOutcome.ReturnHome;

                case SummaryAction.Quit:
                    ClearConsoleSafe();
                    return SessionFlowOutcome.QuitApp;

                case SummaryAction.RedownloadOverwrite:
                    TryRemoveFileForOverwrite(fullFilePath);
                    ClearConsoleSafe();
                    return SessionFlowOutcome.RedownloadOverwrite;

                case SummaryAction.RedownloadKeep:
                    ClearConsoleSafe();
                    return SessionFlowOutcome.RedownloadKeep;
            }
        }
    }

    private static IReadOnlyList<ColoredSegment> BuildTransferStatsSegments(
        long downloadedBytes,
        long totalBytes,
        double bytesPerSecond,
        string elapsedStr,
        string etaStr,
        ConsoleStrings strings)
    {
        string dlCompact = PerformanceMonitor.FormatCompactBytes(downloadedBytes);
        string totCompact = totalBytes > 0 ? PerformanceMonitor.FormatCompactBytes(totalBytes) : strings.UnknownSize;
        string speedCompact = PerformanceMonitor.FormatCompactRate(bytesPerSecond);
        double mbps = bytesPerSecond * 8.0 / 1_000_000.0;
        string bwCompact = mbps >= 100.0
            ? string.Format(CultureInfo.InvariantCulture, "{0:F0}Mbps", mbps)
            : string.Format(CultureInfo.InvariantCulture, "{0:F1}Mbps", mbps);

        return
        [
            new ColoredSegment($"{dlCompact}/{totCompact}", Fg: UIColors.White, FallbackFg: ConsoleColor.White),
            new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
            new ColoredSegment($"{speedCompact} ({bwCompact})", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
            new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
            new ColoredSegment(elapsedStr, Fg: UIColors.HtopCyan, FallbackFg: ConsoleColor.DarkCyan),
            new ColoredSegment($" │ {strings.ProgressEtaLabel} ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
            new ColoredSegment(etaStr, Fg: UIColors.HtopCyan, FallbackFg: ConsoleColor.DarkCyan)
        ];
    }

    private static IReadOnlyList<ColoredSegment> BuildHashingStatsSegments(
        string algorithmsLabel,
        ConsoleStrings strings)
    {
        string prefix = strings.IsZhCn ? "哈希校验" : "Hashing";
        return
        [
            new ColoredSegment(prefix, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
            new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
            new ColoredSegment(algorithmsLabel, Fg: UIColors.White, FallbackFg: ConsoleColor.White)
        ];
    }

    private static void TryRemoveFileForOverwrite(string fullFilePath)
    {
        if (!File.Exists(fullFilePath))
        {
            return;
        }

        if (RecycleBin.TryMoveToRecycleBin(fullFilePath, out _))
        {
            return;
        }

        try
        {
            File.Delete(fullFilePath);
        }
        catch
        {
            // Ignore deletion failures; PrepareTask / engine will surface any file lock error.
        }
    }

    private static void WriteErrorAdviceToFileLog(DownloadFileLogger fileLogger, ErrorAdvice advice, Exception ex)
    {
        (string codeLabel, string codeExplanation) = ConsoleStrings.FromLanguage("en-us").DescribeHttpStatusCode(advice.HttpStatusCode);
        var lines = new List<string>
        {
            $"Title: {advice.Title}" + (advice.HttpStatusCode is int code and > 0 ? $" [HTTP {code}]" : " [HTTP 0]"),
            $"HTTP Status: {codeLabel} — {codeExplanation}"
        };

        if (advice.Reasons.Count > 0)
        {
            lines.Add("Possible Causes:");
            foreach (string r in advice.Reasons)
            {
                lines.Add($"  - {r}");
            }
        }

        if (advice.Suggestions.Count > 0)
        {
            lines.Add("Suggestions:");
            foreach (string s in advice.Suggestions)
            {
                lines.Add($"  -> {s}");
            }
        }

        lines.Add($"Raw Details: {advice.RawMessage}");
        fileLogger.WriteBlock("ErrorAdvice", lines);
        fileLogger.Write(LogLevel.Error, "Download", advice.RawMessage, ex);
    }

    private static void RenderErrorAdviceToConsole(
        ErrorAdvice advice,
        ConsoleStrings strings,
        string? logFilePath,
        bool isInteractive)
    {
        int width = 100;
        if (!Console.IsOutputRedirected)
        {
            try { width = Math.Max(40, Console.WindowWidth - 2); } catch { }
        }

        IReadOnlyList<IReadOnlyList<ColoredSegment>> renderedLines = ErrorAdvisor.RenderMultiLine(advice, width, strings);

        if (Console.IsOutputRedirected)
        {
            foreach (IReadOnlyList<ColoredSegment> line in renderedLines)
            {
                Console.WriteLine(string.Concat(line.Select(s => s.Text)));
            }
        }
        else if (AnsiWriter.VtEnabled)
        {
            Console.WriteLine();
            foreach (IReadOnlyList<ColoredSegment> line in renderedLines)
            {
                Console.WriteLine(AnsiWriter.RenderLine(line, width, padRight: false));
            }
        }
        else
        {
            Console.WriteLine();
            foreach (IReadOnlyList<ColoredSegment> line in renderedLines)
            {
                foreach (ColoredSegment seg in line)
                {
                    Console.ForegroundColor = seg.FallbackFg ?? ConsoleColor.Gray;
                    Console.Write(seg.Text);
                }

                Console.ResetColor();
                Console.WriteLine();
            }
        }

        if (!string.IsNullOrWhiteSpace(logFilePath))
        {
            Console.WriteLine();
            Console.WriteLine(strings.LogSavedNotice(logFilePath));
        }

        if (isInteractive)
        {
            WaitAnyKeyAndClear(strings);
        }
    }

    private static void WriteFullSummaryToFileLog(
        DownloadFileLogger fileLogger,
        SummaryData data,
        ConsoleStrings strings)
    {
        if (!fileLogger.IsEnabled)
        {
            return;
        }

        DownloadTask task = data.Task;
        int chunkCount = task.GetChunksSnapshot().Count;

        var reportLines = new List<string>
        {
            strings.ReportHeader.TrimStart('\r', '\n'),
            strings.ReportFileName(task.FileName),
            strings.ReportFileSize(FileHelper.ToReadableFileSize(task.ContentLength ?? task.DownloadBytes), task.ContentLength ?? task.DownloadBytes),
            strings.ReportMultiThread(task.UsedMultiThread),
            strings.ReportChunkCount(
                chunkCount,
                FileHelper.ToReadableFileSize(task.InitialChunkSize),
                FileHelper.ToReadableFileSize(task.LastChunkSize),
                data.StealCount),
            strings.ReportTransferDuration(data.TransferDuration),
            strings.ReportAverageSpeed(FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps)),
            strings.ReportPeakSpeed(FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps)),
            strings.ReportHashDuration(data.HashDuration),
            strings.ReportEndToEndTotal(data.TotalDuration),
            strings.ReportAbsoluteFilePath(data.FullFilePath),
            strings.ReportAbsoluteFolderPath(data.FullFolderPath),
            strings.ReportFooter
        };
        fileLogger.WriteBlock("Report", reportLines);

        // Hashes
        var hashLines = new List<string>();
        if (data.Hashes.Count == 0)
        {
            hashLines.Add(strings.SummaryHashesDisabled);
        }
        else
        {
            foreach (HashResult h in data.Hashes)
            {
                hashLines.Add(h.Supported && !string.IsNullOrWhiteSpace(h.Hex)
                    ? $"{h.Algorithm}: {h.Hex}"
                    : $"{h.Algorithm}: UNSUPPORTED ({h.Error ?? "Unavailable"})");
            }
        }
        fileLogger.WriteBlock("Hashes", hashLines);

        // Full worker summary (always logged regardless of UI settings).
        double maxWorkerShare = 0.0;
        foreach (WorkerStatistics w in data.Workers)
        {
            if (w.DidWork && w.SharePercentage > maxWorkerShare)
            {
                maxWorkerShare = w.SharePercentage;
            }
        }

        int barScalePercent = SummaryScreen.ResolveWorkerBarScale(maxWorkerShare);
        string workerHeaderWithScale = strings.IsZhCn
            ? $"{strings.WorkerSummaryTitle} (进度条满格 = {barScalePercent}%)"
            : $"{strings.WorkerSummaryTitle} (Bar Full = {barScalePercent}%)";

        var workerLines = new List<string>
        {
            workerHeaderWithScale,
            strings.WorkerSummaryFileLine(task.FileName, FileHelper.ToReadableFileSize(task.ContentLength ?? task.DownloadBytes))
        };
        const int barWidth = 16;
        foreach (WorkerStatistics worker in data.Workers)
        {
            string workerTag = strings.WorkerLabel(worker.WorkerId);
            if (!worker.DidWork)
            {
                workerLines.Add($"{workerTag,-10} | {strings.WorkerIdleText}");
                continue;
            }

            int filled = (int)Math.Clamp(Math.Round(worker.SharePercentage / barScalePercent * barWidth), 0, barWidth);
            if (worker.SharePercentage > 0 && filled == 0)
            {
                filled = 1;
            }
            string bar = $"{new string('=', filled)}{new string('-', Math.Max(0, barWidth - filled))}";
            string durationStr = worker.ActiveDuration.TotalHours >= 1
                ? worker.ActiveDuration.ToString(@"hh\:mm\:ss\.fff")
                : worker.ActiveDuration.ToString(@"mm\:ss\.fff");
            string stealsValue = strings.FormatWorkerStealsValue(worker.StolenTaskCount, worker.FormattedStolenSize);

            workerLines.Add(
                $"{workerTag,-10} [{bar}] {worker.SharePercentage,6:F2}% | {worker.FormattedDownloadedSize,11} | {strings.WorkerStealsLabel}: {stealsValue} | {strings.WorkerChunksLabel}: {worker.CompletedChunks,3} | {strings.WorkerDurationLabel}: {durationStr}");
        }
        fileLogger.WriteBlock("WorkerSummary", workerLines);

        // Full diagnostics summary.
        var diagLines = new List<string>();
        if (data.Diagnostics.Count == 0)
        {
            diagLines.Add(strings.SummaryNoDiagnostics);
        }
        else
        {
            int warnCount = data.Diagnostics.Count(e => e.Severity == DiagnosticSeverity.Warning);
            int errCount = data.Diagnostics.Count(e => e.Severity == DiagnosticSeverity.Error);
            diagLines.Add(strings.SummaryDiagnosticsCounts(warnCount, errCount));
            foreach (DiagnosticEvent evt in data.Diagnostics)
            {
                string ts = evt.Time.ToLocalTime().ToString("HH:mm:ss.fff");
                string httpPart = evt.HttpStatusCode.HasValue ? $" HTTP={evt.HttpStatusCode.Value}" : string.Empty;
                string chunkPart = evt.ChunkIndex.HasValue ? $" Chunk=#{evt.ChunkIndex.Value}" : string.Empty;
                diagLines.Add($"[{ts}] [{evt.Severity}] [{evt.Kind}]{httpPart}{chunkPart} {evt.Message}");
            }
        }
        fileLogger.WriteBlock("Diagnostics", diagLines);
    }

    private static void WriteNonInteractiveSummary(SummaryData data, ConsoleStrings strings)
    {
        DownloadTask task = data.Task;
        int chunkCount = task.GetChunksSnapshot().Count;

        Console.WriteLine(strings.ReportHeader);
        Console.WriteLine(strings.ReportFileName(task.FileName));
        Console.WriteLine(strings.ReportFileSize(
            FileHelper.ToReadableFileSize(task.ContentLength ?? task.DownloadBytes),
            task.ContentLength ?? task.DownloadBytes));
        Console.WriteLine(strings.ReportMultiThread(task.UsedMultiThread));
        Console.WriteLine(strings.ReportChunkCount(
            chunkCount,
            FileHelper.ToReadableFileSize(task.InitialChunkSize),
            FileHelper.ToReadableFileSize(task.LastChunkSize),
            data.StealCount));
        Console.WriteLine(strings.ReportTransferDuration(data.TransferDuration));
        Console.WriteLine(strings.ReportAverageSpeed(FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps)));
        Console.WriteLine(strings.ReportPeakSpeed(FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps)));
        Console.WriteLine(strings.ReportHashDuration(data.HashDuration));
        Console.WriteLine(strings.ReportEndToEndTotal(data.TotalDuration));

        foreach (HashResult h in data.Hashes)
        {
            Console.WriteLine(h.Supported && !string.IsNullOrWhiteSpace(h.Hex)
                ? $"{h.Algorithm}: {h.Hex}"
                : $"{h.Algorithm}: {strings.SummaryHashUnsupported(h.Error ?? "Unsupported")}");
        }

        Console.WriteLine(strings.ReportAbsoluteFilePath(data.FullFilePath));
        Console.WriteLine(strings.ReportAbsoluteFolderPath(data.FullFolderPath));
        Console.WriteLine(strings.ReportFooter);

        if (!string.IsNullOrWhiteSpace(data.LogFilePath))
        {
            Console.WriteLine(strings.LogSavedNotice(data.LogFilePath));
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
            AccumulatedElapsedMilliseconds = source.AccumulatedElapsedMilliseconds,
            MirrorUrls = [.. source.MirrorUrls],
            ExpectedHash = source.ExpectedHash
        };
    }
}