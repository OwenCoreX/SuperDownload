using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp
{
    public sealed partial class DownloadCenterTaskBar
    {
        private void CheckWindowResize(
            ref int inputStartRow,
            int inputStartCol,
            List<char> buffer,
            int cursorIndex,
            ref int previousRenderedDisplayWidth)
        {
            int curW = Console.WindowWidth;
            int curH = Console.WindowHeight;
            if (curW == _lastWindowWidth && curH == _lastWindowHeight)
            {
                return;
            }

            ClearTaskBar();
            RenderTaskBar();
            RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
        }

        private void EnsureRoomAboveBottomBar(ref int inputStartRow, int requiredRows)
        {
            int barRows = GetCurrentBarRowCount();
            int barTopRow = Math.Max(Console.WindowTop, GetBottomRow() - barRows + 1);
            int endRow = inputStartRow + Math.Max(1, requiredRows) - 1;

            if (endRow < barTopRow)
            {
                return;
            }

            int linesToScroll = endRow - barTopRow + 1;
            int bottomRow = GetBottomRow();
            ClearTaskBar();

            try
            {
                Console.ResetColor();
                Console.SetCursorPosition(0, bottomRow);
                for (int i = 0; i < linesToScroll; i++)
                {
                    Console.WriteLine();
                }

                inputStartRow = Math.Max(Console.WindowTop, inputStartRow - linesToScroll);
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
            ref int previousRenderedDisplayWidth)
        {
            int windowWidth = Math.Max(1, Console.WindowWidth);
            string text = new string(buffer.ToArray());
            int currentDisplayWidth = TextWidth.Measure(text);
            int maxDisplayWidth = Math.Max(currentDisplayWidth, previousRenderedDisplayWidth);
            int requiredRows = ((inputStartCol + maxDisplayWidth) / windowWidth) + 1;

            int barRows = GetCurrentBarRowCount();
            int barTopRow = Math.Max(Console.WindowTop, GetBottomRow() - barRows + 1);
            bool scrolled = inputStartRow + requiredRows - 1 >= barTopRow;
            if (scrolled)
            {
                EnsureRoomAboveBottomBar(ref inputStartRow, requiredRows);
            }

            try
            {
                Console.CursorVisible = false;
                Console.ResetColor();
                Console.SetCursorPosition(
                    Math.Clamp(inputStartCol, 0, Math.Max(0, Console.BufferWidth - 1)),
                    Math.Clamp(inputStartRow, 0, Math.Max(0, Console.BufferHeight - 1)));
                Console.Write(text);

                int eraseCols = previousRenderedDisplayWidth - currentDisplayWidth;
                if (eraseCols > 0)
                {
                    Console.Write(new string(' ', eraseCols));
                }

                previousRenderedDisplayWidth = currentDisplayWidth;

                if (scrolled)
                {
                    RenderTaskBar();
                }

                PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                Console.CursorVisible = true;
            }
            catch
            {
                try { Console.CursorVisible = true; } catch { }
            }
        }

        private static void PlaceCursorAt(int inputStartCol, int inputStartRow, List<char> buffer, int cursorIndex)
        {
            int windowWidth = Math.Max(1, Console.WindowWidth);
            int widthBeforeCursor = 0;
            int limit = Math.Clamp(cursorIndex, 0, buffer.Count);
            for (int i = 0; i < limit; i++)
            {
                widthBeforeCursor += TextWidth.IsWide(buffer[i]) ? 2 : 1;
            }

            int totalCols = inputStartCol + widthBeforeCursor;
            int targetRow = inputStartRow + (totalCols / windowWidth);
            int targetCol = totalCols % windowWidth;

            try
            {
                Console.SetCursorPosition(
                    Math.Clamp(targetCol, 0, Math.Max(0, Console.BufferWidth - 1)),
                    Math.Clamp(targetRow, 0, Math.Max(0, Console.BufferHeight - 1)));
            }
            catch
            {
                // Ignore out-of-bounds cursor moves during resize.
            }
        }

        private static void RestoreCursorAfterExit(int inputStartCol, int inputStartRow, List<char> buffer)
        {
            PlaceCursorAt(inputStartCol, inputStartRow, buffer, buffer.Count);
            try { Console.CursorVisible = true; } catch { }
        }

        private HtopItem[] BuildHtopItems()
        {
            if (_items.Length == 0)
            {
                return Array.Empty<HtopItem>();
            }

            var result = new HtopItem[_items.Length];
            for (int i = 0; i < _items.Length; i++)
            {
                result[i] = new HtopItem(
                    _items[i].KeyLabel,
                    _items[i].TextLabel,
                    i.ToString(CultureInfo.InvariantCulture));
            }

            return result;
        }

        private int GetCurrentBarRowCount()
        {
            if (_lastBarRowCount > 0)
            {
                return _lastBarRowCount;
            }

            int safeWidth = Math.Max(1, Console.WindowWidth - 1);
            var rows = HtopBar.Layout(BuildHtopItems(), safeWidth, out _);
            return Math.Max(1, rows.Count);
        }

        private void RenderTaskBar()
        {
            _lastWindowWidth = Console.WindowWidth;
            _lastWindowHeight = Console.WindowHeight;

            int bottomRow = GetBottomRow();
            int safeWidth = Math.Max(1, Console.WindowWidth - 1);

            IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(
                BuildHtopItems(),
                safeWidth,
                out IReadOnlyList<HtopHitbox> layoutHitboxes);

            int rowCount = Math.Max(1, rows.Count);
            int barStartRow = Math.Max(Console.WindowTop, bottomRow - rowCount + 1);

            // Clear any previously occupied rows that are outside the new bar region.
            if (_lastBarStartRow >= 0 && _lastBarRowCount > 0)
            {
                for (int r = _lastBarStartRow; r < _lastBarStartRow + _lastBarRowCount; r++)
                {
                    if (r < barStartRow || r >= barStartRow + rowCount)
                    {
                        AnsiWriter.ClearRow(r, safeWidth);
                    }
                }
            }

            _hitboxes.Clear();

            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    int targetRow = barStartRow + i;
                    if (targetRow >= Console.BufferHeight)
                    {
                        break;
                    }

                    AnsiWriter.WriteAt(0, targetRow, rows[i], safeWidth, padRight: true);
                }

                if (rows.Count == 0)
                {
                    AnsiWriter.ClearRow(barStartRow, safeWidth);
                }

                for (int i = 0; i < layoutHitboxes.Count; i++)
                {
                    HtopHitbox box = layoutHitboxes[i];
                    if (int.TryParse(box.ActionId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
                        index >= 0 && index < _items.Length)
                    {
                        _hitboxes.Add(new Hitbox(
                            barStartRow + box.RowOffset,
                            box.StartCol,
                            box.EndColExclusive,
                            _items[index].Action));
                    }
                }

                _lastBarStartRow = barStartRow;
                _lastBarRowCount = rowCount;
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
                int safeWidth = Math.Max(1, Console.WindowWidth - 1);
                for (int i = 0; i < _lastBarRowCount; i++)
                {
                    AnsiWriter.ClearRow(_lastBarStartRow + i, safeWidth);
                }

                _lastBarStartRow = -1;
                _lastBarRowCount = 0;
            }

            _hitboxes.Clear();
        }

        private bool TryHitTest(int consoleX, int consoleY, out DownloadCenterAction action)
        {
            action = DownloadCenterAction.None;
            if (_lastBarStartRow < 0 || _lastBarRowCount <= 0)
            {
                return false;
            }

            int windowTop = Console.WindowTop;

            foreach (Hitbox box in _hitboxes)
            {
                int viewportRow = box.Row - windowTop;
                if ((consoleY == box.Row || consoleY == viewportRow) &&
                    consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                {
                    action = box.Action;
                    return true;
                }
            }

            return false;
        }

        private static int GetBottomRow()
        {
            int bottom = Console.WindowTop + Console.WindowHeight - 1;
            return Math.Clamp(bottom, 0, Math.Max(0, Console.BufferHeight - 1));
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
