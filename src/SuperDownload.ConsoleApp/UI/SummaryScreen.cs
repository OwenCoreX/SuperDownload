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
    /// Interactive post-download summary screen with an <c>htop</c>-style top section tab bar
    /// and a clean single-column scrollable report layout.
    /// 交互式下载完成总结界面，采用顶部 <c>htop</c> 风格栏目页签栏与清晰的单栏滚动报告布局。
    /// </summary>
    public static partial class SummaryScreen
    {
        internal const string ActionTabAll = "tab-all";
        internal const string ActionTabGeneral = "tab-general";
        internal const string ActionTabWorkers = "tab-workers";
        internal const string ActionTabDiagnostics = "tab-diagnostics";

        private static readonly string[] TabOrder =
        [
            ActionTabAll,
            ActionTabGeneral,
            ActionTabWorkers,
            ActionTabDiagnostics
        ];

        private static readonly Rgb WarningBannerBg = new(34, 32, 26);
        private static readonly Rgb WarningBannerFg = new(226, 183, 105);
        private static readonly Rgb HtmlWarningBannerBg = new(146, 64, 14);
        private static readonly Rgb ErrorBannerBg = new(127, 29, 29);
        private static readonly Rgb SuccessBannerBg = new(20, 83, 45);
        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseMoveEvent(ConsoleMouseMove Move) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record DragScreenEvent(ConsoleMouseClick Drag) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        internal sealed class RenderState
        {
            public string ActiveTab { get; set; } = ActionTabGeneral;
            public bool ConfirmingDelete { get; set; }
            public bool ConfirmingRedownload { get; set; }
            public bool IsViewingErrorDetails { get; set; }
            public int ErrorDetailsScrollOffset { get; set; }
            public int ErrorDetailsTotalLines { get; set; }
            public HashVerificationResult? CurrentVerification { get; set; }
            public string? StatusNotice { get; set; }
            public bool StatusNoticeIsError { get; set; }
            public int ScrollOffset { get; set; }
            public int TotalLines { get; set; }
            public int TopBarStartRow { get; set; } = 1;
            public int ContentStartRow { get; set; } = 2;
            public int ViewportRows { get; set; }
            public int ScrollbarCol { get; set; } = -1;
            public int DraggingScrollbar { get; set; } = -1; // -1 none, 0 content, 1 error details
            public int BottomBarStartRow { get; set; }
            public string? HoveredBarActionId { get; set; }
            public string? HoveredTopTabActionId { get; set; }
            public IReadOnlyList<HtopHitbox> TopBarHitboxes { get; set; } = Array.Empty<HtopHitbox>();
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

            var state = new RenderState
            {
                CurrentVerification = data.HashVerification
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
            input.MouseMoved += m => TryAddEvent(events, new MouseMoveEvent(m));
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
                Render(data, settings, strings, state);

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
                        Render(data, settings, strings, state);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        HandleMouseWheel(wheelEv.Wheel, state);
                        Render(data, settings, strings, state);
                        continue;
                    }

                    if (ev is DragScreenEvent dragEv)
                    {
                        if (HandleMouseDrag(dragEv.Drag, state))
                        {
                            Render(data, settings, strings, state);
                        }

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

                        string? nextHoveredBar = HtopBar.HitTest(state.Hitboxes, state.BottomBarStartRow, latestMove.X, latestMove.Y);
                        string? nextHoveredTopTab = state.IsViewingErrorDetails
                            ? null
                            : HtopBar.HitTest(state.TopBarHitboxes, state.TopBarStartRow, latestMove.X, latestMove.Y);
                        if (!string.Equals(nextHoveredBar, state.HoveredBarActionId, StringComparison.Ordinal) ||
                            !string.Equals(nextHoveredTopTab, state.HoveredTopTabActionId, StringComparison.Ordinal))
                        {
                            state.HoveredBarActionId = nextHoveredBar;
                            state.HoveredTopTabActionId = nextHoveredTopTab;
                            Render(data, settings, strings, state);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        SummaryAction? mouseAction = HandleMouseClick(mouseEv.Click, data, settings, strings, state);
                        if (mouseAction.HasValue)
                        {
                            return mouseAction.Value;
                        }

                        Render(data, settings, strings, state);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        state.DraggingScrollbar = -1;
                        SummaryAction? keyAction = HandleKeyPress(keyEv.Key, data, settings, strings, state);
                        if (keyAction.HasValue)
                        {
                            return keyAction.Value;
                        }

                        Render(data, settings, strings, state);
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
            ConsoleStrings strings,
            RenderState state)
        {
            if (!click.IsLeftButton)
            {
                return null;
            }

            // Top htop section tab bar hitboxes (disabled while viewing error details)
            if (!state.IsViewingErrorDetails && state.TopBarHitboxes.Count > 0)
            {
                int topBarRowOffset = click.Y - state.TopBarStartRow;
                if (topBarRowOffset >= 0)
                {
                    foreach (HtopHitbox hb in state.TopBarHitboxes)
                    {
                        if (hb.RowOffset == topBarRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                        {
                            state.DraggingScrollbar = -1;
                            return ExecuteAction(hb.ActionId, data, settings, strings, state);
                        }
                    }
                }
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
                        return ExecuteAction(hb.ActionId, data, settings, strings, state);
                    }
                }
            }

            // Clicking on the scrollbar jumps proportionally to that position
            if (TryHandleScrollbarPointer(click.X, click.Y, state, isDrag: false))
            {
                return null;
            }

            state.DraggingScrollbar = -1;
            return null;
        }

        private static void HandleMouseWheel(ConsoleMouseWheel wheel, RenderState state)
        {
            int delta = wheel.Delta > 0 ? -3 : 3;
            if (state.IsViewingErrorDetails)
            {
                ScrollErrorDetails(state, delta);
                return;
            }

            ScrollContent(state, delta);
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
            else if (inViewportRows && state.ScrollbarCol >= 0 && x == state.ScrollbarCol)
            {
                targetBar = state.IsViewingErrorDetails ? 1 : 0;
            }

            if (targetBar < 0)
            {
                return false;
            }

            state.DraggingScrollbar = targetBar;
            double ratio = state.ViewportRows <= 1
                ? 0.0
                : Math.Clamp((double)relY / (state.ViewportRows - 1), 0.0, 1.0);

            if (targetBar == 1)
            {
                int maxErr = Math.Max(0, state.ErrorDetailsTotalLines - state.ViewportRows);
                state.ErrorDetailsScrollOffset = Math.Clamp((int)Math.Round(ratio * maxErr), 0, maxErr);
            }
            else
            {
                int maxScroll = Math.Max(0, state.TotalLines - state.ViewportRows);
                state.ScrollOffset = Math.Clamp((int)Math.Round(ratio * maxScroll), 0, maxScroll);
            }

            return true;
        }

        private static SummaryAction? HandleKeyPress(
            ConsoleKeyEvent key,
            SummaryData data,
            ConsoleAppSettings settings,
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

                case ConsoleKey.D0:
                case ConsoleKey.NumPad0:
                    SelectTab(state, ActionTabAll);
                    return null;

                case ConsoleKey.D1:
                case ConsoleKey.NumPad1:
                    SelectTab(state, ActionTabGeneral);
                    return null;

                case ConsoleKey.D2:
                case ConsoleKey.NumPad2:
                    SelectTab(state, ActionTabWorkers);
                    return null;

                case ConsoleKey.D3:
                case ConsoleKey.NumPad3:
                    SelectTab(state, ActionTabDiagnostics);
                    return null;

                case ConsoleKey.LeftArrow:
                    SwitchTabByDelta(state, -1);
                    return null;

                case ConsoleKey.RightArrow:
                    SwitchTabByDelta(state, 1);
                    return null;

                case ConsoleKey.Tab:
                    SwitchTabByDelta(state, key.Shift ? -1 : 1);
                    return null;

                case ConsoleKey.UpArrow:
                case ConsoleKey.K:
                    ScrollContent(state, -1);
                    return null;

                case ConsoleKey.DownArrow:
                case ConsoleKey.J:
                    ScrollContent(state, 1);
                    return null;

                case ConsoleKey.PageUp:
                    ScrollContent(state, -Math.Max(1, state.ViewportRows - 1));
                    return null;

                case ConsoleKey.PageDown:
                    ScrollContent(state, Math.Max(1, state.ViewportRows - 1));
                    return null;

                case ConsoleKey.Home:
                    state.ScrollOffset = 0;
                    return null;

                case ConsoleKey.End:
                    state.ScrollOffset = Math.Max(0, state.TotalLines - state.ViewportRows);
                    return null;

                default:
                    return null;
            }
        }

        private static SummaryAction? ExecuteAction(
            string actionId,
            SummaryData data,
            ConsoleAppSettings settings,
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
                ActionTabAll or ActionTabGeneral or ActionTabWorkers or ActionTabDiagnostics => SelectTabAction(state, actionId),
                "quit" => SummaryAction.Quit,
                _ => null
            };
        }

        private static SummaryAction? SelectTabAction(RenderState state, string tabActionId)
        {
            SelectTab(state, tabActionId);
            return null;
        }

        internal static void SelectTab(RenderState state, string tabActionId)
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

        internal static void SwitchTabByDelta(RenderState state, int delta)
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

        private static void ScrollContent(RenderState state, int delta)
        {
            int maxScroll = Math.Max(0, state.TotalLines - state.ViewportRows);
            state.ScrollOffset = Math.Clamp(state.ScrollOffset + delta, 0, maxScroll);
        }

    }
}
