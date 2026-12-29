using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Full-screen interactive <c>htop</c>-style About &amp; Diagnostics screen for SuperDownload.ConsoleApp.
    /// SuperDownload.ConsoleApp 独有的全屏交互式 <c>htop</c> 风格「关于与环境体检」页面。
    /// </summary>
    public static class AboutScreen
    {
        private const string ActionCopy = "copy";
        private const string ActionToggleDeps = "toggle-deps";
        private const string ActionOpenLogs = "open-logs";
        private const string ActionOpenConfig = "open-config";
        private const string ActionBack = "back";

        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class ScreenState
        {
            public bool ShowTransitiveDeps { get; set; }
            public int ScrollOffset { get; set; }
            public int TotalLines { get; set; }
            public int ViewportRows { get; set; } = 1;
            public string? StatusMessage { get; set; }
            public Rgb StatusColor { get; set; } = UIColors.Cyan;
            public int BottomBarStartRow { get; set; }
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
        }

        /// <summary>
        /// Displays the About &amp; Diagnostics screen until the user exits back to the Download Center.
        /// 显示「关于与环境体检」页面，直到用户返回下载中心主页。
        /// </summary>
        public static void Show(string downloadDirectory, ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(strings);

            AboutInfoSnapshot info = AboutInfoProvider.Collect(downloadDirectory);

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                Console.WriteLine(AboutInfoProvider.FormatDiagnosticReport(info, strings, includeTransitive: false));
                return;
            }

            var state = new ScreenState();

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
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

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        if (!mouseEv.Click.IsLeftButton)
                        {
                            continue;
                        }

                        if (TryHitTestBottomBar(mouseEv.Click.X, mouseEv.Click.Y, state, out string actionId))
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

                case ConsoleKey.C:
                    return ExecuteAction(ActionCopy, info, state, strings);

                case ConsoleKey.T:
                    return ExecuteAction(ActionToggleDeps, info, state, strings);

                case ConsoleKey.L:
                    return ExecuteAction(ActionOpenLogs, info, state, strings);

                case ConsoleKey.O:
                    return ExecuteAction(ActionOpenConfig, info, state, strings);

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

        private static bool ExecuteAction(
            string actionId,
            AboutInfoSnapshot info,
            ScreenState state,
            ConsoleStrings strings)
        {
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
                    OpenDirectoryWithStatus(info.LogsDirectory, state, strings);
                    return false;

                case ActionOpenConfig:
                    OpenDirectoryWithStatus(info.ConfigDirectory, state, strings);
                    return false;

                default:
                    return false;
            }
        }

        private static void OpenDirectoryWithStatus(string directoryPath, ScreenState state, ConsoleStrings strings)
        {
            if (ShellLauncher.OpenFolder(directoryPath, createIfMissing: true, out string? error))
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

        private static void Render(AboutInfoSnapshot info, ScreenState state, ConsoleStrings strings)
        {
            int width = Math.Max(40, Console.WindowWidth - 1);
            int height = Math.Max(12, Console.WindowHeight);
            int windowTop = SafeWindowTop();

            HtopItem[] barItems = BuildBarItems(info, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(barItems, width, out IReadOnlyList<HtopHitbox> hitboxes);
            state.Hitboxes = hitboxes;

            int barRowCount = Math.Max(1, barRows.Count);
            int statusRowCount = string.IsNullOrWhiteSpace(state.StatusMessage) ? 0 : 1;
            int contentStartRow = 1;
            int contentBottomExclusive = Math.Max(contentStartRow + 1, height - barRowCount - statusRowCount);
            int viewportRows = Math.Max(1, contentBottomExclusive - contentStartRow);

            List<IReadOnlyList<ColoredSegment>> lines = BuildContentLines(info, state, strings, width, height);
            state.TotalLines = lines.Count;
            state.ViewportRows = viewportRows;
            state.ScrollOffset = ClampScroll(state.ScrollOffset, state.TotalLines, viewportRows);

            // Title bar
            AnsiWriter.WriteAt(0, windowTop, HtopBar.Title(strings.AboutScreenTitle, width), width, padRight: true);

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
            items.Add(new("Esc", strings.AboutBarBack, ActionBack));
            return items.ToArray();
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            AboutInfoSnapshot info,
            ScreenState state,
            ConsoleStrings strings,
            int width,
            int height)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>(40);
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
                IReadOnlyList<(string Icon, string Label, TerminalCapabilitySupport Support)> badges)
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

                foreach ((string icon, string badgeLabel, TerminalCapabilitySupport support) in badges)
                {
                    string text = $"{icon} {badgeLabel}";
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

                    (Rgb rgb, ConsoleColor fallback) = support switch
                    {
                        TerminalCapabilitySupport.Supported => (UIColors.Green, ConsoleColor.Green),
                        TerminalCapabilitySupport.Limited => (UIColors.Yellow, ConsoleColor.Yellow),
                        _ => (UIColors.DarkGray, ConsoleColor.DarkGray)
                    };

                    currentRow.Add(new ColoredSegment(text, rgb, null, Bold: false, FallbackFg: fallback));
                    currentCols += badgeCols;
                    isFirstBadgeOnRow = false;
                }

                lines.Add(currentRow);
            }

            // 1. Identity
            AddSection(strings.AboutSectionIdentity);
            AddRow(strings.AboutLabelProject, $"{info.ProjectName} — {strings.AboutTagline}", UIColors.White, ConsoleColor.White);
            AddRow(strings.AboutLabelVersion, info.Version, UIColors.Green, ConsoleColor.Green);
            AddRow(strings.AboutLabelAuthor, info.Copyright, UIColors.White, ConsoleColor.White);

            AddBlank();

            // 2. Runtime & Environment
            AddSection(strings.AboutSectionRuntime);
            AddRow(strings.AboutLabelDotNet, info.DotNetDescription, UIColors.White, ConsoleColor.White);
            AddRow(strings.AboutLabelOs, $"{info.OsDescription} ({info.Architecture})", UIColors.White, ConsoleColor.White);
            AddRow(strings.AboutLabelDeployment, info.DeploymentMode, UIColors.Yellow, ConsoleColor.Yellow);

            AddBlank();

            // 3. Hardware Specs
            AddSection(strings.AboutSectionHardware);
            AddMultiValueRow(strings.AboutLabelCpu, info.Hardware.CpuNames, UIColors.Green, ConsoleColor.Green);
            AddRow(strings.AboutLabelMemory, info.Hardware.Memory.FormatDisplay(strings.AboutHardwareUnknown), UIColors.Blue, ConsoleColor.Blue);
            AddDeviceRows(strings.AboutLabelGpu, info.Hardware.GpuDevices);
            AddDeviceRows(strings.AboutLabelNic, info.Hardware.NicDevices);

            AddBlank();

            // 4. Terminal Capabilities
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

            AddBlank();

            // 5. Key Directories
            AddSection(strings.AboutSectionDirectories);
            AddRow(strings.AboutLabelConfigDir, info.ConfigDirectory, UIColors.White, ConsoleColor.White);
            AddRow(strings.AboutLabelLogsDir, info.LogsDirectory, UIColors.White, ConsoleColor.White);
            string downloadText = $"{info.DownloadDirectory} {strings.AboutTempFileHint}";
            if (TextWidth.Measure(downloadText) + labelWidth + 5 <= width)
            {
                AddRow(strings.AboutLabelDownloadDir, downloadText, UIColors.White, ConsoleColor.White);
            }
            else
            {
                AddRow(strings.AboutLabelDownloadDir, info.DownloadDirectory, UIColors.White, ConsoleColor.White);
            }

            AddBlank();

            // 4. Open-Source Dependencies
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

            return lines;
        }

        private static bool TryHitTestBottomBar(int x, int y, ScreenState state, out string actionId)
        {
            actionId = string.Empty;
            int windowTop = SafeWindowTop();
            foreach (HtopHitbox box in state.Hitboxes)
            {
                int row = state.BottomBarStartRow + box.RowOffset;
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
