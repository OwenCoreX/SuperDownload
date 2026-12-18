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
        RedownloadKeep,
        RedownloadOverwrite,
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
        IReadOnlyList<DiagnosticEvent> Diagnostics,
        bool IsSuccess = true,
        ErrorAdvice? FailureAdvice = null,
        HashVerificationResult? HashVerification = null,
        string? ServerLocation = null);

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
        private static readonly Rgb WarningBannerBg = new(124, 45, 18);
        private static readonly Rgb ErrorBannerBg = new(127, 29, 29);
        private static readonly Rgb SuccessBannerBg = new(20, 83, 45);
        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record DragScreenEvent(ConsoleMouseClick Drag) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class RenderState
        {
            public bool ConfirmingDelete { get; set; }
            public bool ConfirmingRedownload { get; set; }
            public HashVerificationResult? CurrentVerification { get; set; }
            public string? StatusNotice { get; set; }
            public bool StatusNoticeIsError { get; set; }
            public int FocusedColumn { get; set; } // 0 = left, 1 = right
            public int LeftScrollOffset { get; set; }
            public int RightScrollOffset { get; set; }
            public int SingleScrollOffset { get; set; }
            public int LeftTotalLines { get; set; }
            public int RightTotalLines { get; set; }
            public int SingleTotalLines { get; set; }
            public int ContentStartRow { get; set; } = 1;
            public int ViewportRows { get; set; }
            public int DividerCol { get; set; } = -1;
            public int LeftScrollbarCol { get; set; } = -1;
            public int RightScrollbarCol { get; set; } = -1;
            public int DraggingScrollbar { get; set; } = -1; // -1 none, 0 left, 1 right, 2 single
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
                ShowWorkersInClassic = workerMode == "always",
                CurrentVerification = data.HashVerification
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
            input.MouseWheelScrolled += w => TryAddEvent(events, new WheelScreenEvent(w));
            input.MouseDragged += d => TryAddEvent(events, new DragScreenEvent(d));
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

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        HandleMouseWheel(wheelEv.Wheel, state);
                        Render(data, settings, strings, isClassic, workerMode, state);
                        continue;
                    }

                    if (ev is DragScreenEvent dragEv)
                    {
                        if (HandleMouseDrag(dragEv.Drag, state))
                        {
                            Render(data, settings, strings, isClassic, workerMode, state);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        SummaryAction? mouseAction = HandleMouseClick(mouseEv.Click, data, settings, isClassic, workerMode, strings, state);
                        if (mouseAction.HasValue)
                        {
                            return mouseAction.Value;
                        }

                        Render(data, settings, strings, isClassic, workerMode, state);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        state.DraggingScrollbar = -1;
                        SummaryAction? keyAction = HandleKeyPress(keyEv.Key, data, settings, isClassic, workerMode, strings, state);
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
            ConsoleAppSettings settings,
            bool isClassic,
            string workerMode,
            ConsoleStrings strings,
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
                state.DraggingScrollbar = -1;
                foreach (HtopHitbox hb in state.Hitboxes)
                {
                    if (hb.RowOffset == barRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                    {
                        return ExecuteAction(hb.ActionId, data, settings, isClassic, workerMode, strings, state);
                    }
                }
            }

            // Clicking on a scrollbar jumps proportionally to that position
            if (TryHandleScrollbarPointer(click.X, click.Y, state, isDrag: false))
            {
                return null;
            }

            state.DraggingScrollbar = -1;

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

        private static void HandleMouseWheel(ConsoleMouseWheel wheel, RenderState state)
        {
            int delta = wheel.Delta > 0 ? -3 : 3;
            if (state.IsSideBySide && state.DividerCol > 0)
            {
                if (wheel.X < state.DividerCol)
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

        private static bool HandleMouseDrag(ConsoleMouseClick drag, RenderState state)
        {
            if (!drag.IsLeftButton)
            {
                return false;
            }

            return TryHandleScrollbarPointer(drag.X, drag.Y, state, isDrag: true);
        }

        private static bool TryHandleScrollbarPointer(int x, int y, RenderState state, bool isDrag)
        {
            if (state.ViewportRows <= 0)
            {
                return false;
            }

            int relY = y - state.ContentStartRow;
            bool inViewportRows = relY >= 0 && relY < state.ViewportRows;

            int targetBar = -1;
            if (isDrag && state.DraggingScrollbar >= 0)
            {
                targetBar = state.DraggingScrollbar;
                relY = Math.Clamp(relY, 0, state.ViewportRows - 1);
            }
            else if (inViewportRows)
            {
                if (state.IsSideBySide)
                {
                    if (state.LeftScrollbarCol >= 0 && x == state.LeftScrollbarCol)
                    {
                        targetBar = 0;
                    }
                    else if (state.RightScrollbarCol >= 0 && x == state.RightScrollbarCol)
                    {
                        targetBar = 1;
                    }
                }
                else if (state.RightScrollbarCol >= 0 && x == state.RightScrollbarCol)
                {
                    targetBar = 2;
                }
            }

            if (targetBar < 0)
            {
                return false;
            }

            state.DraggingScrollbar = targetBar;
            double ratio = state.ViewportRows <= 1
                ? 0.0
                : Math.Clamp((double)relY / (state.ViewportRows - 1), 0.0, 1.0);

            if (targetBar == 0)
            {
                int maxLeft = Math.Max(0, state.LeftTotalLines - state.ViewportRows);
                state.LeftScrollOffset = Math.Clamp((int)Math.Round(ratio * maxLeft), 0, maxLeft);
                state.FocusedColumn = 0;
            }
            else if (targetBar == 1)
            {
                int maxRight = Math.Max(0, state.RightTotalLines - state.ViewportRows);
                state.RightScrollOffset = Math.Clamp((int)Math.Round(ratio * maxRight), 0, maxRight);
                state.FocusedColumn = 1;
            }
            else
            {
                int maxSingle = Math.Max(0, state.SingleTotalLines - state.ViewportRows);
                state.SingleScrollOffset = Math.Clamp((int)Math.Round(ratio * maxSingle), 0, maxSingle);
            }

            return true;
        }

        private static SummaryAction? HandleKeyPress(
            ConsoleKeyEvent key,
            SummaryData data,
            ConsoleAppSettings settings,
            bool isClassic,
            string workerMode,
            ConsoleStrings strings,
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

            if (state.ConfirmingRedownload)
            {
                if (key.Ctrl && key.ConsoleKey == ConsoleKey.C)
                {
                    state.ConfirmingRedownload = false;
                    return null;
                }

                switch (key.ConsoleKey)
                {
                    case ConsoleKey.K:
                        return SummaryAction.RedownloadKeep;

                    case ConsoleKey.O:
                        return SummaryAction.RedownloadOverwrite;

                    case ConsoleKey.Escape:
                        state.ConfirmingRedownload = false;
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
                case ConsoleKey.Escape:
                case ConsoleKey.Spacebar:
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
                    return TriggerRedownload(data, settings, state);

                case ConsoleKey.L:
                    return FileExistsSafe(data.LogFilePath) ? SummaryAction.ShowLog : null;

                case ConsoleKey.V:
                    VerifyClipboardHash(data, strings, state);
                    return null;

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
            ConsoleAppSettings settings,
            bool isClassic,
            string workerMode,
            ConsoleStrings strings,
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
                "redownload" => TriggerRedownload(data, settings, state),
                "redownload_keep" => SummaryAction.RedownloadKeep,
                "redownload_overwrite" => SummaryAction.RedownloadOverwrite,
                "cancel_redownload" => CancelRedownloadConfirmation(state),
                "show_log" => FileExistsSafe(data.LogFilePath) ? SummaryAction.ShowLog : null,
                "verify_paste" => TriggerVerifyClipboardHash(data, strings, state),
                "toggle_workers" => ToggleClassicWorkers(isClassic, workerMode, state),
                "quit" => SummaryAction.Quit,
                _ => null
            };
        }

        private static SummaryAction? TriggerVerifyClipboardHash(SummaryData data, ConsoleStrings strings, RenderState state)
        {
            VerifyClipboardHash(data, strings, state);
            return null;
        }

        private static void VerifyClipboardHash(SummaryData data, ConsoleStrings strings, RenderState state)
        {
            if (!data.IsSuccess || data.Hashes == null || data.Hashes.Count == 0)
            {
                return;
            }

            string? clip = ClipboardHelper.TryGetText();
            ExpectedHashInfo? parsed = ExpectedHashExtractor.TryParseUserInput(clip);
            if (parsed == null)
            {
                state.StatusNotice = strings.SummaryVerifyPasteInvalid;
                state.StatusNoticeIsError = true;
                return;
            }

            HashVerificationResult result = ExpectedHashExtractor.Verify(parsed, data.Hashes);
            if (result.Actual == null)
            {
                state.StatusNotice = strings.SummaryVerifyPasteNotComputed(parsed.Algorithm);
                state.StatusNoticeIsError = true;
                return;
            }

            state.CurrentVerification = result;
            if (result.IsMatch)
            {
                state.StatusNotice = strings.SummaryVerifyPasteMatched(parsed.Algorithm);
                state.StatusNoticeIsError = false;
            }
            else
            {
                state.StatusNotice = strings.SummaryVerifyPasteMismatched(parsed.Algorithm);
                state.StatusNoticeIsError = true;
            }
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

        private static SummaryAction? TriggerRedownload(SummaryData data, ConsoleAppSettings settings, RenderState state)
        {
            if (!FileExistsSafe(data.FullFilePath))
            {
                return SummaryAction.RedownloadKeep;
            }

            string mode = settings.RedownloadConflict?.Trim().ToLowerInvariant() ?? "ask";
            if (mode == "keep")
            {
                return SummaryAction.RedownloadKeep;
            }

            if (mode == "overwrite")
            {
                return SummaryAction.RedownloadOverwrite;
            }

            state.ConfirmingRedownload = true;
            return null;
        }

        private static SummaryAction? CancelRedownloadConfirmation(RenderState state)
        {
            state.ConfirmingRedownload = false;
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

            // 1. Top title bar (green on success, red on failure)
            string fileName = data.Task.FileName ?? Path.GetFileName(data.FullFilePath);
            string titleText = data.IsSuccess
                ? strings.SummaryScreenTitle(fileName)
                : strings.SummaryScreenFailureTitle(fileName);
            IReadOnlyList<ColoredSegment> titleSegs = data.IsSuccess
                ? HtopBar.TitleGreen(titleText, width)
                : HtopBar.TitleRed(titleText, width);
            AnsiWriter.WriteAt(0, 0, titleSegs, width, padRight: true);

            // 2. Bottom htop action bar
            List<HtopItem> barItems = BuildBarItems(data, isClassic, workerMode, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(barItems, width, out IReadOnlyList<HtopHitbox> hitboxes);

            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(3, height - barHeight);
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            bool useSideBySide = !isClassic && width >= DualColumnMinWidth;
            state.IsSideBySide = useSideBySide;

            bool hasStatusNotice = !string.IsNullOrWhiteSpace(state.StatusNotice) && bottomBarStartRow >= 5;
            int contentBottomRow = hasStatusNotice ? bottomBarStartRow - 1 : bottomBarStartRow;

            // 2.5 Prominent banner right below header (Hash MISMATCH > Diagnostics > Hash MATCH)
            int bodyStartRow = 1;
            if (state.CurrentVerification is { HasExpected: true, IsMatch: false } mismatchVer && contentBottomRow >= 5)
            {
                string alg = mismatchVer.Expected?.Algorithm ?? "HASH";
                string bannerText = " " + strings.SummaryHashVerifyBannerMismatch(alg);
                AnsiWriter.WriteAt(
                    0,
                    1,
                    [
                        new ColoredSegment(
                            TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                            Fg: UIColors.Yellow,
                            Bg: ErrorBannerBg,
                            Bold: true,
                            FallbackFg: ConsoleColor.Yellow,
                            FallbackBg: ConsoleColor.DarkRed)
                    ],
                    width,
                    padRight: true);
                bodyStartRow = 2;
            }
            else if (data.IsSuccess && data.Diagnostics is { Count: > 0 })
            {
                int warnCount = data.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
                int errCount = data.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
                if ((warnCount > 0 || errCount > 0) && contentBottomRow >= 5)
                {
                    string bannerText = " " + strings.SummaryDiagnosticsBanner(warnCount, errCount, useSideBySide);
                    Rgb bannerBg = errCount > 0 ? ErrorBannerBg : WarningBannerBg;
                    ConsoleColor bannerFallbackBg = errCount > 0 ? ConsoleColor.DarkRed : ConsoleColor.DarkYellow;
                    AnsiWriter.WriteAt(
                        0,
                        1,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: bannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: bannerFallbackBg)
                        ],
                        width,
                        padRight: true);
                    bodyStartRow = 2;
                }
            }
            else if (state.CurrentVerification is { HasExpected: true, IsMatch: true } matchVer && contentBottomRow >= 5)
            {
                string alg = matchVer.Expected?.Algorithm ?? "HASH";
                string bannerText = " " + strings.SummaryHashVerifyBannerMatch(alg);
                AnsiWriter.WriteAt(
                    0,
                    1,
                    [
                        new ColoredSegment(
                            TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                            Fg: UIColors.BrightGreen,
                            Bg: SuccessBannerBg,
                            Bold: true,
                            FallbackFg: ConsoleColor.Green,
                            FallbackBg: ConsoleColor.DarkGreen)
                    ],
                    width,
                    padRight: true);
                bodyStartRow = 2;
            }

            if (useSideBySide)
            {
                RenderDualSideBySide(data, strings, width, bodyStartRow, contentBottomRow, state);
            }
            else
            {
                bool showWorkers = !isClassic || workerMode == "always" || (workerMode == "ask" && state.ShowWorkersInClassic);
                RenderSingleColumn(data, strings, width, bodyStartRow, contentBottomRow, showWorkers, state);
            }

            // 2.9 Optional transient status notice row (e.g. clipboard hash verification feedback)
            if (hasStatusNotice)
            {
                Rgb noticeFg = state.StatusNoticeIsError ? UIColors.Red : UIColors.BrightGreen;
                ConsoleColor noticeFallbackFg = state.StatusNoticeIsError ? ConsoleColor.Red : ConsoleColor.Green;
                AnsiWriter.WriteAt(
                    0,
                    contentBottomRow,
                    [
                        new ColoredSegment(
                            TextWidth.Fit(TextWidth.Ellipsize(" " + state.StatusNotice!, width), width, padRight: true),
                            Fg: noticeFg,
                            Bg: StatusNoticeBg,
                            Bold: true,
                            FallbackFg: noticeFallbackFg,
                            FallbackBg: ConsoleColor.Black)
                    ],
                    width,
                    padRight: true);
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
            int bodyStartRow,
            int bottomBarStartRow,
            RenderState state)
        {
            int leftPaneWidth = (width - 1) / 2;
            int dividerCol = leftPaneWidth;
            int rightPaneStartCol = leftPaneWidth + 1;
            int rightPaneWidth = width - rightPaneStartCol;

            state.DividerCol = dividerCol;
            state.LeftScrollbarCol = leftPaneWidth - 1;
            state.RightScrollbarCol = width - 1;

            // Pane headers with active focus indicator
            int headerRow = bodyStartRow;
            bool leftFocused = state.FocusedColumn == 0;
            bool rightFocused = state.FocusedColumn == 1;

            bool hasIssues = HasDiagnosticIssues(data);
            string leftHeaderTitle = (leftFocused ? "▸ " : "  ") + $"{strings.SummarySectionGeneral} & {strings.SummarySectionHashes}";
            string rightHeaderTitle = (rightFocused ? "▸ " : "  ") + (hasIssues
                ? $"{strings.SummarySectionWorkers} & {strings.SummarySectionDiagnostics}"
                : strings.SummarySectionWorkers);
            string focusHint = $" {strings.SummaryFocusHint} ";

            AnsiWriter.WriteAt(
                0,
                headerRow,
                [
                    new ColoredSegment(
                        TextWidth.Fit(leftHeaderTitle, leftPaneWidth, padRight: true),
                        Fg: leftFocused ? UIColors.White : UIColors.Gray,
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
                [new ColoredSegment("│", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)],
                1);

            int hintCols = TextWidth.Measure(focusHint);
            int rightTitleBudget = Math.Max(10, rightPaneWidth - hintCols);
            var rightHeaderSegs = new List<ColoredSegment>
            {
                new(
                    TextWidth.Fit(rightHeaderTitle, rightTitleBudget, padRight: true),
                    Fg: rightFocused ? UIColors.White : UIColors.Gray,
                    Bg: rightFocused ? FocusedHeaderBg : UnfocusedHeaderBg,
                    Bold: rightFocused,
                    FallbackFg: rightFocused ? ConsoleColor.White : ConsoleColor.Gray,
                    FallbackBg: rightFocused ? ConsoleColor.DarkBlue : ConsoleColor.Black)
            };
            if (rightPaneWidth > rightTitleBudget)
            {
                rightHeaderSegs.Add(new ColoredSegment(
                    TextWidth.Fit(focusHint, rightPaneWidth - rightTitleBudget, padRight: true),
                    Fg: UIColors.HtopCyan,
                    Bg: rightFocused ? FocusedHeaderBg : UnfocusedHeaderBg,
                    FallbackFg: ConsoleColor.Cyan,
                    FallbackBg: rightFocused ? ConsoleColor.DarkBlue : ConsoleColor.Black));
            }

            AnsiWriter.WriteAt(rightPaneStartCol, headerRow, rightHeaderSegs, rightPaneWidth, padRight: true);

            // Build content lines for both columns (reserve 1 col left margin + 1 col right scrollbar per pane)
            int leftContentWidth = Math.Max(20, leftPaneWidth - 2);
            int rightContentWidth = Math.Max(20, rightPaneWidth - 2);

            List<IReadOnlyList<ColoredSegment>> leftLines = BuildLeftColumnLines(data, strings, leftContentWidth, state.CurrentVerification);
            List<IReadOnlyList<ColoredSegment>> rightLines = BuildRightColumnLines(data, strings, rightContentWidth);

            int contentStartRow = headerRow + 1;
            int viewportRows = Math.Max(1, bottomBarStartRow - contentStartRow);

            state.ContentStartRow = contentStartRow;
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
                    [new ColoredSegment("│", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)],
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
            int bodyStartRow,
            int bottomBarStartRow,
            bool showWorkers,
            RenderState state)
        {
            state.DividerCol = -1;
            state.LeftScrollbarCol = -1;
            state.RightScrollbarCol = width - 1;

            int contentWidth = Math.Max(20, width - 2);
            List<IReadOnlyList<ColoredSegment>> lines = BuildLeftColumnLines(data, strings, contentWidth, state.CurrentVerification);

            lines.Add(Array.Empty<ColoredSegment>());
            if (showWorkers)
            {
                lines.AddRange(BuildWorkerLines(data, strings, contentWidth));
                lines.Add(Array.Empty<ColoredSegment>());
            }

            lines.AddRange(BuildDiagnosticsLines(data, strings, contentWidth));

            int contentStartRow = bodyStartRow;
            int viewportRows = Math.Max(1, bottomBarStartRow - contentStartRow);

            state.ContentStartRow = contentStartRow;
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
            int width,
            HashVerificationResult? verification = null)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();
            int labelColWidth = strings.IsZhCn ? 14 : 16;
            int valueWidth = Math.Max(12, width - labelColWidth - 2);

            // Prominent failure diagnosis block when download failed
            if (!data.IsSuccess && data.FailureAdvice != null)
            {
                lines.AddRange(ErrorAdvisor.RenderMultiLine(data.FailureAdvice, width, strings));
                lines.Add(Array.Empty<ColoredSegment>());
            }

            // General Summary section
            lines.Add(MakeSectionHeader(strings.SummarySectionGeneral, width));

            AddField(
                lines,
                strings.SummaryLabelFileName,
                data.Task.FileName ?? Path.GetFileName(data.FullFilePath),
                labelColWidth,
                valueWidth,
                data.IsSuccess ? UIColors.BrightGreen : UIColors.Red,
                data.IsSuccess ? ConsoleColor.Green : ConsoleColor.Red,
                bold: true);

            long? sizeBytes = data.Task.ContentLength ?? (data.Task.DownloadBytes > 0 ? data.Task.DownloadBytes : null);
            string sizeStr = sizeBytes.HasValue
                ? $"{FileHelper.ToReadableFileSize(sizeBytes)} ({sizeBytes.Value:N0} B)"
                : strings.UnknownSize;
            AddField(lines, strings.SummaryLabelFileSize, sizeStr, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White, bold: true);

            string summaryUnknownLoc = strings.IsZhCn ? "未知(Unknown)" : "Unknown";
            string summaryLocText = !string.IsNullOrWhiteSpace(data.ServerLocation)
                ? data.ServerLocation.Trim()
                : summaryUnknownLoc;
            AddField(
                lines,
                strings.SummaryLabelServerLocation,
                summaryLocText,
                labelColWidth,
                valueWidth,
                !string.IsNullOrWhiteSpace(data.ServerLocation) ? UIColors.Cyan : UIColors.Gray,
                !string.IsNullOrWhiteSpace(data.ServerLocation) ? ConsoleColor.Cyan : ConsoleColor.Gray);

            if (!data.IsSuccess)
            {
                long downloaded = Math.Max(0, data.Task.DownloadBytes);
                string progressStr;
                if (data.Task.ContentLength.HasValue && data.Task.ContentLength.Value > 0)
                {
                    double pct = Math.Clamp((double)downloaded / data.Task.ContentLength.Value * 100.0, 0.0, 100.0);
                    progressStr = $"{FileHelper.ToReadableFileSize(downloaded)} / {FileHelper.ToReadableFileSize(data.Task.ContentLength.Value)} ({pct:F1}%)";
                }
                else
                {
                    progressStr = FileHelper.ToReadableFileSize(downloaded);
                }

                AddField(lines, strings.SummaryLabelPartialProgress, progressStr, labelColWidth, valueWidth, UIColors.Orange, ConsoleColor.Yellow, bold: true);
            }

            AddField(
                lines,
                strings.SummaryLabelMultiThread,
                data.Task.UsedMultiThread ? strings.SummaryMultiThreadYes : strings.SummaryMultiThreadNo,
                labelColWidth,
                valueWidth,
                data.Task.UsedMultiThread ? UIColors.Green : UIColors.Yellow,
                data.Task.UsedMultiThread ? ConsoleColor.Green : ConsoleColor.Yellow);

            int chunkCount = data.Task.GetChunksSnapshot().Count;
            if (chunkCount > 0)
            {
                string chunksDetail = strings.SummaryChunksDetail(
                    chunkCount,
                    FileHelper.ToReadableFileSize(data.Task.InitialChunkSize),
                    FileHelper.ToReadableFileSize(data.Task.LastChunkSize),
                    data.StealCount);
                AddField(lines, strings.SummaryLabelChunks, chunksDetail, labelColWidth, valueWidth, UIColors.Cyan, ConsoleColor.Cyan);
            }

            AddField(lines, strings.SummaryLabelTransferDuration, FormatDuration(data.TransferDuration), labelColWidth, valueWidth, UIColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelAvgSpeed, FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps), labelColWidth, valueWidth, UIColors.BrightGreen, ConsoleColor.Green, bold: true);
            AddField(lines, strings.SummaryLabelPeakSpeed, FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps), labelColWidth, valueWidth, UIColors.Cyan, ConsoleColor.Cyan);
            AddField(lines, strings.SummaryLabelHashDuration, FormatDuration(data.HashDuration), labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
            AddField(lines, strings.SummaryLabelTotalDuration, FormatDuration(data.TotalDuration), labelColWidth, valueWidth, UIColors.White, ConsoleColor.White, bold: true);

            // Hash Checksums section
            lines.Add(Array.Empty<ColoredSegment>());
            lines.Add(MakeSectionHeader(strings.SummarySectionHashes, width));

            if (verification is { HasExpected: true } ver && ver.Expected != null)
            {
                AddField(
                    lines,
                    strings.SummaryLabelExpectedHash,
                    ver.IsMatch ? strings.SummaryHashMatchYes : strings.SummaryHashMatchNo,
                    labelColWidth,
                    valueWidth,
                    ver.IsMatch ? UIColors.BrightGreen : UIColors.Red,
                    ver.IsMatch ? ConsoleColor.Green : ConsoleColor.Red,
                    bold: true);
                AddField(
                    lines,
                    strings.SummaryLabelExpectedHashValue,
                    $"{ver.Expected.Algorithm}: {ver.Expected.HexValue}",
                    labelColWidth,
                    valueWidth,
                    UIColors.Cyan,
                    ConsoleColor.Cyan);
                if (!string.IsNullOrWhiteSpace(ver.Expected.Source))
                {
                    AddField(
                        lines,
                        strings.SummaryLabelExpectedHashSource,
                        ver.Expected.Source,
                        labelColWidth,
                        valueWidth,
                        UIColors.Gray,
                        ConsoleColor.Gray);
                }
            }

            if (data.Hashes == null || data.Hashes.Count == 0)
            {
                lines.Add([new ColoredSegment(strings.SummaryHashesDisabled, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                foreach (HashResult hash in data.Hashes)
                {
                    if (hash.Supported && !string.IsNullOrWhiteSpace(hash.Hex))
                    {
                        AddField(lines, hash.Algorithm, hash.Hex, labelColWidth, valueWidth, UIColors.Green, ConsoleColor.Green);
                    }
                    else
                    {
                        string reason = string.IsNullOrWhiteSpace(hash.Error) ? "Unsupported" : hash.Error;
                        AddField(lines, hash.Algorithm, strings.SummaryHashUnsupported(reason), labelColWidth, valueWidth, UIColors.Orange, ConsoleColor.Yellow);
                    }
                }
            }

            // Paths
            lines.Add(Array.Empty<ColoredSegment>());
            AddField(lines, strings.SummaryLabelFilePath, data.FullFilePath, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelFolderPath, data.FullFolderPath, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
            if (!string.IsNullOrWhiteSpace(data.LogFilePath))
            {
                AddField(lines, strings.SummaryLabelLogPath, data.LogFilePath, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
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
            if (HasDiagnosticIssues(data))
            {
                lines.Add(Array.Empty<ColoredSegment>());
                lines.AddRange(BuildDiagnosticsLines(data, strings, width));
            }
            return lines;
        }

        private static bool HasDiagnosticIssues(SummaryData data) =>
            data.Diagnostics != null &&
            data.Diagnostics.Any(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);

        private static List<IReadOnlyList<ColoredSegment>> BuildWorkerLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            if (data.Workers == null || data.Workers.Count == 0)
            {
                return
                [
                    MakeSectionHeader(strings.SummarySectionWorkers, width),
                    [new ColoredSegment(strings.SummaryNoWorkers, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]
                ];
            }

            double maxShare = 0.0;
            foreach (WorkerStatistics w in data.Workers)
            {
                if (w.DidWork && w.SharePercentage > maxShare)
                {
                    maxShare = w.SharePercentage;
                }
            }

            int barScale = ResolveWorkerBarScale(maxShare);
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                MakeSectionHeader(strings.SummarySectionWorkersWithScale(barScale), width)
            };

            int barWidth = width >= 56 ? 12 : 8;

            foreach (WorkerStatistics worker in data.Workers)
            {
                string idTag = $"#{worker.WorkerId:00} ";
                if (!worker.DidWork)
                {
                    lines.Add(
                    [
                        new ColoredSegment(idTag, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment($"[{new string('-', barWidth)}] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment("  0.0% ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(strings.WorkerIdleText, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                    ]);
                    continue;
                }

                double pct = Math.Clamp(worker.SharePercentage, 0.0, 100.0);
                double scaledRatio = Math.Clamp(pct / barScale, 0.0, 1.0);
                int filled = Math.Clamp((int)Math.Round(scaledRatio * barWidth), 0, barWidth);
                if (filled == 0 && worker.DownloadedBytes > 0)
                {
                    filled = 1;
                }

                int empty = barWidth - filled;

                string pctText = $"{pct,5:F1}% ";
                string sizeText = $"{worker.FormattedDownloadedSize,10}";
                string durationText = $"{FormatWorkerDuration(worker.ActiveDuration),5}";
                string metaText = $" {strings.SummaryWorkerChunksShort(worker.CompletedChunks)} {strings.SummaryWorkerStealsShort(worker.StolenTaskCount)} {durationText}";

                lines.Add(
                [
                    new ColoredSegment(idTag, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment("[", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(new string('=', filled), Fg: UIColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green),
                    new ColoredSegment(new string('-', empty), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("] ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                    new ColoredSegment(sizeText, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(metaText, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                ]);
            }

            return lines;
        }

        internal static int ResolveWorkerBarScale(double maxSharePercentage)
        {
            if (maxSharePercentage <= 5.0) return 10;
            if (maxSharePercentage <= 10.0) return 15;
            if (maxSharePercentage <= 20.0) return 20;
            if (maxSharePercentage <= 30.0) return 30;
            if (maxSharePercentage <= 50.0) return 50;
            return 100;
        }

        private static string FormatWorkerDuration(TimeSpan duration)
        {
            int totalMinutes = (int)duration.TotalMinutes;
            return $"{totalMinutes:00}:{duration.Seconds:00}";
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
                    new ColoredSegment(strings.SummaryNoDiagnostics, Fg: UIColors.Green, Bold: true, FallbackFg: ConsoleColor.Green)
                ]);
                return lines;
            }

            int warnCount = issues.Count(d => d.Severity == DiagnosticSeverity.Warning);
            int errCount = issues.Count(d => d.Severity == DiagnosticSeverity.Error);

            lines.Add(
            [
                new ColoredSegment(
                    strings.SummaryDiagnosticsCounts(warnCount, errCount),
                    Fg: errCount > 0 ? UIColors.Red : UIColors.Orange,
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
                            new ColoredSegment(timeStr, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(badge, Fg: isErr ? UIColors.Red : UIColors.Orange, Bold: true, FallbackFg: isErr ? ConsoleColor.Red : ConsoleColor.Yellow),
                            new ColoredSegment(wrapped[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                    else
                    {
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', prefixWidth)),
                            new ColoredSegment(wrapped[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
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

            if (state.ConfirmingRedownload)
            {
                return
                [
                    new HtopItem("K", strings.SummaryBarRedownloadKeep, "redownload_keep", Enabled: true),
                    new HtopItem("O", strings.SummaryBarRedownloadOverwrite, "redownload_overwrite", Enabled: true),
                    new HtopItem("Esc", strings.SummaryBarCancelRedownload, "cancel_redownload", Enabled: true)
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

            if (data.IsSuccess && data.Hashes is { Count: > 0 })
            {
                items.Add(new HtopItem("V", strings.SummaryBarVerifyPaste, "verify_paste", Enabled: true));
            }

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
                new ColoredSegment(label, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                new ColoredSegment(new string('─', remaining), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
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
                lines.Add([new ColoredSegment(labelPart, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)]);
                return;
            }

            for (int i = 0; i < wrapped.Count; i++)
            {
                lines.Add(
                [
                    i == 0
                        ? new ColoredSegment(labelPart, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)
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

            Rgb thumbColor = focused ? UIColors.HtopCyan : UIColors.Gray;
            ConsoleColor thumbFallback = focused ? ConsoleColor.Cyan : ConsoleColor.Gray;

            AnsiWriter.WriteAt(
                col,
                row,
                [
                    new ColoredSegment(
                        isThumb ? "█" : "│",
                        Fg: isThumb ? thumbColor : UIColors.DarkGray,
                        FallbackFg: isThumb ? thumbFallback : ConsoleColor.DarkGray)
                ],
                1);
        }

        private static void WritePlainTextReport(SummaryData data, ConsoleAppSettings settings, ConsoleStrings strings)
        {
            string fileName = data.Task.FileName ?? Path.GetFileName(data.FullFilePath);
            Console.WriteLine(data.IsSuccess ? strings.ReportHeader : strings.SummaryScreenFailureTitle(fileName));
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
