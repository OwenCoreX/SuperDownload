using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.Core.Helpers;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// User action returned by <see cref="HistoryScreen"/>.
    /// <see cref="HistoryScreen"/> 返回的用户操作。
    /// </summary>
    public enum HistoryAction
    {
        Back,
        Redownload
    }

    /// <summary>
    /// Result returned by <see cref="HistoryScreen.Show"/>.
    /// <see cref="HistoryScreen.Show"/> 返回的结果。
    /// </summary>
    public sealed record HistoryScreenResult(
        HistoryAction Action,
        DownloadHistoryEntry? SelectedEntry = null);

    /// <summary>
    /// Full-screen interactive <c>htop</c>-style download history browser with responsive table columns,
    /// mouse click/wheel/scrollbar support, inline detail view, file/folder actions, and deletion confirmation.
    /// 全屏交互式 <c>htop</c> 风格下载历史浏览器，支持响应式表格列、鼠标点击/滚轮/滚动条、详情视图、打开文件/目录与删除确认。
    /// </summary>
    public static partial class HistoryScreen
    {
        private static readonly Rgb TableHeaderBg = new(24, 52, 82);
        private static readonly Rgb SelectedRowBg = new(38, 79, 120);
        private static readonly Rgb DetailHeaderBg = new(30, 58, 95);
        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);
        private static readonly Rgb DangerConfirmBg = new(127, 29, 29);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseMoveEvent(ConsoleMouseMove Move) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record DragScreenEvent(ConsoleMouseClick Drag) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class ScreenState
        {
            public List<DownloadHistoryEntry> Entries { get; set; } = [];
            public int SelectedIndex { get; set; }
            public int TableScrollOffset { get; set; }
            public bool ShowDetail { get; set; }
            public int DetailScrollOffset { get; set; }
            public int DetailTotalLines { get; set; }
            public bool ConfirmingDelete { get; set; }
            public string? StatusMessage { get; set; }
            public Rgb StatusColor { get; set; } = UIColors.Cyan;

            // Layout metrics updated during Render
            public int TableContentStartRow { get; set; } = 2;
            public int ViewportRows { get; set; } = 1;
            public int ScrollbarCol { get; set; } = -1;
            public bool DraggingScrollbar { get; set; }
            public int BottomBarStartRow { get; set; }
            public string? HoveredBarActionId { get; set; }
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();

            public DownloadHistoryEntry? SelectedEntry =>
                Entries.Count > 0 && SelectedIndex >= 0 && SelectedIndex < Entries.Count
                    ? Entries[SelectedIndex]
                    : null;
        }

        private readonly record struct TableColumnLayout(
            int StatusWidth,
            int FileNameWidth,
            int SizeWidth,
            int SpeedWidth,
            int HashWidth,
            int TimeWidth,
            bool ShowSpeed,
            bool ShowHash,
            bool CompactTime);

        /// <summary>
        /// Displays the full-screen interactive download history screen and returns the chosen action.
        /// 显示全屏交互式下载历史界面并返回用户选择的操作。
        /// </summary>
        public static HistoryScreenResult Show(ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(strings);

            List<DownloadHistoryEntry> entries = DownloadHistoryStore.LoadAll();

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                WritePlainTextHistory(entries, strings.IsZhCn);
                return new HistoryScreenResult(HistoryAction.Back);
            }

            var state = new ScreenState
            {
                Entries = entries,
                SelectedIndex = 0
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
                Render(state, strings.IsZhCn);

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
                        Render(state, strings.IsZhCn);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        HandleMouseWheel(wheelEv.Wheel, state);
                        Render(state, strings.IsZhCn);
                        continue;
                    }

                    if (ev is DragScreenEvent dragEv)
                    {
                        if (HandleMouseDrag(dragEv.Drag, state))
                        {
                            Render(state, strings.IsZhCn);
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

                        string? nextHovered = HtopBar.HitTest(state.Hitboxes, state.BottomBarStartRow, latestMove.X, latestMove.Y);
                        if (!string.Equals(nextHovered, state.HoveredBarActionId, StringComparison.Ordinal))
                        {
                            state.HoveredBarActionId = nextHovered;
                            Render(state, strings.IsZhCn);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        HistoryScreenResult? mouseResult = HandleMouseClick(mouseEv.Click, state, strings.IsZhCn);
                        if (mouseResult != null)
                        {
                            return mouseResult;
                        }

                        Render(state, strings.IsZhCn);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        state.DraggingScrollbar = false;
                        HistoryScreenResult? keyResult = HandleKeyPress(keyEv.Key, state, strings.IsZhCn);
                        if (keyResult != null)
                        {
                            return keyResult;
                        }

                        Render(state, strings.IsZhCn);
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

        private static HistoryScreenResult? HandleKeyPress(ConsoleKeyEvent key, ScreenState state, bool isZh)
        {
            if (state.ConfirmingDelete)
            {
                switch (key.ConsoleKey)
                {
                    case ConsoleKey.Y:
                        ConfirmDeleteSelected(state, isZh);
                        return null;

                    case ConsoleKey.N:
                    case ConsoleKey.Escape:
                        state.ConfirmingDelete = false;
                        state.StatusMessage = null;
                        return null;

                    default:
                        return null;
                }
            }

            if (key.Ctrl && (key.ConsoleKey == ConsoleKey.Q || key.ConsoleKey == ConsoleKey.C))
            {
                return new HistoryScreenResult(HistoryAction.Back);
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Escape:
                    if (state.ShowDetail)
                    {
                        state.ShowDetail = false;
                        state.DetailScrollOffset = 0;
                        return null;
                    }

                    return new HistoryScreenResult(HistoryAction.Back);

                case ConsoleKey.Enter:
                case ConsoleKey.Spacebar:
                    return ExecuteAction("detail", state, isZh);

                case ConsoleKey.O:
                    return ExecuteAction("open_file", state, isZh);

                case ConsoleKey.D:
                    return ExecuteAction("open_folder", state, isZh);

                case ConsoleKey.R:
                    return ExecuteAction("redownload", state, isZh);

                case ConsoleKey.C:
                    return ExecuteAction("copy_url", state, isZh);

                case ConsoleKey.Delete:
                    return ExecuteAction("delete", state, isZh);

                case ConsoleKey.UpArrow:
                    if (state.ShowDetail)
                    {
                        ScrollDetail(state, -1);
                    }
                    else
                    {
                        MoveSelection(state, -1);
                    }

                    return null;

                case ConsoleKey.DownArrow:
                    if (state.ShowDetail)
                    {
                        ScrollDetail(state, 1);
                    }
                    else
                    {
                        MoveSelection(state, 1);
                    }

                    return null;

                case ConsoleKey.PageUp:
                    if (state.ShowDetail)
                    {
                        ScrollDetail(state, -Math.Max(1, state.ViewportRows - 1));
                    }
                    else
                    {
                        MoveSelection(state, -Math.Max(1, state.ViewportRows - 1));
                    }

                    return null;

                case ConsoleKey.PageDown:
                    if (state.ShowDetail)
                    {
                        ScrollDetail(state, Math.Max(1, state.ViewportRows - 1));
                    }
                    else
                    {
                        MoveSelection(state, Math.Max(1, state.ViewportRows - 1));
                    }

                    return null;

                case ConsoleKey.Home:
                    if (state.ShowDetail)
                    {
                        state.DetailScrollOffset = 0;
                    }
                    else if (state.Entries.Count > 0)
                    {
                        state.SelectedIndex = 0;
                        EnsureSelectionVisible(state);
                    }

                    return null;

                case ConsoleKey.End:
                    if (state.ShowDetail)
                    {
                        state.DetailScrollOffset = Math.Max(0, state.DetailTotalLines - state.ViewportRows);
                    }
                    else if (state.Entries.Count > 0)
                    {
                        state.SelectedIndex = state.Entries.Count - 1;
                        EnsureSelectionVisible(state);
                    }

                    return null;

                default:
                    return null;
            }
        }

        private static HistoryScreenResult? HandleMouseClick(ConsoleMouseClick click, ScreenState state, bool isZh)
        {
            if (!click.IsLeftButton)
            {
                return null;
            }

            // Bottom htop bar hitboxes
            int barRowOffset = click.Y - state.BottomBarStartRow;
            if (barRowOffset >= 0)
            {
                state.DraggingScrollbar = false;
                foreach (HtopHitbox hb in state.Hitboxes)
                {
                    if (hb.RowOffset == barRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                    {
                        return ExecuteAction(hb.ActionId, state, isZh);
                    }
                }

                return null;
            }

            // Scrollbar click
            if (TryHandleScrollbarPointer(click.X, click.Y, state, isDrag: false))
            {
                return null;
            }

            state.DraggingScrollbar = false;

            // Direct table row left-click selection
            if (!state.ShowDetail && !state.ConfirmingDelete && state.Entries.Count > 0)
            {
                int rowOffset = click.Y - state.TableContentStartRow;
                if (rowOffset >= 0 && rowOffset < state.ViewportRows)
                {
                    int targetIndex = state.TableScrollOffset + rowOffset;
                    if (targetIndex >= 0 && targetIndex < state.Entries.Count)
                    {
                        state.SelectedIndex = targetIndex;
                        state.StatusMessage = null;
                    }
                }
            }

            return null;
        }

        private static void HandleMouseWheel(ConsoleMouseWheel wheel, ScreenState state)
        {
            int delta = wheel.Delta > 0 ? -3 : 3;
            if (state.ShowDetail)
            {
                ScrollDetail(state, delta);
            }
            else if (state.Entries.Count > 0)
            {
                int maxScroll = Math.Max(0, state.Entries.Count - state.ViewportRows);
                state.TableScrollOffset = Math.Clamp(state.TableScrollOffset + delta, 0, maxScroll);
                if (state.SelectedIndex < state.TableScrollOffset)
                {
                    state.SelectedIndex = state.TableScrollOffset;
                }
                else if (state.SelectedIndex >= state.TableScrollOffset + state.ViewportRows)
                {
                    state.SelectedIndex = Math.Min(state.Entries.Count - 1, state.TableScrollOffset + state.ViewportRows - 1);
                }
            }
        }

        private static bool HandleMouseDrag(ConsoleMouseClick drag, ScreenState state)
        {
            if (!drag.IsLeftButton)
            {
                return false;
            }

            return TryHandleScrollbarPointer(drag.X, drag.Y, state, isDrag: true);
        }

        private static bool TryHandleScrollbarPointer(int x, int y, ScreenState state, bool isDrag)
        {
            if (state.ViewportRows <= 0 || state.ScrollbarCol < 0)
            {
                return false;
            }

            int relY = y - state.TableContentStartRow;
            bool inViewport = relY >= 0 && relY < state.ViewportRows;

            if (isDrag)
            {
                if (!state.DraggingScrollbar)
                {
                    return false;
                }

                relY = Math.Clamp(relY, 0, state.ViewportRows - 1);
            }
            else
            {
                if (!inViewport || x != state.ScrollbarCol)
                {
                    return false;
                }

                state.DraggingScrollbar = true;
            }

            double ratio = state.ViewportRows <= 1
                ? 0.0
                : Math.Clamp((double)relY / (state.ViewportRows - 1), 0.0, 1.0);

            if (state.ShowDetail)
            {
                int maxScroll = Math.Max(0, state.DetailTotalLines - state.ViewportRows);
                state.DetailScrollOffset = Math.Clamp((int)Math.Round(ratio * maxScroll), 0, maxScroll);
            }
            else
            {
                int maxScroll = Math.Max(0, state.Entries.Count - state.ViewportRows);
                state.TableScrollOffset = Math.Clamp((int)Math.Round(ratio * maxScroll), 0, maxScroll);
            }

            return true;
        }

        private static HistoryScreenResult? ExecuteAction(string actionId, ScreenState state, bool isZh)
        {
            DownloadHistoryEntry? selected = state.SelectedEntry;

            switch (actionId)
            {
                case "back":
                    if (state.ShowDetail)
                    {
                        state.ShowDetail = false;
                        state.DetailScrollOffset = 0;
                        return null;
                    }

                    return new HistoryScreenResult(HistoryAction.Back);

                case "detail":
                    if (selected != null)
                    {
                        state.ShowDetail = !state.ShowDetail;
                        state.DetailScrollOffset = 0;
                        state.StatusMessage = null;
                    }

                    return null;

                case "open_file":
                    if (selected == null)
                    {
                        return null;
                    }

                    if (!FileExistsSafe(selected.DestinationPath))
                    {
                        state.StatusMessage = isZh
                            ? $"文件不存在或已被移动: {selected.DestinationPath}"
                            : $"File does not exist on disk: {selected.DestinationPath}";
                        state.StatusColor = UIColors.Yellow;
                        return null;
                    }

                    if (TryOpenFile(selected.DestinationPath))
                    {
                        state.StatusMessage = isZh
                            ? $"已打开文件: {selected.FileName}"
                            : $"Opened file: {selected.FileName}";
                        state.StatusColor = UIColors.Green;
                    }
                    else
                    {
                        state.StatusMessage = isZh
                            ? $"无法打开文件: {selected.DestinationPath}"
                            : $"Failed to open file: {selected.DestinationPath}";
                        state.StatusColor = UIColors.Red;
                    }

                    return null;

                case "open_folder":
                    if (selected == null)
                    {
                        return null;
                    }

                    if (TryOpenFolderAndSelectFile(selected.DestinationPath))
                    {
                        state.StatusMessage = isZh
                            ? $"已打开所在目录: {Path.GetDirectoryName(selected.DestinationPath) ?? selected.DestinationPath}"
                            : $"Opened folder: {Path.GetDirectoryName(selected.DestinationPath) ?? selected.DestinationPath}";
                        state.StatusColor = UIColors.Green;
                    }
                    else
                    {
                        state.StatusMessage = isZh
                            ? $"目录不存在或无法打开: {selected.DestinationPath}"
                            : $"Folder does not exist or could not be opened: {selected.DestinationPath}";
                        state.StatusColor = UIColors.Yellow;
                    }

                    return null;

                case "redownload":
                    if (selected != null && !string.IsNullOrWhiteSpace(selected.Url))
                    {
                        return new HistoryScreenResult(HistoryAction.Redownload, selected);
                    }

                    return null;

                case "copy_url":
                    if (selected == null || string.IsNullOrWhiteSpace(selected.Url))
                    {
                        return null;
                    }

                    if (ClipboardHelper.TrySetText(selected.Url))
                    {
                        state.StatusMessage = isZh
                            ? $"已复制链接到剪贴板: {selected.Url}"
                            : $"Copied URL to clipboard: {selected.Url}";
                        state.StatusColor = UIColors.Green;
                    }
                    else
                    {
                        state.StatusMessage = isZh
                            ? "无法写入系统剪贴板。"
                            : "Failed to copy URL to clipboard.";
                        state.StatusColor = UIColors.Yellow;
                    }

                    return null;

                case "delete":
                    if (selected != null)
                    {
                        state.ConfirmingDelete = true;
                        state.StatusMessage = null;
                    }

                    return null;

                case "confirm_delete":
                    ConfirmDeleteSelected(state, isZh);
                    return null;

                case "cancel_delete":
                    state.ConfirmingDelete = false;
                    state.StatusMessage = null;
                    return null;

                default:
                    return null;
            }
        }

        private static void ConfirmDeleteSelected(ScreenState state, bool isZh)
        {
            state.ConfirmingDelete = false;
            DownloadHistoryEntry? selected = state.SelectedEntry;
            if (selected == null)
            {
                return;
            }

            try
            {
                DownloadHistoryStore.Remove(selected.Id);
            }
            catch
            {
                // Keep UI resilient even if disk write fails.
            }

            string removedName = selected.FileName;
            state.Entries.RemoveAt(state.SelectedIndex);

            if (state.Entries.Count == 0)
            {
                state.SelectedIndex = 0;
                state.TableScrollOffset = 0;
                state.ShowDetail = false;
                state.DetailScrollOffset = 0;
            }
            else
            {
                state.SelectedIndex = Math.Clamp(state.SelectedIndex, 0, state.Entries.Count - 1);
                EnsureSelectionVisible(state);
            }

            state.StatusMessage = isZh
                ? $"已删除历史记录: {removedName}"
                : $"Deleted history entry: {removedName}";
            state.StatusColor = UIColors.Cyan;
        }

        private static void MoveSelection(ScreenState state, int delta)
        {
            if (state.Entries.Count == 0)
            {
                return;
            }

            state.SelectedIndex = Math.Clamp(state.SelectedIndex + delta, 0, state.Entries.Count - 1);
            EnsureSelectionVisible(state);
            state.StatusMessage = null;
        }

        private static void EnsureSelectionVisible(ScreenState state)
        {
            int viewport = Math.Max(1, state.ViewportRows);
            if (state.SelectedIndex < state.TableScrollOffset)
            {
                state.TableScrollOffset = state.SelectedIndex;
            }
            else if (state.SelectedIndex >= state.TableScrollOffset + viewport)
            {
                state.TableScrollOffset = state.SelectedIndex - viewport + 1;
            }

            int maxScroll = Math.Max(0, state.Entries.Count - viewport);
            state.TableScrollOffset = Math.Clamp(state.TableScrollOffset, 0, maxScroll);
        }

        private static void ScrollDetail(ScreenState state, int delta)
        {
            int maxScroll = Math.Max(0, state.DetailTotalLines - state.ViewportRows);
            state.DetailScrollOffset = Math.Clamp(state.DetailScrollOffset + delta, 0, maxScroll);
        }

    }
}
