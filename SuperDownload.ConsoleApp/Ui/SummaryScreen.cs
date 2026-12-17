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

namespace SuperDownload.ConsoleApp.Ui
{
    /// <summary>
    /// User action returned by <see cref="SummaryScreen"/>.
    /// <see cref="SummaryScreen"/> 返回的用户操作。
    /// </summary>
    public enum SummaryAction
    {
        Done,
        OpenFile,
        OpenFolder,
        DeleteFile,
        Redownload,
        ShowLog,
        Quit
    }

    /// <summary>
    /// Immutable payload containing all metrics, hashes, worker stats, and diagnostics for the post-download summary screen.
    /// 下载完成总结界面的数据载荷，包含任务指标、多算法哈希、工人统计与诊断事件。
    /// </summary>
    public sealed record SummaryData(
        DownloadTask Task,
        string FullFilePath,
        string FullFolderPath,
        string? LogFilePath,
        TimeSpan TransferDuration,
        TimeSpan HashDuration,
        TimeSpan TotalDuration,
        double AverageSpeedBps,
        double PeakSpeedBps,
        int StealCount,
        IReadOnlyList<HashResult> Hashes,
        IReadOnlyList<WorkerStatistics> Workers,
        IReadOnlyList<DiagnosticEvent> Diagnostics);

    /// <summary>
    /// Interactive post-download summary screen supporting a side-by-side dual-column layout
    /// with independent pane scrolling as well as a classic single-column report layout.
    /// 交互式下载完成总结界面，支持带独立滚动条的双栏布局以及经典单栏报告布局。
    /// </summary>
    public static class SummaryScreen
    {
        private const int DualColumnMinWidth = 120;
        private static readonly Rgb FocusedHeaderBg = new(24, 52, 82);
        private static readonly Rgb UnfocusedHeaderBg = new(31, 41, 55);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class RenderState
        {
            public bool ConfirmingDelete { get; set; }
            public int FocusedColumn { get; set; } // 0 = left, 1 = right
            public int LeftScrollOffset { get; set; }
            public int RightScrollOffset { get; set; }
            public int SingleScrollOffset { get; set; }
            public int LeftTotalLines { get; set; }
            public int RightTotalLines { get; set; }
            public int SingleTotalLines { get; set; }
            public int ViewportRows { get; set; }
            public int DividerCol { get; set; } = -1;
            public bool IsSideBySide { get; set; }
            public bool ShowWorkersInClassic { get; set; }
            public int BottomBarStartRow { get; set; }
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
        }

        public static SummaryAction Show(SummaryData data, ConsoleAppSettings settings, ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(data);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(strings);

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                WritePlainTextReport(data, settings, strings);
                return SummaryAction.Done;
            }

            bool isClassic = string.Equals(settings.SummaryLayout?.Trim(), "classic", StringComparison.OrdinalIgnoreCase);
            string workerMode = settings.WorkerSummaryMode?.Trim().ToLowerInvariant() ?? "ask";

