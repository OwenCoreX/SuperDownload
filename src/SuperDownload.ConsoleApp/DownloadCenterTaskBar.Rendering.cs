using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp
{
    public sealed partial class DownloadCenterTaskBar
    {
        private void RenderFullScreen(
            Action? renderHeader,
            ref int inputStartCol,
            ref int inputStartRow,
            List<char> buffer,
            int cursorIndex,
            ref int previousRenderedRowCount,
            string? activeProbingText = null)
        {
            try { Console.CursorVisible = false; } catch { }

            if (renderHeader != null)
            {
                _lastBarStartRow = -1;
                _lastBarRowCount = 0;
                _hitboxes.Clear();
                _contentHitboxes.Clear();

                AnsiWriter.ClearViewport();

                // Temporarily enable auto-wrap while rendering the flow-based header & prompt
                // so long paths/notices wrap cleanly instead of clipping at the right margin.
                bool toggledWrap = _vtEnabled && AnsiWriter.IsInAlternateScreen;
                if (toggledWrap)
                {
                    try { Console.Write("\x1b[?7h"); } catch { }
                }

                try
                {
                    renderHeader();
                }
                finally
                {
                    if (toggledWrap)
                    {
                        try { Console.Write("\x1b[?7l"); } catch { }
                    }
                }

                try
                {
                    inputStartCol = Console.CursorLeft;
                    inputStartRow = _vtEnabled && !AnsiWriter.IsInAlternateScreen
                        ? Math.Max(0, Console.CursorTop - Console.WindowTop)
                        : Console.CursorTop;
                }
                catch
                {
                    inputStartCol = 0;
                    inputStartRow = 0;
                }

                previousRenderedRowCount = 0;
            }
            else
            {
                ClearTaskBar();
            }

            int windowWidth = SafeWindowWidth();
            bool showingProbing = !string.IsNullOrEmpty(activeProbingText);
            List<char> displayBuffer = showingProbing ? new List<char>(activeProbingText!) : buffer;
            int displayCursor = showingProbing ? displayBuffer.Count : cursorIndex;
            List<string> wrappedLines = BuildWrappedInputLines(
                inputStartCol,
                displayBuffer,
                displayCursor,
                windowWidth,
                out int cursorRowOffset,
                out _);
            int requiredRows = Math.Max(wrappedLines.Count, cursorRowOffset + 1);

            EnsureRoomAboveBottomBar(ref inputStartRow, requiredRows);
            RenderTaskBar();
            if (showingProbing)
            {
                RedrawProbingStatus(ref inputStartRow, inputStartCol, activeProbingText!, ref previousRenderedRowCount);
            }
            else
            {
                RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
            }
        }

        private bool CheckWindowResize(
            Action? renderHeader,
            ref int inputStartCol,
            ref int inputStartRow,
            List<char> buffer,
            int cursorIndex,
            ref int previousRenderedRowCount,
            string? activeProbingText = null)
        {
            int curW = SafeWindowWidth();
            int curH = SafeWindowHeight();
            if (curW == _lastWindowWidth && curH == _lastWindowHeight)
            {
                return false;
            }

            RenderFullScreen(
                renderHeader,
                ref inputStartCol,
                ref inputStartRow,
                buffer,
                cursorIndex,
                ref previousRenderedRowCount,
                activeProbingText);
            return true;
        }

        private void RedrawProbingStatus(
            ref int inputStartRow,
            int inputStartCol,
            string probingText,
            ref int previousRenderedRowCount)
        {
            var probingChars = new List<char>(probingText);
            int windowWidth = SafeWindowWidth();
            List<string> lines = BuildWrappedInputLines(
                inputStartCol,
                probingChars,
                probingChars.Count,
                windowWidth,
                out _,
                out _);

            int totalRows = Math.Max(1, lines.Count);
            int viewportTop = GetViewportTopRow();
            int barRows = GetCurrentBarRowCount();
            int barTopRow = Math.Max(viewportTop, GetBottomRow() - barRows + 1);

            bool scrolled = inputStartRow + totalRows - 1 >= barTopRow;
            if (scrolled)
            {
                EnsureRoomAboveBottomBar(ref inputStartRow, totalRows);
                barTopRow = Math.Max(viewportTop, GetBottomRow() - GetCurrentBarRowCount() + 1);
            }

            int rowsToUpdate = Math.Max(totalRows, previousRenderedRowCount);

            try
            {
                Console.CursorVisible = false;
                Rgb cyan = UIColors.Cyan;

                for (int r = 0; r < rowsToUpdate; r++)
                {
                    int targetRow = inputStartRow + r;
                    if (targetRow < viewportTop || targetRow >= barTopRow)
                    {
                        break;
                    }

                    int startCol = r == 0 ? Math.Clamp(inputStartCol, 0, Math.Max(0, windowWidth - 1)) : 0;
                    string lineText = r < lines.Count ? lines[r] : string.Empty;

                    if (_vtEnabled)
                    {
                        Console.Write($"\x1b[{targetRow + 1};{startCol + 1}H\x1b[0;38;2;{cyan.R};{cyan.G};{cyan.B}m{lineText}\x1b[0m\x1b[K");
                    }
                    else
                    {
                        int maxBufCol = Math.Max(0, Console.BufferWidth - 1);
                        int maxBufRow = Math.Max(0, Console.BufferHeight - 1);
                        int safeCol = Math.Clamp(startCol, 0, maxBufCol);
                        int safeRow = Math.Clamp(targetRow, 0, maxBufRow);
                        int available = Math.Max(0, windowWidth - 1 - safeCol);
                        string fitted = TextWidth.Fit(lineText, available, padRight: true);
                        Console.SetCursorPosition(safeCol, safeRow);
                        var prevFg = Console.ForegroundColor;
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        Console.Write(fitted);
                        Console.ForegroundColor = prevFg;
                    }
                }

                previousRenderedRowCount = totalRows;

                if (scrolled)
                {
                    RenderTaskBar();
                }
            }
            catch
            {
                // Ignore transient console bounds errors.
            }
        }

        private void EnsureRoomAboveBottomBar(ref int inputStartRow, int requiredRows)
        {
            int viewportTop = GetViewportTopRow();
            int bottomRow = GetBottomRow();
            int barRows = GetCurrentBarRowCount();
            int barTopRow = Math.Max(viewportTop, bottomRow - barRows + 1);
            int endRow = inputStartRow + Math.Max(1, requiredRows) - 1;

            if (endRow < barTopRow)
            {
                return;
            }

            int maxScroll = Math.Max(1, SafeWindowHeight());
            int linesToScroll = Math.Min(endRow - barTopRow + 1, maxScroll);
            ClearTaskBar();

            try
            {
                Console.ResetColor();
                if (_vtEnabled)
                {
                    if (AnsiWriter.IsInAlternateScreen && barTopRow > 0)
                    {
                        // Scroll only the content region above the bottom taskbar (DECSTBM)
                        // so terminals do not push scrolled lines into scrollback.
                        Console.Write($"\x1b[1;{barTopRow}r\x1b[{barTopRow};1H{new string('\n', linesToScroll)}\x1b[r");
                    }
                    else
                    {
                        Console.Write($"\x1b[{bottomRow + 1};1H{new string('\n', linesToScroll)}");
                    }
                }
                else
                {
                    Console.SetCursorPosition(0, bottomRow);
                    for (int i = 0; i < linesToScroll; i++)
                    {
                        Console.WriteLine();
                    }
                }

                inputStartRow = Math.Max(viewportTop, inputStartRow - linesToScroll);
                ShiftContentHitboxes(-linesToScroll, viewportTop);
            }
            catch
            {
                // Ignore transient cursor bounds errors.
            }
        }

        private void RedrawInputBuffer(
            ref int inputStartRow,
            int inputStartCol,
            List<char> buffer,
            int cursorIndex,
            ref int previousRenderedRowCount)
        {
            int windowWidth = SafeWindowWidth();
            List<string> lines = BuildWrappedInputLines(
                inputStartCol,
                buffer,
                cursorIndex,
                windowWidth,
                out int cursorRowOffset,
                out int cursorCol);

            int totalRows = Math.Max(lines.Count, cursorRowOffset + 1);
            int viewportTop = GetViewportTopRow();
            int barRows = GetCurrentBarRowCount();
            int barTopRow = Math.Max(viewportTop, GetBottomRow() - barRows + 1);

            bool scrolled = inputStartRow + totalRows - 1 >= barTopRow;
            if (scrolled)
            {
                EnsureRoomAboveBottomBar(ref inputStartRow, totalRows);
                barTopRow = Math.Max(viewportTop, GetBottomRow() - GetCurrentBarRowCount() + 1);
            }

            int rowsToUpdate = Math.Max(totalRows, previousRenderedRowCount);

            try
            {
                Console.CursorVisible = false;
                Console.ResetColor();

                for (int r = 0; r < rowsToUpdate; r++)
                {
                    int targetRow = inputStartRow + r;
                    if (targetRow < viewportTop || targetRow >= barTopRow)
                    {
                        break;
                    }

                    int startCol = r == 0 ? Math.Clamp(inputStartCol, 0, Math.Max(0, windowWidth - 1)) : 0;
                    string lineText = r < lines.Count ? lines[r] : string.Empty;

                    if (_vtEnabled)
                    {
                        Console.Write($"\x1b[{targetRow + 1};{startCol + 1}H\x1b[0m{lineText}\x1b[K");
                    }
                    else
                    {
                        int maxBufCol = Math.Max(0, Console.BufferWidth - 1);
                        int maxBufRow = Math.Max(0, Console.BufferHeight - 1);
                        int safeCol = Math.Clamp(startCol, 0, maxBufCol);
                        int safeRow = Math.Clamp(targetRow, 0, maxBufRow);
                        int available = Math.Max(0, windowWidth - 1 - safeCol);
                        string fitted = TextWidth.Fit(lineText, available, padRight: true);
                        Console.SetCursorPosition(safeCol, safeRow);
                        Console.Write(fitted);
                    }
                }

                previousRenderedRowCount = totalRows;

                if (scrolled)
                {
                    RenderTaskBar();
                }

                SetCursorPositionSafe(cursorCol, inputStartRow + cursorRowOffset);
                Console.CursorVisible = true;
            }
            catch
            {
                try { Console.CursorVisible = true; } catch { }
            }
        }

        private void PlaceCursorAt(int inputStartCol, int inputStartRow, List<char> buffer, int cursorIndex)
        {
            int windowWidth = SafeWindowWidth();
            BuildWrappedInputLines(
                inputStartCol,
                buffer,
                cursorIndex,
                windowWidth,
                out int cursorRowOffset,
                out int cursorCol);

            SetCursorPositionSafe(cursorCol, inputStartRow + cursorRowOffset);
        }

        private void SetCursorPositionSafe(int col, int row)
        {
            try
            {
                if (_vtEnabled)
                {
                    int safeCol = Math.Clamp(col, 0, Math.Max(0, SafeWindowWidth() - 1));
                    int safeRow = Math.Clamp(row, 0, Math.Max(0, SafeWindowHeight() - 1));
                    Console.Write($"\x1b[{safeRow + 1};{safeCol + 1}H");
                }
                else
                {
                    Console.SetCursorPosition(
                        Math.Clamp(col, 0, Math.Max(0, Console.BufferWidth - 1)),
                        Math.Clamp(row, 0, Math.Max(0, Console.BufferHeight - 1)));
                }
            }
            catch
            {
                // Ignore out-of-bounds cursor moves during resize.
            }
        }

        private static List<string> BuildWrappedInputLines(
            int inputStartCol,
            List<char> buffer,
            int cursorIndex,
            int windowWidth,
            out int cursorRowOffset,
            out int cursorCol)
        {
            int safeWidth = Math.Max(1, windowWidth);
            int clampedStartCol = Math.Clamp(inputStartCol, 0, safeWidth - 1);
            int clampedCursor = Math.Clamp(cursorIndex, 0, buffer.Count);

            var lines = new List<string>();
            var currentLine = new StringBuilder();
            int rowOffset = 0;
            int col = clampedStartCol;
            cursorRowOffset = 0;
            cursorCol = clampedStartCol;

            for (int i = 0; i <= buffer.Count; i++)
            {
                if (i == clampedCursor)
                {
                    cursorRowOffset = rowOffset;
                    cursorCol = col;
                }

                if (i == buffer.Count)
                {
                    break;
                }

                char ch = buffer[i];
                int charWidth = TextWidth.IsWide(ch) ? 2 : 1;

                if (col + charWidth > safeWidth && col > 0)
                {
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();
                    rowOffset++;
                    col = 0;
                }

                currentLine.Append(ch);
                col += charWidth;

                if (col >= safeWidth)
                {
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();
                    rowOffset++;
                    col = 0;
                }
            }

            if (currentLine.Length > 0 || lines.Count == 0)
            {
                lines.Add(currentLine.ToString());
            }

            return lines;
        }

        private void RestoreCursorAfterExit(int inputStartCol, int inputStartRow, List<char> buffer)
        {
            PlaceCursorAt(inputStartCol, inputStartRow, buffer, buffer.Count);
            try { Console.CursorVisible = true; } catch { }
        }

        private void SyncClearButtonVisibility(int bufferCount)
        {
            bool hasContent = bufferCount > 0;
            if (_hasInputContent != hasContent)
            {
                _hasInputContent = hasContent;
                RenderTaskBar();
            }
        }

        private HtopItem[] BuildHtopItems()
        {
            return BuildHtopItems(_items, _hasInputContent, SensitiveDataDisplayState.IsMaskingEnabled);
        }

        internal static HtopItem[] BuildHtopItems(HtopTaskBarItem[] items, bool hasInputContent)
        {
            return BuildHtopItems(items, hasInputContent, SensitiveDataDisplayState.IsMaskingEnabled);
        }

        internal static HtopItem[] BuildHtopItems(HtopTaskBarItem[] items, bool hasInputContent, bool maskSensitiveData)
        {
            if (items == null || items.Length == 0)
            {
                return Array.Empty<HtopItem>();
            }

            var result = new List<HtopItem>(items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Action == DownloadCenterAction.ClearInput && !hasInputContent)
                {
                    continue;
                }

                string actionId = i.ToString(CultureInfo.InvariantCulture);
                if (items[i].Action == DownloadCenterAction.ToggleMaskSensitiveData)
                {
                    result.Add(HtopBar.CreateBooleanToggleItem(
                        items[i].KeyLabel,
                        items[i].TextLabel,
                        actionId,
                        maskSensitiveData,
                        items[i].TrueLabel ?? "是",
                        items[i].FalseLabel ?? "否"));
                    continue;
                }

                result.Add(new HtopItem(
                    items[i].KeyLabel,
                    items[i].TextLabel,
                    actionId));
            }

            return result.ToArray();
        }

        internal readonly record struct FooterBannerLine(string Text, Rgb Fg, ConsoleColor FallbackFg);

        internal static IReadOnlyList<string> BuildFooterNoticeLines(string? footerNotice, int barWidth)
        {
            if (string.IsNullOrWhiteSpace(footerNotice) || barWidth <= 0)
            {
                return Array.Empty<string>();
            }

            int contentWidth = barWidth > 2 ? barWidth - 2 : barWidth;
            return TextWidth.Wrap(footerNotice.Trim(), contentWidth);
        }

        internal static IReadOnlyList<FooterBannerLine> BuildFooterBannerLines(
            string? footerNotice,
            string? mouseOnboardingHint,
            int barWidth)
        {
            if (barWidth <= 0)
            {
                return Array.Empty<FooterBannerLine>();
            }

            var result = new List<FooterBannerLine>(4);
            foreach (string line in BuildFooterNoticeLines(footerNotice, barWidth))
            {
                result.Add(new FooterBannerLine(line, UIColors.White, ConsoleColor.White));
            }

            foreach (string line in BuildFooterNoticeLines(mouseOnboardingHint, barWidth))
            {
                result.Add(new FooterBannerLine(line, UIColors.Cyan, ConsoleColor.Cyan));
            }

            return result;
        }

        private int GetCurrentBarRowCount()
        {
            if (_lastBarRowCount > 0)
            {
                return _lastBarRowCount;
            }

            int barWidth = GetBarWidth();
            int noticeRows = BuildFooterBannerLines(_footerNotice, _mouseOnboardingHint, barWidth).Count;
            var rows = HtopBar.Layout(BuildHtopItems(), barWidth, out _);
            return noticeRows + Math.Max(1, rows.Count);
        }

        private void RenderTaskBar()
        {
            _lastWindowWidth = SafeWindowWidth();
            _lastWindowHeight = SafeWindowHeight();

            int viewportTop = GetViewportTopRow();
            int bottomRow = GetBottomRow();
            int barWidth = GetBarWidth();

            IReadOnlyList<FooterBannerLine> noticeLines = BuildFooterBannerLines(_footerNotice, _mouseOnboardingHint, barWidth);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(
                BuildHtopItems(),
                barWidth,
                out IReadOnlyList<HtopHitbox> layoutHitboxes,
                hoveredActionId: _hoveredActionId);

            int noticeRowCount = noticeLines.Count;
            int htopRowCount = Math.Max(1, rows.Count);
            int totalRowCount = noticeRowCount + htopRowCount;
            int regionStartRow = Math.Max(viewportTop, bottomRow - totalRowCount + 1);
            int htopStartRow = regionStartRow + noticeRowCount;

            // Clear any previously occupied rows that are outside the new bar region.
            if (_lastBarStartRow >= 0 && _lastBarRowCount > 0)
            {
                for (int r = _lastBarStartRow; r < _lastBarStartRow + _lastBarRowCount; r++)
                {
                    if (r < regionStartRow || r >= regionStartRow + totalRowCount)
                    {
                        AnsiWriter.ClearRow(r, barWidth);
                    }
                }
            }

            _hitboxes.Clear();

            try
            {
                int maxRowExclusive = _vtEnabled ? SafeWindowHeight() : Console.BufferHeight;
                for (int i = 0; i < noticeRowCount; i++)
                {
                    int targetRow = regionStartRow + i;
                    if (targetRow >= maxRowExclusive)
                    {
                        break;
                    }

                    FooterBannerLine bannerLine = noticeLines[i];
                    string noticeText = TextWidth.Fit($" {bannerLine.Text}", barWidth, padRight: true);
                    AnsiWriter.WriteAt(
                        0,
                        targetRow,
                        [new ColoredSegment(
                            noticeText,
                            Fg: bannerLine.Fg,
                            Bg: UIColors.DarkSlateBlueBg,
                            Bold: false,
                            FallbackFg: bannerLine.FallbackFg,
                            FallbackBg: ConsoleColor.DarkBlue)],
                        barWidth,
                        padRight: true,
                        padBg: UIColors.DarkSlateBlueBg);
                }

                for (int i = 0; i < rows.Count; i++)
                {
                    int targetRow = htopStartRow + i;
                    if (targetRow >= maxRowExclusive)
                    {
                        break;
                    }

                    AnsiWriter.WriteAt(0, targetRow, rows[i], barWidth, padRight: true);
                }

                if (rows.Count == 0 && htopStartRow < maxRowExclusive)
                {
                    AnsiWriter.ClearRow(htopStartRow, barWidth);
                }

                for (int i = 0; i < layoutHitboxes.Count; i++)
                {
                    HtopHitbox box = layoutHitboxes[i];
                    if (int.TryParse(box.ActionId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
                        index >= 0 && index < _items.Length)
                    {
                        _hitboxes.Add(new Hitbox(
                            htopStartRow + box.RowOffset,
                            box.StartCol,
                            box.EndColExclusive,
                            _items[index].Action,
                            box.ActionId));
                    }
                }

                _lastBarStartRow = regionStartRow;
                _lastBarRowCount = totalRowCount;
            }
            catch
            {
                try { Console.ResetColor(); } catch { }
            }
        }

        private void ClearTaskBar()
        {
            if (_lastBarStartRow >= 0 && _lastBarRowCount > 0)
            {
                int barWidth = GetBarWidth();
                for (int i = 0; i < _lastBarRowCount; i++)
                {
                    AnsiWriter.ClearRow(_lastBarStartRow + i, barWidth);
                }

                _lastBarStartRow = -1;
                _lastBarRowCount = 0;
            }

            _hitboxes.Clear();
            _hoveredActionId = null;
        }

        private string? TryHitTestTaskBarHover(int consoleX, int consoleY)
        {
            if (_lastBarStartRow < 0 || _lastBarRowCount <= 0 || _hitboxes.Count == 0)
            {
                return null;
            }

            int windowTop = 0;
            try { windowTop = Math.Max(0, Console.WindowTop); } catch { }
            int viewportY = consoleY - windowTop;

            for (int i = 0; i < _hitboxes.Count; i++)
            {
                Hitbox box = _hitboxes[i];
                int boxViewportRow = box.Row - windowTop;
                if ((consoleY == box.Row || viewportY == box.Row || consoleY == boxViewportRow) &&
                    consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                {
                    return box.ActionId;
                }
            }

            return null;
        }

        private void UpdateTaskBarHover(
            int consoleX,
            int consoleY,
            int inputStartCol,
            int inputStartRow,
            List<char> buffer,
            int cursorIndex,
            bool isProbing)
        {
            string? nextHover = TryHitTestTaskBarHover(consoleX, consoleY);
            if (string.Equals(nextHover, _hoveredActionId, StringComparison.Ordinal))
            {
                return;
            }

            _hoveredActionId = nextHover;
            try
            {
                if (!isProbing)
                {
                    Console.CursorVisible = false;
                }

                RenderTaskBar();

                if (!isProbing)
                {
                    PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    Console.CursorVisible = true;
                }
            }
            catch
            {
                if (!isProbing)
                {
                    try { Console.CursorVisible = true; } catch { }
                }
            }
        }

        internal bool TryHitTest(int consoleX, int consoleY, out DownloadCenterAction action, out int? taskIndex)
        {
            action = DownloadCenterAction.None;
            taskIndex = null;

            int windowTop = 0;
            try { windowTop = Math.Max(0, Console.WindowTop); } catch { }
            int viewportY = consoleY - windowTop;

            if (_lastBarStartRow >= 0 && _lastBarRowCount > 0)
            {
                foreach (Hitbox box in _hitboxes)
                {
                    int boxViewportRow = box.Row - windowTop;
                    if ((consoleY == box.Row || viewportY == box.Row || consoleY == boxViewportRow) &&
                        consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                    {
                        action = box.Action;
                        return true;
                    }
                }
            }

            foreach (ContentHitbox box in _contentHitboxes)
            {
                int boxViewportRow = box.Row - windowTop;
                if ((consoleY == box.Row || viewportY == box.Row || consoleY == boxViewportRow) &&
                    consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                {
                    action = box.Action;
                    taskIndex = box.TaskIndex;
                    return true;
                }
            }

            return false;
        }

        private void ShiftContentHitboxes(int rowDelta, int minRow)
        {
            if (rowDelta == 0 || _contentHitboxes.Count == 0)
            {
                return;
            }

            for (int i = _contentHitboxes.Count - 1; i >= 0; i--)
            {
                ContentHitbox box = _contentHitboxes[i];
                int newRow = box.Row + rowDelta;
                if (newRow < minRow)
                {
                    _contentHitboxes.RemoveAt(i);
                }
                else
                {
                    _contentHitboxes[i] = box with { Row = newRow };
                }
            }
        }

        private int GetViewportTopRow()
        {
            if (_vtEnabled)
            {
                return 0;
            }

            try
            {
                return Math.Max(0, Console.WindowTop);
            }
            catch
            {
                return 0;
            }
        }

        private int GetBottomRow()
        {
            if (_vtEnabled)
            {
                return Math.Max(0, SafeWindowHeight() - 1);
            }

            try
            {
                int bottom = Console.WindowTop + SafeWindowHeight() - 1;
                return Math.Clamp(bottom, 0, Math.Max(0, Console.BufferHeight - 1));
            }
            catch
            {
                return Math.Max(0, SafeWindowHeight() - 1);
            }
        }

        private int GetBarWidth()
        {
            int width = SafeWindowWidth();
            return _vtEnabled && AnsiWriter.IsInAlternateScreen
                ? Math.Max(1, width)
                : Math.Max(1, width - 1);
        }

        private static int SafeWindowWidth()
        {
            try
            {
                return Math.Max(1, Console.WindowWidth);
            }
            catch
            {
                return 80;
            }
        }

        private static int SafeWindowHeight()
        {
            try
            {
                return Math.Max(1, Console.WindowHeight);
            }
            catch
            {
                return 24;
            }
        }

        internal static bool TryEnableVirtualTerminalOutput()
        {
            if (!OperatingSystem.IsWindows())
            {
                return true;
            }

            return AnsiWriter.VtEnabled || AnsiWriter.TryEnableVirtualTerminalOutputOnce();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Coord
        {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputRecord
        {
            [FieldOffset(0)]
            public ushort EventType;

            [FieldOffset(4)]
            public KeyEventRecord KeyEvent;

            [FieldOffset(4)]
            public MouseEventRecord MouseEvent;
        }

        [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
        private struct KeyEventRecord
        {
            [FieldOffset(0)]
            public int bKeyDown;

            [FieldOffset(4)]
            public ushort wRepeatCount;

            [FieldOffset(6)]
            public ushort wVirtualKeyCode;

            [FieldOffset(8)]
            public ushort wVirtualScanCode;

            [FieldOffset(10)]
            public char UnicodeChar;

            [FieldOffset(12)]
            public uint dwControlKeyState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseEventRecord
        {
            public Coord dwMousePosition;
            public uint dwButtonState;
            public uint dwControlKeyState;
            public uint dwEventFlags;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr GetStdHandle(int nStdHandle);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetNumberOfConsoleInputEvents(IntPtr hConsoleInput, out uint lpcNumberOfEvents);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool ReadConsoleInputW(
            IntPtr hConsoleInput,
            InputRecord* lpBuffer,
            uint nLength,
            out uint lpNumberOfEventsRead);
    }
}
