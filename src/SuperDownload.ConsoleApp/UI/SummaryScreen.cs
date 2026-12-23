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
        string? ServerLocation = null,
        Exception? FailureException = null);

    /// <summary>
    /// Interactive post-download summary screen supporting a side-by-side dual-column layout
    /// with independent pane scrolling as well as a classic single-column report layout.
    /// 交互式下载完成总结界面，支持带独立滚动条的双栏布局以及经典单栏报告布局。
    /// </summary>
    public static partial class SummaryScreen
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
            public bool IsViewingErrorDetails { get; set; }
            public int ErrorDetailsScrollOffset { get; set; }
            public int ErrorDetailsTotalLines { get; set; }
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

            using IDisposable altScreen = AnsiWriter.EnterAlternateScreen();
            try
            {
                ClearConsoleSafe();
                Render(data, settings, strings, isClassic, workerMode, state);

                ScreenEvent? pendingEvent = null;
                while (true)
                {
                    ScreenEvent ev = pendingEvent ?? events.Take();
                    pendingEvent = null;

                    if (ev is ResizeScreenEvent)
                    {
                        // Coalesce consecutive resize events during window dragging to avoid redundant full redraws.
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
            if (state.IsViewingErrorDetails)
            {
                int maxErr = Math.Max(0, state.ErrorDetailsTotalLines - state.ViewportRows);
                state.ErrorDetailsScrollOffset = Math.Clamp(state.ErrorDetailsScrollOffset + delta, 0, maxErr);
                return;
            }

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
                if (state.IsViewingErrorDetails)
                {
                    if (state.RightScrollbarCol >= 0 && x == state.RightScrollbarCol)
                    {
                        targetBar = 3;
                    }
                }
                else if (state.IsSideBySide)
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
            else if (targetBar == 3)
            {
                int maxErr = Math.Max(0, state.ErrorDetailsTotalLines - state.ViewportRows);
                state.ErrorDetailsScrollOffset = Math.Clamp((int)Math.Round(ratio * maxErr), 0, maxErr);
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
            if (state.IsViewingErrorDetails)
            {
                if (key.Ctrl && key.ConsoleKey == ConsoleKey.C)
                {
                    CopyErrorDetailsToClipboard(data, strings, state);
                    return null;
                }

                switch (key.ConsoleKey)
                {
                    case ConsoleKey.C:
                        CopyErrorDetailsToClipboard(data, strings, state);
                        return null;

                    case ConsoleKey.Escape:
                    case ConsoleKey.Backspace:
                    case ConsoleKey.E:
                        ExitErrorDetailsView(state);
                        return null;

                    case ConsoleKey.UpArrow:
                        ScrollErrorDetails(state, -1);
                        return null;

                    case ConsoleKey.DownArrow:
                        ScrollErrorDetails(state, 1);
                        return null;

                    case ConsoleKey.PageUp:
                        ScrollErrorDetails(state, -Math.Max(1, state.ViewportRows - 1));
                        return null;

                    case ConsoleKey.PageDown:
                        ScrollErrorDetails(state, Math.Max(1, state.ViewportRows - 1));
                        return null;

                    case ConsoleKey.Home:
                        state.ErrorDetailsScrollOffset = 0;
                        return null;

                    case ConsoleKey.End:
                        state.ErrorDetailsScrollOffset = Math.Max(0, state.ErrorDetailsTotalLines - state.ViewportRows);
                        return null;

                    default:
                        return null;
                }
            }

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

                case ConsoleKey.E:
                    if (HasErrorDetails(data))
                    {
                        EnterErrorDetailsView(state);
                    }

                    return null;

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
                "error_details" => EnterErrorDetailsViewAction(data, state),
                "error_details_copy" => CopyErrorDetailsAction(data, strings, state),
                "error_details_back" => ExitErrorDetailsViewAction(state),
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

        private static bool HasErrorDetails(SummaryData data) =>
            !data.IsSuccess || data.FailureException != null || data.FailureAdvice != null;

        private static void EnterErrorDetailsView(RenderState state)
        {
            state.ErrorDetailsScrollOffset = 0;
            state.StatusNotice = null;
            state.StatusNoticeIsError = false;
            state.IsViewingErrorDetails = true;
        }

        private static void ExitErrorDetailsView(RenderState state)
        {
            state.IsViewingErrorDetails = false;
            state.StatusNotice = null;
            state.StatusNoticeIsError = false;
        }

        private static SummaryAction? EnterErrorDetailsViewAction(SummaryData data, RenderState state)
        {
            if (HasErrorDetails(data))
            {
                EnterErrorDetailsView(state);
            }

            return null;
        }

        private static SummaryAction? ExitErrorDetailsViewAction(RenderState state)
        {
            ExitErrorDetailsView(state);
            return null;
        }

        private static SummaryAction? CopyErrorDetailsAction(SummaryData data, ConsoleStrings strings, RenderState state)
        {
            CopyErrorDetailsToClipboard(data, strings, state);
            return null;
        }

        private static void CopyErrorDetailsToClipboard(SummaryData data, ConsoleStrings strings, RenderState state)
        {
            string payload = BuildErrorDetailsText(data);
            if (string.IsNullOrWhiteSpace(payload))
            {
                state.StatusNotice = strings.SummaryErrorDetailsEmptyNotice;
                state.StatusNoticeIsError = true;
                return;
            }

            if (ClipboardHelper.TrySetText(payload))
            {
                state.StatusNotice = strings.SummaryErrorDetailsCopiedNotice;
                state.StatusNoticeIsError = false;
            }
            else
            {
                state.StatusNotice = strings.SummaryErrorDetailsCopyFailedNotice;
                state.StatusNoticeIsError = true;
            }
        }

        private static void ScrollErrorDetails(RenderState state, int delta)
        {
            int maxErr = Math.Max(0, state.ErrorDetailsTotalLines - state.ViewportRows);
            state.ErrorDetailsScrollOffset = Math.Clamp(state.ErrorDetailsScrollOffset + delta, 0, maxErr);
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

    }
}
