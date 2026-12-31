using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Updates;

namespace SuperDownload.ConsoleApp.UI
{
    public enum AboutScreenAction
    {
        Back = 0,
        DownloadUpdate = 1
    }

    public sealed record AboutScreenResult(
        AboutScreenAction Action,
        UpdateScreenResult? UpdateResult = null);

    /// <summary>
    /// Full-screen interactive <c>htop</c>-style About &amp; Diagnostics screen for SuperDownload.ConsoleApp.
    /// SuperDownload.ConsoleApp 独有的全屏交互式 <c>htop</c> 风格「关于与环境体检」页面。
    /// </summary>
    public static class AboutScreen
    {
        internal const string ActionCopy = "copy";
        internal const string ActionToggleDeps = "toggle-deps";
        internal const string ActionOpenLogs = "open-logs";
        internal const string ActionOpenConfig = "open-config";
        internal const string ActionOpenDownloads = "open-downloads";
        internal const string ActionOpenRepo = "open-repo";
        internal const string ActionOpenIssues = "open-issues";
        internal const string ActionCheckUpdates = "check-updates";
        internal const string ActionBack = "back";

        internal const string ActionTabAll = "tab-all";
        internal const string ActionTabIdentity = "tab-identity";
        internal const string ActionTabRuntime = "tab-runtime";
        internal const string ActionTabHardware = "tab-hardware";
        internal const string ActionTabTerminal = "tab-terminal";
        internal const string ActionTabDirectories = "tab-directories";
        internal const string ActionTabOpenSource = "tab-open-source";
        internal const string ActionTabDependencies = "tab-dependencies";

        private static readonly string[] TabOrder =
        [
            ActionTabAll,
            ActionTabIdentity,
            ActionTabRuntime,
            ActionTabHardware,
            ActionTabTerminal,
            ActionTabDirectories,
            ActionTabOpenSource,
            ActionTabDependencies
        ];

        internal const string FolderIcon = "[↗]";
        internal const string RepoIcon = "[↗]";
        internal const string IssueIcon = "↗";

        internal readonly record struct ContentHitbox(
            int LineIndex,
            int StartCol,
            int EndColExclusive,
            string ActionId);

        internal delegate bool OpenFolderDelegate(string? path, bool createIfMissing, out string? error);
        internal delegate bool OpenUrlDelegate(string? url, out string? error);

        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseMoveEvent(ConsoleMouseMove Move) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        internal sealed class ScreenState
        {
            public string ActiveTab { get; set; } = ActionTabAll;
            public bool ShowTransitiveDeps { get; set; }
            public int ScrollOffset { get; set; }
            public int TotalLines { get; set; }
            public int ViewportRows { get; set; } = 1;
            public int ContentStartRow { get; set; } = 2;
            public int LastWindowTop { get; set; }
            public int TopBarStartRow { get; set; } = 1;
            public string? StatusMessage { get; set; }
            public Rgb StatusColor { get; set; } = UIColors.Cyan;
            public int BottomBarStartRow { get; set; }
            public string? HoveredBarActionId { get; set; }
            public string? HoveredTopTabActionId { get; set; }
            public IReadOnlyList<HtopHitbox> TopBarHitboxes { get; set; } = Array.Empty<HtopHitbox>();
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
            public IReadOnlyList<ContentHitbox> ContentHitboxes { get; set; } = Array.Empty<ContentHitbox>();
            public UpdateCheckResult? UpdateResult { get; set; }
            public bool OpenUpdatesRequested { get; set; }
        }

        /// <summary>
        /// Displays the About &amp; Diagnostics screen until the user exits back to the Download Center
        /// or requests downloading an application update.
        /// 显示「关于与环境体检」页面，直到用户返回下载中心主页或选择下载应用更新。
        /// </summary>
        public static AboutScreenResult Show(
            string downloadDirectory,
            ConsoleStrings strings,
            ConsoleAppSettings? settings = null,
            UpdateCheckResult? initialUpdateResult = null,
            Action<UpdateCheckResult>? onUpdateResultUpdated = null)
        {
            ArgumentNullException.ThrowIfNull(strings);

            AboutInfoSnapshot info = AboutInfoProvider.Collect(downloadDirectory);

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                Console.WriteLine(AboutInfoProvider.FormatDiagnosticReport(info, strings, includeTransitive: false));
                return new AboutScreenResult(AboutScreenAction.Back);
            }

            ConsoleAppSettings effectiveSettings = settings ?? ConsoleSettingsManager.LoadOrCreate().Settings;
            var state = new ScreenState
            {
                UpdateResult = initialUpdateResult
            };

            while (true)
            {
                state.OpenUpdatesRequested = false;
                RunInteractiveSession(info, state, strings);

                if (state.OpenUpdatesRequested)
                {
                    state.OpenUpdatesRequested = false;
                    UpdateScreenResult updateResult = UpdateScreen.Show(
                        effectiveSettings,
                        strings,
                        state.UpdateResult,
                        onResultUpdated: r =>
                        {
                            state.UpdateResult = r;
                            onUpdateResultUpdated?.Invoke(r);
                        });

                    if (updateResult.Action == UpdateScreenAction.DownloadAsset)
                    {
                        return new AboutScreenResult(AboutScreenAction.DownloadUpdate, updateResult);
                    }

                    continue;
                }

                return new AboutScreenResult(AboutScreenAction.Back);
            }
        }