            var state = new RenderState
            {
                ShowWorkersInClassic = workerMode == "always"
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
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

            try
            {
                ClearConsoleSafe();
                Render(data, settings, strings, isClassic, workerMode, state);

                while (true)
                {
                    ScreenEvent ev = events.Take();

                    if (ev is ResizeScreenEvent)
                    {
                        ClearConsoleSafe();
                        Render(data, settings, strings, isClassic, workerMode, state);
                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        SummaryAction? mouseAction = HandleMouseClick(mouseEv.Click, data, isClassic, workerMode, state);
                        if (mouseAction.HasValue)
                        {
                            return mouseAction.Value;
                        }

                        Render(data, settings, strings, isClassic, workerMode, state);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        SummaryAction? keyAction = HandleKeyPress(keyEv.Key, data, isClassic, workerMode, state);
                        if (keyAction.HasValue)
                        {
                            return keyAction.Value;
                        }

                        Render(data, settings, strings, isClassic, workerMode, state);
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
                    // Ignore cleanup errors.
                }
            }
        }

        private static SummaryAction? HandleMouseClick(
            ConsoleMouseClick click,
            SummaryData data,
            bool isClassic,
            string workerMode,
            RenderState state)
        {
            if (!click.IsLeftButton)
            {
                return null;
            }

            // Bottom htop action bar hitboxes
            int barRowOffset = click.Y - state.BottomBarStartRow;
            if (barRowOffset >= 0)
            {
                foreach (HtopHitbox hb in state.Hitboxes)
                {
                    if (hb.RowOffset == barRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                    {
                        return ExecuteAction(hb.ActionId, data, isClassic, workerMode, state);
                    }
                }
            }

            // Clicking a column in side-by-side dual mode switches focus
            if (state.IsSideBySide && state.DividerCol > 0 && click.Y >= 1 && click.Y < state.BottomBarStartRow)
            {
                if (click.X < state.DividerCol)
                {
                    state.FocusedColumn = 0;
                }
                else if (click.X > state.DividerCol)
                {
                    state.FocusedColumn = 1;
                }
            }

            return null;
        }

        private static SummaryAction? HandleKeyPress(
            ConsoleKeyEvent key,
            SummaryData data,
            bool isClassic,
            string workerMode,
            RenderState state)
        {
            if (state.ConfirmingDelete)
            {
                switch (key.ConsoleKey)
                {
                    case ConsoleKey.Y:
                        return SummaryAction.DeleteFile;

                    case ConsoleKey.N:
                    case ConsoleKey.Escape:
                        state.ConfirmingDelete = false;
                        return null;

                    default:
                        return null;
                }
            }

            if (key.Ctrl && key.ConsoleKey == ConsoleKey.Q)
            {
                return SummaryAction.Quit;
            }

            if (key.Ctrl && key.ConsoleKey == ConsoleKey.C)
            {
                return SummaryAction.Quit;
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Enter:
                    return SummaryAction.Done;

                case ConsoleKey.O:
                    return FileExistsSafe(data.FullFilePath) ? SummaryAction.OpenFile : null;

                case ConsoleKey.D:
                    return DirectoryExistsSafe(data.FullFolderPath) ? SummaryAction.OpenFolder : null;

                case ConsoleKey.Delete:
                    if (FileExistsSafe(data.FullFilePath))
                    {
                        state.ConfirmingDelete = true;
                    }

                    return null;

                case ConsoleKey.R:
                    return SummaryAction.Redownload;

                case ConsoleKey.L:
                    return FileExistsSafe(data.LogFilePath) ? SummaryAction.ShowLog : null;

                case ConsoleKey.W:
                    if (isClassic && workerMode == "ask")
                    {
                        state.ShowWorkersInClassic = !state.ShowWorkersInClassic;
                    }

                    return null;

                case ConsoleKey.LeftArrow:
                    if (state.IsSideBySide)
                    {
                        state.FocusedColumn = 0;
                    }

                    return null;

                case ConsoleKey.RightArrow:
                    if (state.IsSideBySide)
                    {
                        state.FocusedColumn = 1;
                    }

                    return null;

                case ConsoleKey.Tab:
                    if (state.IsSideBySide)
                    {
                        state.FocusedColumn = state.FocusedColumn == 0 ? 1 : 0;
                    }

                    return null;

                case ConsoleKey.UpArrow:
                    ScrollActivePane(state, -1);
                    return null;

                case ConsoleKey.DownArrow:
                    ScrollActivePane(state, 1);
                    return null;

                case ConsoleKey.PageUp:
                    ScrollActivePane(state, -Math.Max(1, state.ViewportRows - 1));
                    return null;

                case ConsoleKey.PageDown:
                    ScrollActivePane(state, Math.Max(1, state.ViewportRows - 1));
                    return null;

                default:
                    return null;
            }
        }

        private static SummaryAction? ExecuteAction(
            string actionId,
            SummaryData data,
            bool isClassic,
            string workerMode,
            RenderState state)
        {
            return actionId switch
            {
                "done" => SummaryAction.Done,
                "open_file" => FileExistsSafe(data.FullFilePath) ? SummaryAction.OpenFile : null,
                "open_folder" => DirectoryExistsSafe(data.FullFolderPath) ? SummaryAction.OpenFolder : null,
                "delete" => TriggerDeleteConfirmation(data, state),
                "confirm_delete" => SummaryAction.DeleteFile,
                "cancel_delete" => CancelDeleteConfirmation(state),
                "redownload" => SummaryAction.Redownload,
                "show_log" => FileExistsSafe(data.LogFilePath) ? SummaryAction.ShowLog : null,
                "toggle_workers" => ToggleClassicWorkers(isClassic, workerMode, state),
                "quit" => SummaryAction.Quit,
                _ => null
            };
        }

        private static SummaryAction? TriggerDeleteConfirmation(SummaryData data, RenderState state)
        {
            if (FileExistsSafe(data.FullFilePath))
            {
                state.ConfirmingDelete = true;
            }

            return null;
        }

        private static SummaryAction? CancelDeleteConfirmation(RenderState state)
        {
            state.ConfirmingDelete = false;
            return null;
        }

        private static SummaryAction? ToggleClassicWorkers(bool isClassic, string workerMode, RenderState state)
        {
            if (isClassic && workerMode == "ask")
            {
                state.ShowWorkersInClassic = !state.ShowWorkersInClassic;
            }

            return null;
        }

        private static void ScrollActivePane(RenderState state, int delta)
        {
            if (state.IsSideBySide)
            {
                if (state.FocusedColumn == 0)
                {
                    int maxLeft = Math.Max(0, state.LeftTotalLines - state.ViewportRows);
                    state.LeftScrollOffset = Math.Clamp(state.LeftScrollOffset + delta, 0, maxLeft);
                }
                else
                {
                    int maxRight = Math.Max(0, state.RightTotalLines - state.ViewportRows);
                    state.RightScrollOffset = Math.Clamp(state.RightScrollOffset + delta, 0, maxRight);
                }
            }
            else
            {
                int maxSingle = Math.Max(0, state.SingleTotalLines - state.ViewportRows);
                state.SingleScrollOffset = Math.Clamp(state.SingleScrollOffset + delta, 0, maxSingle);
            }
        }

        private static void Render(
            SummaryData data,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool isClassic,
            string workerMode,
            RenderState state)
        {
            GetWindowSize(out int width, out int height);

            // 1. Top title bar
            string titleText = strings.SummaryScreenTitle(data.Task.FileName ?? Path.GetFileName(data.FullFilePath));
            AnsiWriter.WriteAt(0, 0, HtopBar.Title(titleText, width), width, padRight: true);

            // 2. Bottom htop action bar
            List<HtopItem> barItems = BuildBarItems(data, isClassic, workerMode, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(barItems, width, out IReadOnlyList<HtopHitbox> hitboxes);

            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(3, height - barHeight);
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            bool useSideBySide = !isClassic && width >= DualColumnMinWidth;
            state.IsSideBySide = useSideBySide;

            if (useSideBySide)
            {
                RenderDualSideBySide(data, strings, width, bottomBarStartRow, state);
            }
            else
            {
                bool showWorkers = !isClassic || workerMode == "always" || (workerMode == "ask" && state.ShowWorkersInClassic);
                RenderSingleColumn(data, strings, width, bottomBarStartRow, showWorkers, state);
            }

            // 3. Render bottom htop bar
            for (int i = 0; i < barRows.Count; i++)
            {
                int row = bottomBarStartRow + i;
                if (row < height)
                {
                    AnsiWriter.WriteAt(0, row, barRows[i], width, padRight: true);
                }
            }
        }

        private static void RenderDualSideBySide(
            SummaryData data,
            ConsoleStrings strings,
            int width,
            int bottomBarStartRow,
            RenderState state)
        {
            int leftPaneWidth = (width - 1) / 2;
            int dividerCol = leftPaneWidth;
            int rightPaneStartCol = leftPaneWidth + 1;
            int rightPaneWidth = width - rightPaneStartCol;

            state.DividerCol = dividerCol;

            // Row 1: Pane headers with active focus indicator
            int headerRow = 1;
            bool leftFocused = state.FocusedColumn == 0;
            bool rightFocused = state.FocusedColumn == 1;

            string leftHeaderTitle = (leftFocused ? "▸ " : "  ") + $"{strings.SummarySectionGeneral} & {strings.SummarySectionHashes}";
            string rightHeaderTitle = (rightFocused ? "▸ " : "  ") + $"{strings.SummarySectionWorkers} & {strings.SummarySectionDiagnostics}";
            string focusHint = $" {strings.SummaryFocusHint} ";

            AnsiWriter.WriteAt(
                0,
                headerRow,
                [
                    new ColoredSegment(
                        TextWidth.Fit(leftHeaderTitle, leftPaneWidth, padRight: true),
                        Fg: leftFocused ? UiColors.White : UiColors.Gray,
                        Bg: leftFocused ? FocusedHeaderBg : UnfocusedHeaderBg,
                        Bold: leftFocused,
                        FallbackFg: leftFocused ? ConsoleColor.White : ConsoleColor.Gray,
                        FallbackBg: leftFocused ? ConsoleColor.DarkBlue : ConsoleColor.Black)
                ],
                leftPaneWidth,
                padRight: true);

            AnsiWriter.WriteAt(
                dividerCol,
                headerRow,
                [new ColoredSegment("│", Fg: UiColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)],
                1);

            int hintCols = TextWidth.Measure(focusHint);
            int rightTitleBudget = Math.Max(10, rightPaneWidth - hintCols);
            var rightHeaderSegs = new List<ColoredSegment>
            {
                new(
                    TextWidth.Fit(rightHeaderTitle, rightTitleBudget, padRight: true),
                    Fg: rightFocused ? UiColors.White : UiColors.Gray,
                    Bg: rightFocused ? FocusedHeaderBg : UnfocusedHeaderBg,
                    Bold: rightFocused,
                    FallbackFg: rightFocused ? ConsoleColor.White : ConsoleColor.Gray,
                    FallbackBg: rightFocused ? ConsoleColor.DarkBlue : ConsoleColor.Black)
            };
            if (rightPaneWidth > rightTitleBudget)
            {
                rightHeaderSegs.Add(new ColoredSegment(
                    TextWidth.Fit(focusHint, rightPaneWidth - rightTitleBudget, padRight: true),
                    Fg: UiColors.HtopCyan,
                    Bg: rightFocused ? FocusedHeaderBg : UnfocusedHeaderBg,
                    FallbackFg: ConsoleColor.Cyan,
                    FallbackBg: rightFocused ? ConsoleColor.DarkBlue : ConsoleColor.Black));
            }

            AnsiWriter.WriteAt(rightPaneStartCol, headerRow, rightHeaderSegs, rightPaneWidth, padRight: true);

            // Build content lines for both columns (reserve 1 col left margin + 1 col right scrollbar per pane)
            int leftContentWidth = Math.Max(20, leftPaneWidth - 2);
            int rightContentWidth = Math.Max(20, rightPaneWidth - 2);

            List<IReadOnlyList<ColoredSegment>> leftLines = BuildLeftColumnLines(data, strings, leftContentWidth);
            List<IReadOnlyList<ColoredSegment>> rightLines = BuildRightColumnLines(data, strings, rightContentWidth);

            int contentStartRow = 2;
            int viewportRows = Math.Max(1, bottomBarStartRow - contentStartRow);

            state.ViewportRows = viewportRows;
            state.LeftTotalLines = leftLines.Count;
            state.RightTotalLines = rightLines.Count;

            int maxLeftScroll = Math.Max(0, leftLines.Count - viewportRows);
            int maxRightScroll = Math.Max(0, rightLines.Count - viewportRows);
            state.LeftScrollOffset = Math.Clamp(state.LeftScrollOffset, 0, maxLeftScroll);
            state.RightScrollOffset = Math.Clamp(state.RightScrollOffset, 0, maxRightScroll);

            ComputeScrollbar(leftLines.Count, viewportRows, state.LeftScrollOffset, out bool leftBar, out int leftThumbStart, out int leftThumbSize);
            ComputeScrollbar(rightLines.Count, viewportRows, state.RightScrollOffset, out bool rightBar, out int rightThumbStart, out int rightThumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = contentStartRow + r;

                // Left pane row
                int lIdx = state.LeftScrollOffset + r;
                if (lIdx < leftLines.Count)
                {
                    var segs = new List<ColoredSegment>(leftLines[lIdx].Count + 1) { new(" ") };
                    segs.AddRange(leftLines[lIdx]);
                    AnsiWriter.WriteAt(0, screenRow, segs, leftPaneWidth - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.WriteAt(0, screenRow, Array.Empty<ColoredSegment>(), leftPaneWidth - 1, padRight: true);
                }

                // Left scrollbar
                WriteScrollbarCell(leftPaneWidth - 1, screenRow, leftBar, r >= leftThumbStart && r < leftThumbStart + leftThumbSize, leftFocused);

                // Center divider
                AnsiWriter.WriteAt(
                    dividerCol,
                    screenRow,
                    [new ColoredSegment("│", Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)],
                    1);

                // Right pane row
                int rIdx = state.RightScrollOffset + r;
                if (rIdx < rightLines.Count)
                {
                    var segs = new List<ColoredSegment>(rightLines[rIdx].Count + 1) { new(" ") };
                    segs.AddRange(rightLines[rIdx]);
                    AnsiWriter.WriteAt(rightPaneStartCol, screenRow, segs, rightPaneWidth - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.WriteAt(rightPaneStartCol, screenRow, Array.Empty<ColoredSegment>(), rightPaneWidth - 1, padRight: true);
                }

                // Right scrollbar
                WriteScrollbarCell(width - 1, screenRow, rightBar, r >= rightThumbStart && r < rightThumbStart + rightThumbSize, rightFocused);
            }
        }

        private static void RenderSingleColumn(
            SummaryData data,
            ConsoleStrings strings,
            int width,
            int bottomBarStartRow,
            bool showWorkers,
            RenderState state)
        {
            state.DividerCol = -1;

            int contentWidth = Math.Max(20, width - 2);
            List<IReadOnlyList<ColoredSegment>> lines = BuildLeftColumnLines(data, strings, contentWidth);

            lines.Add(Array.Empty<ColoredSegment>());
            if (showWorkers)
            {
                lines.AddRange(BuildWorkerLines(data, strings, contentWidth));
                lines.Add(Array.Empty<ColoredSegment>());
            }

            lines.AddRange(BuildDiagnosticsLines(data, strings, contentWidth));

            int contentStartRow = 1;
            int viewportRows = Math.Max(1, bottomBarStartRow - contentStartRow);

            state.ViewportRows = viewportRows;
            state.SingleTotalLines = lines.Count;

            int maxScroll = Math.Max(0, lines.Count - viewportRows);
            state.SingleScrollOffset = Math.Clamp(state.SingleScrollOffset, 0, maxScroll);

            ComputeScrollbar(lines.Count, viewportRows, state.SingleScrollOffset, out bool showBar, out int thumbStart, out int thumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = contentStartRow + r;
                int idx = state.SingleScrollOffset + r;

                if (idx < lines.Count)
                {
                    var segs = new List<ColoredSegment>(lines[idx].Count + 1) { new(" ") };
                    segs.AddRange(lines[idx]);
                    AnsiWriter.WriteAt(0, screenRow, segs, width - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.WriteAt(0, screenRow, Array.Empty<ColoredSegment>(), width - 1, padRight: true);
                }

                WriteScrollbarCell(width - 1, screenRow, showBar, r >= thumbStart && r < thumbStart + thumbSize, focused: true);
            }
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildLeftColumnLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();
            int labelColWidth = strings.IsZhCn ? 14 : 16;
            int valueWidth = Math.Max(12, width - labelColWidth - 2);

            // General Summary section
            lines.Add(MakeSectionHeader(strings.SummarySectionGeneral, width));

            AddField(lines, strings.SummaryLabelFileName, data.Task.FileName ?? Path.GetFileName(data.FullFilePath), labelColWidth, valueWidth, UiColors.BrightGreen, ConsoleColor.Green, bold: true);

            long? sizeBytes = data.Task.ContentLength ?? (data.Task.DownloadBytes > 0 ? data.Task.DownloadBytes : null);
            string sizeStr = sizeBytes.HasValue
                ? $"{FileHelper.ToReadableFileSize(sizeBytes)} ({sizeBytes.Value:N0} B)"
                : strings.UnknownSize;
            AddField(lines, strings.SummaryLabelFileSize, sizeStr, labelColWidth, valueWidth, UiColors.White, ConsoleColor.White, bold: true);

            AddField(
                lines,
                strings.SummaryLabelMultiThread,
                data.Task.UsedMultiThread ? strings.SummaryMultiThreadYes : strings.SummaryMultiThreadNo,
                labelColWidth,
                valueWidth,
                data.Task.UsedMultiThread ? UiColors.Green : UiColors.Yellow,
                data.Task.UsedMultiThread ? ConsoleColor.Green : ConsoleColor.Yellow);

            int chunkCount = data.Task.GetChunksSnapshot().Count;
            if (chunkCount > 0)
            {
                string chunksDetail = strings.SummaryChunksDetail(
                    chunkCount,
                    FileHelper.ToReadableFileSize(data.Task.InitialChunkSize),
                    FileHelper.ToReadableFileSize(data.Task.LastChunkSize),
                    data.StealCount);
                AddField(lines, strings.SummaryLabelChunks, chunksDetail, labelColWidth, valueWidth, UiColors.Cyan, ConsoleColor.Cyan);
            }

            AddField(lines, strings.SummaryLabelTransferDuration, FormatDuration(data.TransferDuration), labelColWidth, valueWidth, UiColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelAvgSpeed, FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps), labelColWidth, valueWidth, UiColors.BrightGreen, ConsoleColor.Green, bold: true);
            AddField(lines, strings.SummaryLabelPeakSpeed, FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps), labelColWidth, valueWidth, UiColors.Cyan, ConsoleColor.Cyan);
            AddField(lines, strings.SummaryLabelHashDuration, FormatDuration(data.HashDuration), labelColWidth, valueWidth, UiColors.Gray, ConsoleColor.Gray);
            AddField(lines, strings.SummaryLabelTotalDuration, FormatDuration(data.TotalDuration), labelColWidth, valueWidth, UiColors.White, ConsoleColor.White, bold: true);

            // Hash Checksums section
            lines.Add(Array.Empty<ColoredSegment>());
            lines.Add(MakeSectionHeader(strings.SummarySectionHashes, width));

            if (data.Hashes == null || data.Hashes.Count == 0)
            {
                lines.Add([new ColoredSegment(strings.SummaryHashesDisabled, Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                foreach (HashResult hash in data.Hashes)
                {
                    if (hash.Supported && !string.IsNullOrWhiteSpace(hash.Hex))
                    {
                        AddField(lines, hash.Algorithm, hash.Hex, labelColWidth, valueWidth, UiColors.Green, ConsoleColor.Green);
                    }
                    else
                    {
                        string reason = string.IsNullOrWhiteSpace(hash.Error) ? "Unsupported" : hash.Error;
                        AddField(lines, hash.Algorithm, strings.SummaryHashUnsupported(reason), labelColWidth, valueWidth, UiColors.Orange, ConsoleColor.Yellow);
                    }
                }
            }

            // Paths
            lines.Add(Array.Empty<ColoredSegment>());
            AddField(lines, strings.SummaryLabelFilePath, data.FullFilePath, labelColWidth, valueWidth, UiColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelFolderPath, data.FullFolderPath, labelColWidth, valueWidth, UiColors.Gray, ConsoleColor.Gray);
            if (!string.IsNullOrWhiteSpace(data.LogFilePath))
            {
                AddField(lines, strings.SummaryLabelLogPath, data.LogFilePath, labelColWidth, valueWidth, UiColors.Gray, ConsoleColor.Gray);
            }

            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildRightColumnLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();
            lines.AddRange(BuildWorkerLines(data, strings, width));
            lines.Add(Array.Empty<ColoredSegment>());
            lines.AddRange(BuildDiagnosticsLines(data, strings, width));
            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildWorkerLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                MakeSectionHeader(strings.SummarySectionWorkers, width)
            };

            if (data.Workers == null || data.Workers.Count == 0)
            {
                lines.Add([new ColoredSegment(strings.SummaryNoWorkers, Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
                return lines;
            }

            int barWidth = width >= 56 ? 12 : 8;

            foreach (WorkerStatistics worker in data.Workers)
            {
                string idTag = $"#{worker.WorkerId:00} ";
                if (!worker.DidWork)
                {
                    lines.Add(
                    [
                        new ColoredSegment(idTag, Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment($"[{new string('-', barWidth)}] ", Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment("  0.0% ", Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(strings.WorkerIdleText, Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                    ]);
                    continue;
                }

                double pct = Math.Clamp(worker.SharePercentage, 0.0, 100.0);
                int filled = Math.Clamp((int)Math.Round(pct / 100.0 * barWidth), 0, barWidth);
                if (filled == 0 && worker.DownloadedBytes > 0)
                {
                    filled = 1;
                }

                int empty = barWidth - filled;

                string pctText = $"{pct,5:F1}% ";
                string sizeText = $"{worker.FormattedDownloadedSize,10}";
                string metaText = $" {strings.SummaryWorkerChunksShort(worker.CompletedChunks)} {strings.SummaryWorkerStealsShort(worker.StolenTaskCount)} {worker.ActiveDuration:mm\\:ss}";

                lines.Add(
                [
                    new ColoredSegment(idTag, Fg: UiColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment("[", Fg: UiColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(new string('=', filled), Fg: UiColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green),
                    new ColoredSegment(new string('-', empty), Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("] ", Fg: UiColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(pctText, Fg: UiColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                    new ColoredSegment(sizeText, Fg: UiColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(metaText, Fg: UiColors.Gray, FallbackFg: ConsoleColor.Gray)
                ]);
            }

            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildDiagnosticsLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                MakeSectionHeader(strings.SummarySectionDiagnostics, width)
            };

            List<DiagnosticEvent> issues = data.Diagnostics?
                .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                .ToList() ?? [];

            if (issues.Count == 0)
            {
                lines.Add(
                [
                    new ColoredSegment(strings.SummaryNoDiagnostics, Fg: UiColors.Green, Bold: true, FallbackFg: ConsoleColor.Green)
                ]);
                return lines;
            }

            int warnCount = issues.Count(d => d.Severity == DiagnosticSeverity.Warning);
            int errCount = issues.Count(d => d.Severity == DiagnosticSeverity.Error);

            lines.Add(
            [
                new ColoredSegment(
                    strings.SummaryDiagnosticsCounts(warnCount, errCount),
                    Fg: errCount > 0 ? UiColors.Red : UiColors.Orange,
                    Bold: true,
                    FallbackFg: errCount > 0 ? ConsoleColor.Red : ConsoleColor.Yellow)
            ]);

            foreach (DiagnosticEvent diag in issues)
            {
                bool isErr = diag.Severity == DiagnosticSeverity.Error;
                string badge = isErr ? "[ERR] " : "[WRN] ";
                string timeStr = $"{diag.Time.ToLocalTime():HH:mm:ss} ";
                string context = diag.HttpStatusCode.HasValue
                    ? $"(HTTP {diag.HttpStatusCode.Value}) "
                    : string.Empty;
                string chunkPart = diag.ChunkIndex.HasValue
                    ? $"[#{diag.ChunkIndex.Value}] "
                    : string.Empty;

                string body = $"{context}{chunkPart}{diag.Message}";
                int prefixWidth = TextWidth.Measure(timeStr) + TextWidth.Measure(badge);
                int bodyWidth = Math.Max(12, width - prefixWidth);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(body, bodyWidth);

                for (int i = 0; i < wrapped.Count; i++)
                {
                    if (i == 0)
                    {
                        lines.Add(
                        [
                            new ColoredSegment(timeStr, Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(badge, Fg: isErr ? UiColors.Red : UiColors.Orange, Bold: true, FallbackFg: isErr ? ConsoleColor.Red : ConsoleColor.Yellow),
                            new ColoredSegment(wrapped[i], Fg: UiColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                    else
                    {
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', prefixWidth)),
                            new ColoredSegment(wrapped[i], Fg: UiColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                }
            }

            return lines;
        }

        private static List<HtopItem> BuildBarItems(
            SummaryData data,
            bool isClassic,
            string workerMode,
            RenderState state,
            ConsoleStrings strings)
        {
            if (state.ConfirmingDelete)
            {
                return
                [
                    new HtopItem("Y", strings.SummaryBarConfirmDelete, "confirm_delete", Enabled: true),
                    new HtopItem("N", strings.SummaryBarCancelDelete, "cancel_delete", Enabled: true)
                ];
            }

            bool fileExists = FileExistsSafe(data.FullFilePath);
            bool folderExists = DirectoryExistsSafe(data.FullFolderPath);
            bool logExists = FileExistsSafe(data.LogFilePath);

            var items = new List<HtopItem>
            {
                new("Enter", strings.SummaryBarDone, "done", Enabled: true),
                new("O", strings.SummaryBarOpenFile, "open_file", Enabled: fileExists),
                new("D", strings.SummaryBarOpenFolder, "open_folder", Enabled: folderExists),
                new("Del", strings.SummaryBarDelete, "delete", Enabled: fileExists),
                new("R", strings.SummaryBarRedownload, "redownload", Enabled: true),
                new("L", strings.SummaryBarShowLog, "show_log", Enabled: logExists)
            };

            if (isClassic && workerMode == "ask")
            {
                items.Add(new HtopItem("W", strings.SummaryBarToggleWorkers, "toggle_workers", Enabled: true));
            }

            items.Add(new HtopItem("Ctrl+Q", strings.SummaryBarQuit, "quit", Enabled: true));
            return items;
        }

        private static IReadOnlyList<ColoredSegment> MakeSectionHeader(string title, int width)
        {
            string label = $"── {title} ";
            int remaining = Math.Max(0, width - TextWidth.Measure(label));
            return
            [
                new ColoredSegment(label, Fg: UiColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                new ColoredSegment(new string('─', remaining), Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            ];
        }

        private static void AddField(
            List<IReadOnlyList<ColoredSegment>> lines,
            string label,
            string value,
            int labelColWidth,
            int valueWidth,
            Rgb fg,
            ConsoleColor fallbackFg,
            bool bold = false)
        {
            string labelPart = TextWidth.Fit(label, labelColWidth, padRight: true) + ": ";
            IReadOnlyList<string> wrapped = TextWidth.Wrap(value ?? string.Empty, valueWidth);
            if (wrapped.Count == 0)
            {
                lines.Add([new ColoredSegment(labelPart, Fg: UiColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)]);
                return;
            }

            for (int i = 0; i < wrapped.Count; i++)
            {
                lines.Add(
                [
                    i == 0
                        ? new ColoredSegment(labelPart, Fg: UiColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)
                        : new ColoredSegment(new string(' ', labelColWidth + 2)),
                    new ColoredSegment(wrapped[i], Fg: fg, Bold: bold, FallbackFg: fallbackFg)
                ]);
            }
        }

        private static void ComputeScrollbar(
            int totalLines,
            int viewportRows,
            int scrollOffset,
            out bool showBar,
            out int thumbStart,
            out int thumbSize)
        {
            showBar = totalLines > viewportRows && viewportRows > 0;
            if (!showBar)
            {
                thumbStart = 0;
                thumbSize = viewportRows;
                return;
            }

            int maxScroll = Math.Max(1, totalLines - viewportRows);
            thumbSize = Math.Max(1, (int)Math.Round((double)viewportRows * viewportRows / totalLines));
            thumbStart = (int)Math.Round((double)scrollOffset / maxScroll * (viewportRows - thumbSize));
        }

        private static void WriteScrollbarCell(int col, int row, bool showBar, bool isThumb, bool focused)
        {
            if (!showBar)
            {
                AnsiWriter.WriteAt(col, row, [new ColoredSegment(" ")], 1);
                return;
            }

            Rgb thumbColor = focused ? UiColors.HtopCyan : UiColors.Gray;
            ConsoleColor thumbFallback = focused ? ConsoleColor.Cyan : ConsoleColor.Gray;

            AnsiWriter.WriteAt(
                col,
                row,
                [
                    new ColoredSegment(
                        isThumb ? "█" : "│",
                        Fg: isThumb ? thumbColor : UiColors.DarkGray,
                        FallbackFg: isThumb ? thumbFallback : ConsoleColor.DarkGray)
                ],
                1);
        }

        private static void WritePlainTextReport(SummaryData data, ConsoleAppSettings settings, ConsoleStrings strings)
        {
            Console.WriteLine(strings.ReportHeader);
            Console.WriteLine(strings.ReportFileName(data.Task.FileName ?? Path.GetFileName(data.FullFilePath)));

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
                    Console.WriteLine($"  {diag.Time.ToLocalTime():HH:mm:ss} {badge} {diag.Message}");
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
            try
            {
                Console.ResetColor();
                Console.Clear();
            }
            catch
            {
                // Ignore clear failures.
            }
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
