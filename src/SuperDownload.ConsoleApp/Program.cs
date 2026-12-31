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
using SuperDownload.ConsoleApp.Updates;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Services;

public partial class Program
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
        bool supportsMouseInput = isInteractive &&
            TerminalCapabilitiesProvider.Collect().MouseInput != TerminalCapabilitySupport.Unsupported;

        // Startup one-time clipboard URL detection (interactive mode only).
        // 启动时执行一次剪贴板读取，若为 HTTP/HTTPS 链接则发送轻量 HEAD 请求探测是否可下载（仅交互模式）。
        bool showStartupClipboardPrivacyNotice = false;
        CancellationTokenSource? startupClipboardProbeCts = null;
        Task<string?>? startupPrefillUrlTask = null;
        Task<UpdateCheckResult?>? startupUpdateTask = null;
        UpdateCheckResult? latestUpdateResult = null;

        if (isInteractive)
        {
            if (configResult.Settings.CheckForUpdatesOnStartup)
            {
                startupUpdateTask = CheckForUpdatesInBackgroundAsync(configResult.Settings);
            }

            string? startupClipboardText = ClipboardHelper.TryGetText();
            showStartupClipboardPrivacyNotice = true;

            if (ClipboardUrlProber.TryExtractSingleHttpUrl(startupClipboardText, out string candidateUrl))
            {
                startupClipboardProbeCts = new CancellationTokenSource();
                DownloadOption probeOption = configResult.Settings.ToDownloadOption();
                startupPrefillUrlTask = ProbeDownloadableClipboardUrlAsync(
                    candidateUrl,
                    probeOption,
                    startupClipboardProbeCts.Token);
            }
        }

        // Interactive Download Center loop.
        // 无参数启动时进入交互式主循环。
        string? statusNotice = null;
        while (true)
        {
            configResult = ConsoleSettingsManager.LoadOrCreate();
            strings = ConsoleStrings.FromLanguage(configResult.Settings.Language);
            TerminalTitle.SetEnabled(configResult.Settings.EnableTerminalTitle);
            TerminalTitle.Set(TerminalTitle.FormatAppTitle());
            string saveDirectory = SaveDirectoryResolver.Resolve(configResult.Settings.SaveDirectory);

            if (startupUpdateTask != null && startupUpdateTask.IsCompleted)
            {
                latestUpdateResult = await startupUpdateTask;
                startupUpdateTask = null;
            }

            IReadOnlyList<IncompleteDownloadInfo> incompleteTasks =
                DownloadCheckpointManager.ScanIncompleteTasks(saveDirectory);

            string? currentStatusNotice = statusNotice;
            statusNotice = null;

            string? currentFooterNotice = showStartupClipboardPrivacyNotice
                ? strings.StartupClipboardPrivacyNotice
                : null;
            showStartupClipboardPrivacyNotice = false;

            Task<string?>? currentPrefillUrlTask = startupPrefillUrlTask;
            startupPrefillUrlTask = null;

            var taskBar = new DownloadCenterTaskBar(
                new HtopTaskBarItem("F2", strings.TaskBarOpenSettingsLabel, DownloadCenterAction.OpenSettings),
                new HtopTaskBarItem("F3", strings.TaskBarEditSettingsLabel, DownloadCenterAction.EditSettings),
                new HtopTaskBarItem("F4", strings.TaskBarOpenSaveDirLabel, DownloadCenterAction.OpenSaveDirectory),
                new HtopTaskBarItem("F5", strings.TaskBarHistoryLabel, DownloadCenterAction.OpenHistory),
                new HtopTaskBarItem("Ctrl+V", strings.TaskBarPasteLabel, DownloadCenterAction.Paste),
                new HtopTaskBarItem("Ctrl+Q", strings.TaskBarQuitLabel, DownloadCenterAction.Quit),
                new HtopTaskBarItem("Alt+A", strings.TaskBarAboutLabel, DownloadCenterAction.OpenAbout),
                new HtopTaskBarItem("Esc", strings.TaskBarClearLabel, DownloadCenterAction.ClearInput));

            Action renderHomeHeader = () =>
            {
                RenderDownloadCenter(
                    saveDirectory,
                    incompleteTasks,
                    strings,
                    (row, startCol, endCol, taskIndex) =>
                        taskBar.RegisterContentHitbox(row, startCol, endCol, DownloadCenterAction.ResumeTask, taskIndex),
                    latestUpdateResult);

                if (!string.IsNullOrWhiteSpace(currentStatusNotice))
                {
                    var prevFg = Console.ForegroundColor;
                    Console.ForegroundColor = ConsoleColor.DarkCyan;
                    Console.WriteLine(currentStatusNotice);
                    Console.ForegroundColor = prevFg;
                    Console.WriteLine();
                }

                WriteDownloadCenterPrompt(incompleteTasks.Count > 0, strings, taskBar.IsVtEnabled);

                WriteTaskPrompt(taskBar.IsVtEnabled);
            };

            string? currentProbingStatusText = currentPrefillUrlTask != null
                ? strings.StartupClipboardProbingPrompt
                : null;

            string? currentMouseOnboardingHint = supportsMouseInput && !UiHintsStore.HasUsedMouse()
                ? strings.MouseInteractionHint
                : null;

            DownloadCenterPromptResult promptResult = taskBar.ReadPrompt(
                renderHomeHeader,
                currentFooterNotice,
                currentPrefillUrlTask,
                currentProbingStatusText,
                currentMouseOnboardingHint);

            if (startupClipboardProbeCts != null)
            {
                try { startupClipboardProbeCts.Cancel(); } catch { }
                startupClipboardProbeCts.Dispose();
                startupClipboardProbeCts = null;
            }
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
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleSettings));
                SettingsEditorResult editorResult = SettingsEditorScreen.Show(
                    configResult.Settings,
                    configResult.FilePath,
                    strings);

                if (editorResult.Saved)
                {
                    TerminalTitle.SetEnabled(editorResult.UpdatedSettings.EnableTerminalTitle);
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
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleHistory));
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
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleAbout));
                AboutScreenResult aboutResult = AboutScreen.Show(
                    saveDirectory,
                    strings,
                    configResult.Settings,
                    latestUpdateResult,
                    r => latestUpdateResult = r);
                ClearConsoleSafe();
                if (aboutResult.Action == AboutScreenAction.DownloadUpdate &&
                    aboutResult.UpdateResult is { Action: UpdateScreenAction.DownloadAsset, DownloadUrl: { } dlUrl })
                {
                    SessionFlowOutcome outcome = await RunNewDownloadFlowAsync(
                        dlUrl,
                        configResult.Settings,
                        strings,
                        isInteractive,
                        initialExpectedHash: aboutResult.UpdateResult.ExpectedHash);
                    if (outcome == SessionFlowOutcome.QuitApp)
                    {
                        return;
                    }
                }
                continue;
            }

            if (promptResult.Action == DownloadCenterAction.ResumeTask &&
                promptResult.TaskIndex is int clickedTaskIndex &&
                clickedTaskIndex >= 0 &&
                clickedTaskIndex < incompleteTasks.Count)
            {
                IncompleteDownloadInfo selectedTask = incompleteTasks[clickedTaskIndex];
                if (!selectedTask.IsIntegrityValid)
                {
                    var prevFg = Console.ForegroundColor;
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine(strings.TamperedTaskSkippedNotice(
                        selectedTask.FileName,
                        selectedTask.ValidationError ?? "Invalid signature"));
                    Console.ForegroundColor = prevFg;
                    if (isInteractive)
                    {
                        WaitAnyKeyAndClear(strings);
                    }
                    continue;
                }

                SessionFlowOutcome outcome = await RunResumedDownloadFlowAsync(
                    selectedTask,
                    configResult.Settings,
                    strings,
                    isInteractive);
                if (outcome == SessionFlowOutcome.QuitApp)
                {
                    return;
                }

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
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleAbout));
                AboutScreenResult aboutResult = AboutScreen.Show(
                    saveDirectory,
                    strings,
                    configResult.Settings,
                    latestUpdateResult,
                    r => latestUpdateResult = r);
                ClearConsoleSafe();
                if (aboutResult.Action == AboutScreenAction.DownloadUpdate &&
                    aboutResult.UpdateResult is { Action: UpdateScreenAction.DownloadAsset, DownloadUrl: { } dlUrl })
                {
                    SessionFlowOutcome outcome = await RunNewDownloadFlowAsync(
                        dlUrl,
                        configResult.Settings,
                        strings,
                        isInteractive,
                        initialExpectedHash: aboutResult.UpdateResult.ExpectedHash);
                    if (outcome == SessionFlowOutcome.QuitApp)
                    {
                        return;
                    }
                }
                continue;
            }

            if (input.Equals("update", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("check-update", StringComparison.OrdinalIgnoreCase))
            {
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleUpdate));
                UpdateScreenResult updateResult = UpdateScreen.Show(
                    configResult.Settings,
                    strings,
                    latestUpdateResult,
                    onResultUpdated: r => latestUpdateResult = r);
                ClearConsoleSafe();
                if (updateResult.Action == UpdateScreenAction.DownloadAsset &&
                    !string.IsNullOrWhiteSpace(updateResult.DownloadUrl))
                {
                    SessionFlowOutcome outcome = await RunNewDownloadFlowAsync(
                        updateResult.DownloadUrl,
                        configResult.Settings,
                        strings,
                        isInteractive,
                        initialExpectedHash: updateResult.ExpectedHash);
                    if (outcome == SessionFlowOutcome.QuitApp)
                    {
                        return;
                    }
                }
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

        TerminalTitle.Restore();
    }

    private static async Task<UpdateCheckResult?> CheckForUpdatesInBackgroundAsync(ConsoleAppSettings settings)
    {
        try
        {
            var checker = new GitHubUpdateChecker();
            return await checker.CheckAsync(
                settings,
                forceRefresh: false,
                timeout: GitHubUpdateChecker.StartupTimeout).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ProbeDownloadableClipboardUrlAsync(
        string candidateUrl,
        DownloadOption option,
        CancellationToken cancellationToken)
    {
        try
        {
            bool downloadable = await ClipboardUrlProber.IsDownloadableAsync(
                candidateUrl,
                option,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return downloadable ? candidateUrl : null;
        }
        catch
        {
            return null;
        }
    }

}