        private static void RunInteractiveSession(AboutInfoSnapshot info, ScreenState state, ConsoleStrings strings)
        {

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
            input.MouseMoved += m => TryAddEvent(events, new MouseMoveEvent(m));
            input.MouseWheelScrolled += w => TryAddEvent(events, new WheelScreenEvent(w));
            input.Resized += (w, h) => TryAddEvent(events, new ResizeScreenEvent(w, h));

            bool previousCursorVisible = true;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    previousCursorVisible = Console.CursorVisible;
                }

                Console.CursorVisible = false;
            }
            catch
            {
                // Ignore cursor visibility errors.
            }

            input.Start();

            using IDisposable altScreen = AnsiWriter.EnterAlternateScreen();
            try
            {
                ClearConsoleSafe();
                Render(info, state, strings);

                ScreenEvent? pendingEvent = null;
                while (true)
                {
                    ScreenEvent ev = pendingEvent ?? events.Take();
                    pendingEvent = null;

                    if (ev is ResizeScreenEvent)
                    {
                        while (events.TryTake(out ScreenEvent? nextEv))
                        {
                            if (nextEv is ResizeScreenEvent)
                            {
                                continue;
                            }

                            pendingEvent = nextEv;
                            break;
                        }

                        ClearConsoleSafe();
                        Render(info, state, strings);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        int delta = wheelEv.Wheel.Delta > 0 ? -2 : 2;
                        state.ScrollOffset = ClampScroll(state.ScrollOffset + delta, state.TotalLines, state.ViewportRows);
                        Render(info, state, strings);
                        continue;
                    }

                    if (ev is MouseMoveEvent moveEv)
                    {
                        ConsoleMouseMove latestMove = moveEv.Move;
                        while (events.TryTake(out ScreenEvent? nextEv))
                        {
                            if (nextEv is MouseMoveEvent nextMove)
                            {
                                latestMove = nextMove.Move;
                                continue;
                            }

                            pendingEvent = nextEv;
                            break;
                        }

                        string? nextHoveredBar = HtopBar.HitTest(state.Hitboxes, state.BottomBarStartRow, latestMove.X, latestMove.Y, state.LastWindowTop);
                        string? nextHoveredTopTab = HtopBar.HitTest(state.TopBarHitboxes, state.TopBarStartRow, latestMove.X, latestMove.Y, state.LastWindowTop);
                        if (!string.Equals(nextHoveredBar, state.HoveredBarActionId, StringComparison.Ordinal) ||
                            !string.Equals(nextHoveredTopTab, state.HoveredTopTabActionId, StringComparison.Ordinal))
                        {
                            state.HoveredBarActionId = nextHoveredBar;
                            state.HoveredTopTabActionId = nextHoveredTopTab;
                            Render(info, state, strings);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        if (!mouseEv.Click.IsLeftButton)
                        {
                            continue;
                        }

                        if (TryHitTestBar(mouseEv.Click.X, mouseEv.Click.Y, state.TopBarStartRow, state.TopBarHitboxes, out string actionId) ||
                            TryHitTestBottomBar(mouseEv.Click.X, mouseEv.Click.Y, state, out actionId) ||
                            TryHitTestContent(
                                mouseEv.Click.X,
                                mouseEv.Click.Y,
                                state.LastWindowTop,
                                state.ContentStartRow,
                                state.ViewportRows,
                                state.ScrollOffset,
                                state.ContentHitboxes,
                                out actionId))
                        {
                            if (ExecuteAction(actionId, info, state, strings))
                            {
                                return;
                            }

                            Render(info, state, strings);
                        }

                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        if (HandleKeyPress(keyEv.Key, info, state, strings))
                        {
                            return;
                        }

                        Render(info, state, strings);
                    }
                }
            }
            finally
            {
                try
                {
                    Console.ResetColor();
                    Console.CursorVisible = previousCursorVisible;
                }
                catch
                {
                    // Ignore restore errors.
                }

                ClearConsoleSafe();
            }
        }

        private static bool HandleKeyPress(
            ConsoleKeyEvent key,
            AboutInfoSnapshot info,
            ScreenState state,
            ConsoleStrings strings)
        {
            switch (key.ConsoleKey)
            {
                case ConsoleKey.Escape:
                case ConsoleKey.Q:
                case ConsoleKey.Enter:
                case ConsoleKey.Backspace:
                    return true;

                case ConsoleKey.D0:
                case ConsoleKey.NumPad0:
                    return ExecuteAction(ActionTabAll, info, state, strings);

                case ConsoleKey.D1:
                case ConsoleKey.NumPad1:
                    return ExecuteAction(ActionTabIdentity, info, state, strings);

                case ConsoleKey.D2:
                case ConsoleKey.NumPad2:
                    return ExecuteAction(ActionTabRuntime, info, state, strings);

                case ConsoleKey.D3:
                case ConsoleKey.NumPad3:
                    return ExecuteAction(ActionTabHardware, info, state, strings);

                case ConsoleKey.D4:
                case ConsoleKey.NumPad4:
                    return ExecuteAction(ActionTabTerminal, info, state, strings);

                case ConsoleKey.D5:
                case ConsoleKey.NumPad5:
                    return ExecuteAction(ActionTabDirectories, info, state, strings);

                case ConsoleKey.D6:
                case ConsoleKey.NumPad6:
                    return ExecuteAction(ActionTabOpenSource, info, state, strings);

                case ConsoleKey.D7:
                case ConsoleKey.NumPad7:
                    return ExecuteAction(ActionTabDependencies, info, state, strings);

                case ConsoleKey.LeftArrow:
                    SwitchTabByDelta(state, -1);
                    return false;

                case ConsoleKey.RightArrow:
                    SwitchTabByDelta(state, 1);
                    return false;

                case ConsoleKey.Tab:
                    SwitchTabByDelta(state, key.Shift ? -1 : 1);
                    return false;

                case ConsoleKey.C:
                    return ExecuteAction(ActionCopy, info, state, strings);

                case ConsoleKey.T:
                    return ExecuteAction(ActionToggleDeps, info, state, strings);

                case ConsoleKey.L:
                    return ExecuteAction(ActionOpenLogs, info, state, strings);

                case ConsoleKey.O:
                    return ExecuteAction(ActionOpenConfig, info, state, strings);

                case ConsoleKey.U:
                    return ExecuteAction(ActionCheckUpdates, info, state, strings);

                case ConsoleKey.UpArrow:
                case ConsoleKey.K:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset - 1, state.TotalLines, state.ViewportRows);
                    return false;

                case ConsoleKey.DownArrow:
                case ConsoleKey.J:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset + 1, state.TotalLines, state.ViewportRows);
                    return false;

                case ConsoleKey.PageUp:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset - Math.Max(1, state.ViewportRows - 2), state.TotalLines, state.ViewportRows);
                    return false;

                case ConsoleKey.PageDown:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset + Math.Max(1, state.ViewportRows - 2), state.TotalLines, state.ViewportRows);
                    return false;

                case ConsoleKey.Home:
                    state.ScrollOffset = 0;
                    return false;

                case ConsoleKey.End:
                    state.ScrollOffset = ClampScroll(state.TotalLines, state.TotalLines, state.ViewportRows);
                    return false;

                default:
                    return false;
            }
        }

        internal static bool ExecuteAction(
            string actionId,
            AboutInfoSnapshot info,
            ScreenState state,
            ConsoleStrings strings,
            OpenFolderDelegate? openFolder = null,
            OpenUrlDelegate? openUrl = null)
        {
            OpenFolderDelegate folderOpener = openFolder ?? ShellLauncher.OpenFolder;
            OpenUrlDelegate urlOpener = openUrl ?? ShellLauncher.OpenUrl;

            switch (actionId)
            {
                case ActionBack:
                    return true;

                case ActionCopy:
                    {
                        string report = AboutInfoProvider.FormatDiagnosticReport(info, strings, state.ShowTransitiveDeps);
                        bool copied = ClipboardHelper.TrySetText(report);
                        state.StatusMessage = copied ? strings.AboutCopiedNotice : strings.AboutCopyFailedNotice;
                        state.StatusColor = copied ? UIColors.Green : UIColors.Yellow;
                        return false;
                    }

                case ActionToggleDeps:
                    if (info.TransitiveDependencies.Count > 0)
                    {
                        state.ShowTransitiveDeps = !state.ShowTransitiveDeps;
                    }
                    return false;

                case ActionOpenLogs:
                    OpenDirectoryWithStatus(info.LogsDirectory, state, strings, folderOpener);
                    return false;

                case ActionOpenConfig:
                    OpenDirectoryWithStatus(info.ConfigDirectory, state, strings, folderOpener);
                    return false;

                case ActionOpenDownloads:
                    OpenDirectoryWithStatus(info.DownloadDirectory, state, strings, folderOpener);
                    return false;

                case ActionOpenRepo:
                    OpenUrlWithStatus(AboutInfoProvider.RepositoryUrl, state, strings, urlOpener);
                    return false;

                case ActionOpenIssues:
                    OpenUrlWithStatus(AboutInfoProvider.IssuesUrl, state, strings, urlOpener);
                    return false;

                case ActionCheckUpdates:
                    state.OpenUpdatesRequested = true;
                    return true;

                case ActionTabAll:
                case ActionTabIdentity:
                case ActionTabRuntime:
                case ActionTabHardware:
                case ActionTabTerminal:
                case ActionTabDirectories:
                case ActionTabOpenSource:
                case ActionTabDependencies:
                    SelectTab(state, actionId);
                    return false;

                default:
                    return false;
            }
        }

        internal static void SelectTab(ScreenState state, string tabActionId)
        {
            // Clicking an already active single-section tab toggles back to All view for convenience.
            if (!string.Equals(tabActionId, ActionTabAll, StringComparison.Ordinal) &&
                string.Equals(state.ActiveTab, tabActionId, StringComparison.Ordinal))
            {
                state.ActiveTab = ActionTabAll;
            }
            else
            {
                state.ActiveTab = tabActionId;
            }

            state.ScrollOffset = 0;
        }

        internal static void SwitchTabByDelta(ScreenState state, int delta)
        {
            int currentIndex = Array.IndexOf(TabOrder, state.ActiveTab);
            if (currentIndex < 0)
            {
                currentIndex = 0;
            }

            int nextIndex = (currentIndex + delta) % TabOrder.Length;
            if (nextIndex < 0)
            {
                nextIndex += TabOrder.Length;
            }

            state.ActiveTab = TabOrder[nextIndex];
            state.ScrollOffset = 0;
        }

        private static void OpenDirectoryWithStatus(
            string directoryPath,
            ScreenState state,
            ConsoleStrings strings,
            OpenFolderDelegate openFolder)
        {
            if (openFolder(directoryPath, createIfMissing: true, out string? error))
            {
                state.StatusMessage = strings.AboutOpenedDirNotice(directoryPath);
                state.StatusColor = UIColors.Green;
            }
            else
            {
                state.StatusMessage = strings.AboutOpenDirFailedNotice(directoryPath, error ?? "Unknown error");
                state.StatusColor = UIColors.Red;
            }
        }

        private static void OpenUrlWithStatus(
            string url,
            ScreenState state,
            ConsoleStrings strings,
            OpenUrlDelegate openUrl)
        {
            if (openUrl(url, out string? error))
            {
                state.StatusMessage = strings.AboutOpenedUrlNotice(url);
                state.StatusColor = UIColors.Green;
            }
            else
            {
                state.StatusMessage = strings.AboutOpenUrlFailedNotice(url, error ?? "Unknown error");
                state.StatusColor = UIColors.Red;
            }
        }

        private static void Render(AboutInfoSnapshot info, ScreenState state, ConsoleStrings strings)
        {
            int width = Math.Max(40, Console.WindowWidth - 1);
            int height = Math.Max(12, Console.WindowHeight);
            int windowTop = SafeWindowTop();

            HtopItem[] topTabItems = BuildTopTabItems(strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> topTabRows = HtopBar.LayoutTabs(
                topTabItems,
                state.ActiveTab,
                width,
                out IReadOnlyList<HtopHitbox> topHitboxes,
                hoveredActionId: state.HoveredTopTabActionId);
            state.TopBarStartRow = windowTop + 1;
            state.TopBarHitboxes = topHitboxes;
            int topBarRowCount = Math.Max(1, topTabRows.Count);
            int topGap = height >= 16 ? 1 : 0;

            HtopItem[] barItems = BuildBarItems(info, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: state.HoveredBarActionId);
            state.Hitboxes = hitboxes;

            int barRowCount = Math.Max(1, barRows.Count);
            int statusRowCount = string.IsNullOrWhiteSpace(state.StatusMessage) ? 0 : 1;
            int contentStartRow = 1 + topBarRowCount + topGap;
            int contentBottomExclusive = Math.Max(contentStartRow + 1, height - barRowCount - statusRowCount);
            int viewportRows = Math.Max(1, contentBottomExclusive - contentStartRow);

            List<IReadOnlyList<ColoredSegment>> lines = BuildContentLines(
                info,
                state,
                strings,
                width,
                height,
                out IReadOnlyList<ContentHitbox> contentHitboxes);
            state.TotalLines = lines.Count;
            state.ViewportRows = viewportRows;
            state.ContentStartRow = contentStartRow;
            state.LastWindowTop = windowTop;
            state.ContentHitboxes = contentHitboxes;
            state.ScrollOffset = ClampScroll(state.ScrollOffset, state.TotalLines, viewportRows);

            // Title bar
            AnsiWriter.WriteAt(0, windowTop, HtopBar.Title(strings.AboutScreenTitle, width), width, padRight: true);

            // Top htop section tab bar
            for (int i = 0; i < topTabRows.Count; i++)
            {
                AnsiWriter.WriteAt(0, windowTop + 1 + i, topTabRows[i], width, padRight: true);
            }

            if (topGap > 0)
            {
                AnsiWriter.ClearRow(windowTop + 1 + topBarRowCount, width);
            }

            // Content lines
            for (int row = 0; row < viewportRows; row++)
            {
                int targetRow = windowTop + contentStartRow + row;
                int lineIndex = state.ScrollOffset + row;
                if (lineIndex < lines.Count)
                {
                    AnsiWriter.WriteAt(0, targetRow, lines[lineIndex], width, padRight: true);
                }
                else
                {
                    AnsiWriter.ClearRow(targetRow, width);
                }
            }

            // Optional status notice row
            if (statusRowCount > 0)
            {
                int statusRow = windowTop + height - barRowCount - 1;
                string statusText = TextWidth.Fit($" {state.StatusMessage}", width, padRight: true);
                AnsiWriter.WriteAt(
                    0,
                    statusRow,
                    [new ColoredSegment(statusText, state.StatusColor, StatusNoticeBg, Bold: false, FallbackFg: AnsiWriter.ApproximateConsoleColor(state.StatusColor), FallbackBg: ConsoleColor.DarkBlue)],
                    width,
                    padRight: true);
            }

            // Bottom htop bar
            int barStartRow = windowTop + height - barRowCount;
            state.BottomBarStartRow = barStartRow;
            for (int i = 0; i < barRows.Count; i++)
            {
                AnsiWriter.WriteAt(0, barStartRow + i, barRows[i], width, padRight: true);
            }
        }

        internal static HtopItem[] BuildTopTabItems(ConsoleStrings strings)
        {
            return
            [
                new("0", strings.AboutSectionAll, ActionTabAll),
                new("1", strings.AboutSectionIdentity, ActionTabIdentity),
                new("2", strings.AboutSectionRuntimeShort, ActionTabRuntime),
                new("3", strings.AboutSectionHardwareShort, ActionTabHardware),
                new("4", strings.AboutSectionTerminalShort, ActionTabTerminal),
                new("5", strings.AboutSectionDirectoriesShort, ActionTabDirectories),
                new("6", strings.AboutSectionOpenSource, ActionTabOpenSource),
                new("7", strings.AboutSectionDependenciesShort, ActionTabDependencies)
            ];
        }

        private static HtopItem[] BuildBarItems(AboutInfoSnapshot info, ScreenState state, ConsoleStrings strings)
        {
            var items = new List<HtopItem>(5)
            {
                new("C", strings.AboutBarCopyReport, ActionCopy)
            };

            if (info.TransitiveDependencies.Count > 0)
            {
                items.Add(new("T", state.ShowTransitiveDeps ? strings.AboutBarDirectDeps : strings.AboutBarShowAllDeps, ActionToggleDeps));
            }

            items.Add(new("L", strings.AboutBarOpenLogs, ActionOpenLogs));
            items.Add(new("O", strings.AboutBarOpenConfig, ActionOpenConfig));
            items.Add(new("U", strings.AboutUpdateKey, ActionCheckUpdates));
            items.Add(new("Esc", strings.AboutBarBack, ActionBack));
            return items.ToArray();
        }

        internal static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            AboutInfoSnapshot info,
            ScreenState state,
            ConsoleStrings strings,
            int width,
            int height,
            out IReadOnlyList<ContentHitbox> contentHitboxes)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>(48);
            var hitboxes = new List<ContentHitbox>(8);
            int labelWidth = strings.IsZh ? 6 : 10;

            void AddBlank() => lines.Add(Array.Empty<ColoredSegment>());

            void AddSection(string title)
            {
                string prefix = $"── {title} ";
                int prefixCols = TextWidth.Measure(prefix);
                int dashCount = Math.Max(4, Math.Min(width - 2, 72) - prefixCols);
                lines.Add(
                [
                    new ColoredSegment($"  {prefix}", UIColors.HtopCyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(new string('─', dashCount), UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                ]);
            }

            void AddRow(string label, string value, Rgb valueColor, ConsoleColor fallbackFg)
            {
                string paddedLabel = TextWidth.Fit(label, labelWidth, padRight: true);
                lines.Add(
                [
                    new ColoredSegment($"  {paddedLabel} ", UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(": ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(value, valueColor, null, Bold: false, FallbackFg: fallbackFg)
                ]);
            }

            void AddWrappedRow(string label, string value, Rgb valueColor, ConsoleColor fallbackFg)
            {
                int prefixCols = labelWidth + 5;
                int maxValueCols = Math.Max(16, width - prefixCols - 1);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(value, maxValueCols);
                if (wrapped.Count == 0)
                {
                    AddRow(label, string.Empty, valueColor, fallbackFg);
                    return;
                }

                AddRow(label, wrapped[0], valueColor, fallbackFg);
                string continuationIndent = new(' ', prefixCols);
                for (int i = 1; i < wrapped.Count; i++)
                {
                    lines.Add(
                    [
                        new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(wrapped[i], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                    ]);
                }
            }

            void AddMultiValueRow(string label, IReadOnlyList<string> values, Rgb valueColor, ConsoleColor fallbackFg)
            {
                if (values.Count == 0)
                {
                    AddRow(label, strings.AboutHardwareUnknown, UIColors.DarkGray, ConsoleColor.DarkGray);
                    return;
                }

                AddRow(label, values[0], valueColor, fallbackFg);
                string continuationIndent = new(' ', labelWidth + 5);
                for (int i = 1; i < values.Count; i++)
                {
                    lines.Add(
                    [
                        new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(values[i], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                    ]);
                }
            }

            void AddDeviceRows(string label, IReadOnlyList<HardwareDeviceEntry> devices)
            {
                if (devices.Count == 0)
                {
                    AddRow(label, strings.AboutHardwareUnknown, UIColors.DarkGray, ConsoleColor.DarkGray);
                    return;
                }

                (Rgb firstRgb, ConsoleColor firstFallback) = devices[0].IsActive
                    ? (UIColors.Green, ConsoleColor.Green)
                    : (UIColors.Gray, ConsoleColor.Gray);
                AddRow(label, devices[0].Name, firstRgb, firstFallback);

                string continuationIndent = new(' ', labelWidth + 5);
                for (int i = 1; i < devices.Count; i++)
                {
                    (Rgb rgb, ConsoleColor fallback) = devices[i].IsActive
                        ? (UIColors.Green, ConsoleColor.Green)
                        : (UIColors.Gray, ConsoleColor.Gray);
                    lines.Add(
                    [
                        new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(devices[i].Name, rgb, null, Bold: false, FallbackFg: fallback)
                    ]);
                }
            }

            void AddCapabilityBadgesRow(
                string label,
                IReadOnlyList<AboutInfoProvider.TerminalCapabilityBadge> badges)
            {
                string paddedLabel = TextWidth.Fit(label, labelWidth, padRight: true);
                string continuationIndent = new(' ', labelWidth + 5);
                int prefixCols = labelWidth + 5;
                int maxRowCols = Math.Max(prefixCols + 16, width - 1);

                List<ColoredSegment> currentRow =
                [
                    new ColoredSegment($"  {paddedLabel} ", UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(": ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                ];
                int currentCols = prefixCols;
                bool isFirstBadgeOnRow = true;

                foreach (AboutInfoProvider.TerminalCapabilityBadge badge in badges)
                {
                    string text = $"{badge.Icon} {badge.Label}";
                    int sepCols = isFirstBadgeOnRow ? 0 : 2;
                    int badgeCols = TextWidth.Measure(text);

                    if (!isFirstBadgeOnRow && currentCols + sepCols + badgeCols > maxRowCols)
                    {
                        lines.Add(currentRow);
                        currentRow =
                        [
                            new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                        ];
                        currentCols = prefixCols;
                        isFirstBadgeOnRow = true;
                        sepCols = 0;
                    }

                    if (!isFirstBadgeOnRow)
                    {
                        currentRow.Add(new ColoredSegment("  ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                        currentCols += 2;
                    }

                    (Rgb rgb, ConsoleColor fallback) = badge.Support switch
                    {
                        TerminalCapabilitySupport.Supported => (UIColors.Green, ConsoleColor.Green),
                        TerminalCapabilitySupport.Limited => (UIColors.Yellow, ConsoleColor.Yellow),
                        _ => (UIColors.Red, ConsoleColor.Red)
                    };

                    currentRow.Add(new ColoredSegment(text, rgb, null, Bold: false, FallbackFg: fallback));
                    currentCols += badgeCols;
                    isFirstBadgeOnRow = false;
                }

                lines.Add(currentRow);

                // Explain any limited (yellow/orange) or unsupported (red) capability right below the badges row.
                int detailMaxCols = Math.Max(16, maxRowCols - prefixCols);
                foreach (AboutInfoProvider.TerminalCapabilityBadge badge in badges)
                {
                    if (badge.Support == TerminalCapabilitySupport.Supported || string.IsNullOrWhiteSpace(badge.Reason))
                    {
                        continue;
                    }

                    (Rgb badgeRgb, ConsoleColor badgeFallback) = badge.Support == TerminalCapabilitySupport.Limited
                        ? (UIColors.Yellow, ConsoleColor.Yellow)
                        : (UIColors.Red, ConsoleColor.Red);

                    string badgePrefix = $"{badge.Icon} {badge.Label}: ";
                    int badgePrefixCols = TextWidth.Measure(badgePrefix);
                    int firstLineReasonCols = Math.Max(12, detailMaxCols - badgePrefixCols);
                    IReadOnlyList<string> wrappedFirst = TextWidth.Wrap(badge.Reason, firstLineReasonCols);

                    if (wrappedFirst.Count == 0)
                    {
                        continue;
                    }

                    lines.Add(
                    [
                        new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(badgePrefix, badgeRgb, null, Bold: false, FallbackFg: badgeFallback),
                        new ColoredSegment(wrappedFirst[0], UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray)
                    ]);

                    string wrappedIndent = continuationIndent + new string(' ', Math.Min(badgePrefixCols, 24));
                    for (int i = 1; i < wrappedFirst.Count; i++)
                    {
                        lines.Add(
                        [
                            new ColoredSegment(wrappedIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(wrappedFirst[i], UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray)
                        ]);
                    }
                }
            }

            bool ShowSection(string tabActionId) =>
                string.Equals(state.ActiveTab, ActionTabAll, StringComparison.Ordinal) ||
                string.Equals(state.ActiveTab, tabActionId, StringComparison.Ordinal);

            void AddSectionGapIfNeeded()
            {
                if (lines.Count > 0)
                {
                    AddBlank();
                }
            }

            // 1. Identity
            if (ShowSection(ActionTabIdentity))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionIdentity);
                AddWrappedRow(strings.AboutLabelProject, $"{info.ProjectName} - {strings.AboutTagline}", UIColors.White, ConsoleColor.White);
                AddWrappedRow(strings.AboutLabelEngine, strings.AboutEngineDescription, UIColors.Cyan, ConsoleColor.Cyan);
                string versionDisplay = info.Version;
                Rgb versionColor = UIColors.Green;
                ConsoleColor versionFallback = ConsoleColor.Green;
                if (state.UpdateResult is { IsUpdateAvailable: true, LatestVersion: { } latestVer })
                {
                    versionDisplay = $"{info.Version}  ({strings.AboutUpdateBadgeNew(latestVer.ToDisplayString())})";
                    versionColor = UIColors.Yellow;
                    versionFallback = ConsoleColor.Yellow;
                }
                else if (state.UpdateResult is { Status: UpdateCheckStatus.UpToDate })
                {
                    versionDisplay = $"{info.Version}  ({strings.AboutUpdateBadgeLatest})";
                }
                AddRow(strings.AboutLabelVersion, versionDisplay, versionColor, versionFallback);
                AddWrappedRow(strings.AboutLabelAuthor, info.Copyright, UIColors.White, ConsoleColor.White);
            }

            // 2. Runtime & Environment
            if (ShowSection(ActionTabRuntime))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionRuntime);
                AddRow(strings.AboutLabelDotNet, info.DotNetDescription, UIColors.White, ConsoleColor.White);
                AddRow(strings.AboutLabelOs, $"{info.OsDescription} ({info.Architecture})", UIColors.White, ConsoleColor.White);
                AddRow(strings.AboutLabelDeployment, info.DeploymentMode, UIColors.Yellow, ConsoleColor.Yellow);
            }

            // 3. Hardware Specs
            if (ShowSection(ActionTabHardware))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionHardware);
                AddMultiValueRow(strings.AboutLabelCpu, info.Hardware.CpuNames, UIColors.Green, ConsoleColor.Green);
                AddRow(strings.AboutLabelMemory, info.Hardware.Memory.FormatDisplay(strings.AboutHardwareUnknown), UIColors.Blue, ConsoleColor.Blue);
                AddDeviceRows(strings.AboutLabelGpu, info.Hardware.GpuDevices);
                AddDeviceRows(strings.AboutLabelNic, info.Hardware.NicDevices);
            }

            // 4. Terminal Capabilities
            if (ShowSection(ActionTabTerminal))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionTerminal);
                int liveCols = width + 1;
                string terminalSummary = AboutInfoProvider.FormatTerminalSummary(info.Terminal, strings, liveCols, height);
                (Rgb termRgb, ConsoleColor termFallback) = info.Terminal.IsInteractive
                    ? (UIColors.White, ConsoleColor.White)
                    : (UIColors.DarkGray, ConsoleColor.DarkGray);
                AddRow(strings.AboutLabelTerminal, terminalSummary, termRgb, termFallback);

                string colorSummary = AboutInfoProvider.FormatColorSummary(info.Terminal, strings);
                (Rgb colorRgb, ConsoleColor colorFallback) = info.Terminal.ColorLevel switch
                {
                    TerminalColorLevel.TrueColor24Bit => (UIColors.Green, ConsoleColor.Green),
                    TerminalColorLevel.Palette256 => (UIColors.Cyan, ConsoleColor.Cyan),
                    TerminalColorLevel.Ansi16 => (UIColors.Yellow, ConsoleColor.Yellow),
                    _ => (UIColors.DarkGray, ConsoleColor.DarkGray)
                };
                AddRow(strings.AboutLabelColor, colorSummary, colorRgb, colorFallback);
                AddCapabilityBadgesRow(strings.AboutLabelFeatures, AboutInfoProvider.BuildCapabilityBadges(info.Terminal, strings));
            }

            void AddWrappedPathRow(
                string label,
                string path,
                string actionId,
                string actionIcon,
                Rgb valueColor,
                ConsoleColor fallbackFg,
                string? suffixHint = null)
            {
                int prefixCols = labelWidth + 5;
                int maxValueCols = Math.Max(16, width - prefixCols - 1);
                string paddedLabel = TextWidth.Fit(label, labelWidth, padRight: true);
                string continuationIndent = new(' ', prefixCols);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(path, maxValueCols);
                if (wrapped.Count == 0)
                {
                    wrapped = [string.Empty];
                }

                int iconCols = TextWidth.Measure(actionIcon);

                for (int i = 0; i < wrapped.Count; i++)
                {
                    bool isFirst = i == 0;
                    bool isLast = i == wrapped.Count - 1;

                    List<ColoredSegment> row = isFirst
                        ? [
                            new ColoredSegment($"  {paddedLabel} ", UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                            new ColoredSegment(": ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(wrapped[i], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                          ]
                        : [
                            new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(wrapped[i], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                          ];

                    if (!isLast)
                    {
                        lines.Add(row);
                        continue;
                    }

                    int textCols = TextWidth.Measure(wrapped[i]);
                    int sepCols = textCols > 0 ? 1 : 0;

                    if (textCols + sepCols + iconCols <= maxValueCols)
                    {
                        if (sepCols > 0)
                        {
                            row.Add(new ColoredSegment(" ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                        }

                        int iconStartCol = prefixCols + textCols + sepCols;
                        row.Add(new ColoredSegment(actionIcon, UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan));
                        hitboxes.Add(new ContentHitbox(lines.Count, iconStartCol, iconStartCol + iconCols, actionId));

                        int usedCols = textCols + sepCols + iconCols;
                        if (!string.IsNullOrWhiteSpace(suffixHint))
                        {
                            int hintCols = TextWidth.Measure(suffixHint);
                            if (usedCols + 1 + hintCols <= maxValueCols)
                            {
                                row.Add(new ColoredSegment($" {suffixHint}", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                                suffixHint = null;
                            }
                        }

                        lines.Add(row);
                    }
                    else
                    {
                        lines.Add(row);
                        var iconRow = new List<ColoredSegment>
                        {
                            new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(actionIcon, UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan)
                        };
                        hitboxes.Add(new ContentHitbox(lines.Count, prefixCols, prefixCols + iconCols, actionId));

                        if (!string.IsNullOrWhiteSpace(suffixHint))
                        {
                            int hintCols = TextWidth.Measure(suffixHint);
                            if (iconCols + 1 + hintCols <= maxValueCols)
                            {
                                iconRow.Add(new ColoredSegment($" {suffixHint}", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                                suffixHint = null;
                            }
                        }

                        lines.Add(iconRow);
                    }
                }

                if (!string.IsNullOrWhiteSpace(suffixHint))
                {
                    foreach (string hintLine in TextWidth.Wrap(suffixHint, maxValueCols))
                    {
                        lines.Add(
                        [
                            new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(hintLine, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                        ]);
                    }
                }
            }

            void AddActionButtonsRow(IReadOnlyList<(string Icon, string Label, string ActionId, Rgb Color, ConsoleColor Fallback)> buttons)
            {
                int prefixCols = labelWidth + 5;
                int maxRowCols = Math.Max(prefixCols + 16, width - 1);
                string continuationIndent = new(' ', prefixCols);

                List<ColoredSegment> currentRow =
                [
                    new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                ];
                int currentCols = prefixCols;
                bool isFirstOnRow = true;

                foreach (var btn in buttons)
                {
                    string text = $"[{btn.Icon} {btn.Label}]";
                    int btnCols = TextWidth.Measure(text);
                    int sepCols = isFirstOnRow ? 0 : 3;

                    if (!isFirstOnRow && currentCols + sepCols + btnCols > maxRowCols)
                    {
                        lines.Add(currentRow);
                        currentRow =
                        [
                            new ColoredSegment(continuationIndent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                        ];
                        currentCols = prefixCols;
                        isFirstOnRow = true;
                        sepCols = 0;
                    }

                    if (!isFirstOnRow)
                    {
                        currentRow.Add(new ColoredSegment("   ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray));
                        currentCols += 3;
                    }

                    int startCol = currentCols;
                    currentRow.Add(new ColoredSegment(text, btn.Color, null, Bold: true, FallbackFg: btn.Fallback));
                    hitboxes.Add(new ContentHitbox(lines.Count, startCol, startCol + btnCols, btn.ActionId));
                    currentCols += btnCols;
                    isFirstOnRow = false;
                }

                lines.Add(currentRow);
            }

            // 5. Key Directories
            if (ShowSection(ActionTabDirectories))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionDirectories);
                AddWrappedPathRow(strings.AboutLabelConfigDir, info.ConfigDirectory, ActionOpenConfig, FolderIcon, UIColors.White, ConsoleColor.White);
                AddWrappedPathRow(strings.AboutLabelLogsDir, info.LogsDirectory, ActionOpenLogs, FolderIcon, UIColors.White, ConsoleColor.White);
                AddWrappedPathRow(strings.AboutLabelDownloadDir, info.DownloadDirectory, ActionOpenDownloads, FolderIcon, UIColors.White, ConsoleColor.White, strings.AboutTempFileHint);
            }

            // 6. Open Source Project
            if (ShowSection(ActionTabOpenSource))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionOpenSource);
                AddWrappedPathRow(strings.AboutLabelRepo, AboutInfoProvider.RepositoryUrl, ActionOpenRepo, RepoIcon, UIColors.Cyan, ConsoleColor.Cyan);
                AddWrappedRow(strings.AboutLabelFeedback, strings.AboutOpenSourceFeedback, UIColors.White, ConsoleColor.White);
                AddActionButtonsRow(
                [
                    ("↗", strings.AboutOpenRepoAction, ActionOpenRepo, UIColors.Cyan, ConsoleColor.Cyan),
                    ("↗", strings.AboutOpenIssuesAction, ActionOpenIssues, UIColors.Yellow, ConsoleColor.Yellow)
                ]);
            }

            // 7. Open-Source Dependencies
            if (ShowSection(ActionTabDependencies))
            {
                AddSectionGapIfNeeded();
                AddSection(strings.AboutSectionDependencies);
                if (!info.DepsManifestFound)
                {
                    lines.Add([new ColoredSegment($"  {strings.AboutDepsUnavailable}", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)]);
                }
                else
                {
                    string summary = state.ShowTransitiveDeps
                        ? strings.AboutDepsAllSummary(info.DirectDependencies.Count, info.TransitiveDependencies.Count)
                        : strings.AboutDepsDirectSummary(info.DirectDependencies.Count, info.TransitiveDependencies.Count);

                    lines.Add([new ColoredSegment($"  {summary}", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)]);

                    foreach (PackageDependencyInfo dep in info.DirectDependencies)
                    {
                        lines.Add(
                        [
                            new ColoredSegment("  • ", UIColors.Green, null, Bold: false, FallbackFg: ConsoleColor.Green),
                            new ColoredSegment(dep.Name, UIColors.White, null, Bold: false, FallbackFg: ConsoleColor.White),
                            new ColoredSegment($"  {dep.Version}", UIColors.Cyan, null, Bold: false, FallbackFg: ConsoleColor.Cyan)
                        ]);
                    }

                    if (state.ShowTransitiveDeps)
                    {
                        foreach (PackageDependencyInfo dep in info.TransitiveDependencies)
                        {
                            lines.Add(
                            [
                                new ColoredSegment("  · ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                                new ColoredSegment(dep.Name, UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                                new ColoredSegment($"  {dep.Version} ", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                                new ColoredSegment(strings.AboutDepsTransitiveTag, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                            ]);
                        }
                    }
                }
            }

            contentHitboxes = hitboxes;
            return lines;
        }

        internal static bool TryHitTestContent(
            int x,
            int y,
            int windowTop,
            int contentStartRow,
            int viewportRows,
            int scrollOffset,
            IReadOnlyList<ContentHitbox> hitboxes,
            out string actionId)
        {
            actionId = string.Empty;
            if (hitboxes.Count == 0 || viewportRows <= 0)
            {
                return false;
            }

            int rowInViewport = y - (windowTop + contentStartRow);
            if ((rowInViewport < 0 || rowInViewport >= viewportRows) && windowTop != 0)
            {
                rowInViewport = y - contentStartRow;
            }

            if (rowInViewport < 0 || rowInViewport >= viewportRows)
            {
                return false;
            }

            int lineIndex = scrollOffset + rowInViewport;
            foreach (ContentHitbox box in hitboxes)
            {
                if (box.LineIndex == lineIndex && x >= box.StartCol && x < box.EndColExclusive)
                {
                    actionId = box.ActionId;
                    return true;
                }
            }

            return false;
        }

        private static bool TryHitTestBottomBar(int x, int y, ScreenState state, out string actionId)
        {
            return TryHitTestBar(x, y, state.BottomBarStartRow, state.Hitboxes, out actionId);
        }

        internal static bool TryHitTestBar(
            int x,
            int y,
            int barStartRow,
            IReadOnlyList<HtopHitbox> hitboxes,
            out string actionId)
        {
            actionId = string.Empty;
            int windowTop = SafeWindowTop();
            foreach (HtopHitbox box in hitboxes)
            {
                int row = barStartRow + box.RowOffset;
                int viewportRow = row - windowTop;
                if ((y == row || y == viewportRow) && x >= box.StartCol && x < box.EndColExclusive)
                {
                    actionId = box.ActionId;
                    return true;
                }
            }

            return false;
        }

        private static int ClampScroll(int offset, int totalLines, int viewportRows)
        {
            int maxOffset = Math.Max(0, totalLines - Math.Max(1, viewportRows));
            return Math.Clamp(offset, 0, maxOffset);
        }

        private static int SafeWindowTop()
        {
            if (AnsiWriter.IsInAlternateScreen)
            {
                return 0;
            }

            try
            {
                return Console.WindowTop;
            }
            catch
            {
                return 0;
            }
        }

        private static void TryAddEvent(BlockingCollection<ScreenEvent> events, ScreenEvent ev)
        {
            try
            {
                if (!events.IsAddingCompleted)
                {
                    events.Add(ev);
                }
            }
            catch
            {
                // Ignore events arriving during teardown.
            }
        }

        private static void ClearConsoleSafe()
        {
            AnsiWriter.ClearViewport();
        }
    }
}
