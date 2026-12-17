using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Actions returned by the interactive Download Center prompt and bottom htop-style taskbar.
    /// 交互式下载中心输入提示与底部 htop 风格任务栏返回的动作类型。
    /// </summary>
    public enum DownloadCenterAction
    {
        None = 0,
        SubmitInput = 1,
        OpenSettings = 2,
        OpenSaveDirectory = 3,
        Quit = 4
    }

    /// <summary>
    /// Result of reading user input or taskbar interaction in the Download Center.
    /// 下载中心读取用户输入或任务栏交互的结果。
    /// </summary>
    public readonly record struct DownloadCenterPromptResult(
        DownloadCenterAction Action,
        string? InputText = null);

    /// <summary>
    /// Definition of a clickable htop-style button item rendered on the bottom taskbar.
    /// 底部 htop 风格任务栏上可点击按钮项的定义。
    /// </summary>
    public readonly record struct HtopTaskBarItem(
        string KeyLabel,
        string TextLabel,
        DownloadCenterAction Action);

    /// <summary>
    /// Renders a Linux htop-style clickable bottom taskbar while supporting full interactive line editing,
    /// paste, keyboard shortcuts (Ctrl+Q, F2), mouse clicks, and terminal resize.
    /// 渲染 Linux htop 风格的可点击底部任务栏，同时支持完整的交互式行编辑、粘贴、快捷键（Ctrl+Q、F2）、鼠标点击与窗口缩放。
    /// </summary>
    public sealed class DownloadCenterTaskBar
    {
        private const int StdInputHandle = -10;

        private const uint EnableProcessedInput = 0x0001;
        private const uint EnableLineInput = 0x0002;
        private const uint EnableEchoInput = 0x0004;
        private const uint EnableWindowInput = 0x0008;
        private const uint EnableMouseInput = 0x0010;
        private const uint EnableQuickEditMode = 0x0040;
        private const uint EnableExtendedFlags = 0x0080;
        private const uint EnableVirtualTerminalInput = 0x0200;

        private const ushort KeyEvent = 0x0001;
        private const ushort MouseEvent = 0x0002;
        private const ushort WindowBufferSizeEvent = 0x0004;

        private const uint FromLeft1stButtonPressed = 0x0001;
        private const uint MouseMoved = 0x0001;

        private const uint RightAltPressed = 0x0001;
        private const uint LeftAltPressed = 0x0002;
        private const uint RightCtrlPressed = 0x0004;
        private const uint LeftCtrlPressed = 0x0008;

        private const ushort VkBackspace = 0x08;
        private const ushort VkReturn = 0x0D;
        private const ushort VkEscape = 0x1B;
        private const ushort VkEnd = 0x23;
        private const ushort VkHome = 0x24;
        private const ushort VkLeft = 0x25;
        private const ushort VkRight = 0x27;
        private const ushort VkDelete = 0x2E;
        private const ushort VkQ = 0x51;
        private const ushort VkF2 = 0x71;
        private const ushort VkF3 = 0x72;

        private readonly record struct Hitbox(int Row, int StartCol, int EndColExclusive, DownloadCenterAction Action);

        private readonly HtopTaskBarItem[] _items;
        private readonly List<Hitbox> _hitboxes = [];
        private readonly bool _vtEnabled;

        private int _lastBarStartRow = -1;
        private int _lastBarRowCount;
        private int _lastWindowWidth = -1;
        private int _lastWindowHeight = -1;

        public bool IsVtEnabled => _vtEnabled;

        public DownloadCenterTaskBar(params HtopTaskBarItem[] items)
        {
            _items = items ?? [];
            _vtEnabled = !Console.IsOutputRedirected && TryEnableVirtualTerminalOutput();
        }

        /// <summary>
        /// Displays the htop-style bottom taskbar and waits for either a submitted line, hotkey, or taskbar mouse click.
        /// 显示 htop 风格底部任务栏，并等待用户提交输入、按下快捷键或点击任务栏按钮。
        /// </summary>
        public DownloadCenterPromptResult ReadPrompt()
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                string? line = Console.ReadLine();
                return line == null
                    ? new DownloadCenterPromptResult(DownloadCenterAction.Quit)
                    : new DownloadCenterPromptResult(DownloadCenterAction.SubmitInput, line);
            }

            if (OperatingSystem.IsWindows())
            {
                return ReadPromptWindows();
            }

            return ReadPromptFallback();
        }

        private DownloadCenterPromptResult ReadPromptWindows()
        {
            IntPtr inputHandle = GetStdHandle(StdInputHandle);
            if (inputHandle == IntPtr.Zero || inputHandle == new IntPtr(-1) ||
                !GetConsoleMode(inputHandle, out uint originalMode))
            {
                return ReadPromptFallback();
            }

            bool restored = false;
            var buffer = new List<char>(128);
            int cursorIndex = 0;
            int previousRenderedDisplayWidth = 0;
            bool wasLeftButtonDown = false;

            int inputStartCol = Console.CursorLeft;
            int inputStartRow = Console.CursorTop;

            try
            {
                // Enable mouse + window events, disable QuickEdit/LineInput/Echo/VT-input so clicks & shortcuts arrive cleanly.
                // 启用鼠标与窗口事件，关闭快速编辑/行缓冲/回显/VT输入模式，以便稳定捕获点击与快捷键。
                uint newMode = (originalMode | EnableProcessedInput | EnableMouseInput | EnableExtendedFlags | EnableWindowInput)
                               & ~EnableQuickEditMode
                               & ~EnableLineInput
                               & ~EnableEchoInput
                               & ~EnableVirtualTerminalInput;
                SetConsoleMode(inputHandle, newMode);

                EnsureRoomAboveBottomBar(ref inputStartRow, 1);
                RenderTaskBar();
                PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                try { Console.CursorVisible = true; } catch { }

                var records = new InputRecord[64];

                while (true)
                {
                    CheckWindowResize(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);

                    if (!GetNumberOfConsoleInputEvents(inputHandle, out uint available) || available == 0)
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    if (!ReadConsoleInputW(inputHandle, records, (uint)records.Length, out uint readCount))
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    bool bufferChanged = false;
                    bool cursorMoved = false;
                    bool resized = false;

                    for (int i = 0; i < readCount; i++)
                    {
                        ref InputRecord rec = ref records[i];

                        if (rec.EventType == WindowBufferSizeEvent)
                        {
                            resized = true;
                            continue;
                        }

                        if (rec.EventType == MouseEvent)
                        {
                            bool isLeftDown = (rec.MouseEvent.dwButtonState & FromLeft1stButtonPressed) != 0;
                            bool isClickPress = isLeftDown && !wasLeftButtonDown && (rec.MouseEvent.dwEventFlags & MouseMoved) == 0;
                            wasLeftButtonDown = isLeftDown;

                            if (isClickPress && TryHitTest(rec.MouseEvent.dwMousePosition.X, rec.MouseEvent.dwMousePosition.Y, out DownloadCenterAction clickedAction))
                            {
                                ClearTaskBar();
                                RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                                return new DownloadCenterPromptResult(clickedAction);
                            }

                            continue;
                        }

                        if (rec.EventType != KeyEvent || rec.KeyEvent.bKeyDown == 0)
                        {
                            continue;
                        }

                        ushort vk = rec.KeyEvent.wVirtualKeyCode;
                        char ch = rec.KeyEvent.UnicodeChar;
                        uint ctrlState = rec.KeyEvent.dwControlKeyState;
                        bool ctrlPressed = (ctrlState & (LeftCtrlPressed | RightCtrlPressed)) != 0;
                        bool altPressed = (ctrlState & (LeftAltPressed | RightAltPressed)) != 0;

                        // Ctrl+Q -> Quit
                        if (ctrlPressed && !altPressed && (vk == VkQ || ch == '\u0011'))
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(DownloadCenterAction.Quit);
                        }

                        // F2 -> Open Settings (.jsonc)
                        if (vk == VkF2)
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(DownloadCenterAction.OpenSettings);
                        }

                        // F3 -> Open Save Directory
                        if (vk == VkF3)
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(DownloadCenterAction.OpenSaveDirectory);
                        }

                        // Enter -> Submit
                        if (vk == VkReturn || ch == '\r' || ch == '\n')
                        {
                            string submitted = new string(buffer.ToArray());
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            Console.WriteLine();
                            return new DownloadCenterPromptResult(DownloadCenterAction.SubmitInput, submitted);
                        }

                        if (vk == VkBackspace)
                        {
                            if (cursorIndex > 0)
                            {
                                buffer.RemoveAt(cursorIndex - 1);
                                cursorIndex--;
                                bufferChanged = true;
                            }
                            continue;
                        }

                        if (vk == VkDelete)
                        {
                            if (cursorIndex < buffer.Count)
                            {
                                buffer.RemoveAt(cursorIndex);
                                bufferChanged = true;
                            }
                            continue;
                        }

                        if (vk == VkLeft)
                        {
                            if (cursorIndex > 0)
                            {
                                cursorIndex--;
                                cursorMoved = true;
                            }
                            continue;
                        }

                        if (vk == VkRight)
                        {
                            if (cursorIndex < buffer.Count)
                            {
                                cursorIndex++;
                                cursorMoved = true;
                            }
                            continue;
                        }

                        if (vk == VkHome)
                        {
                            if (cursorIndex != 0)
                            {
                                cursorIndex = 0;
                                cursorMoved = true;
                            }
                            continue;
                        }

                        if (vk == VkEnd)
                        {
                            if (cursorIndex != buffer.Count)
                            {
                                cursorIndex = buffer.Count;
                                cursorMoved = true;
                            }
                            continue;
                        }

                        if (vk == VkEscape)
                        {
                            if (buffer.Count > 0)
                            {
                                buffer.Clear();
                                cursorIndex = 0;
                                bufferChanged = true;
                            }
                            continue;
                        }

                        // Printable character (allow AltGr where both Ctrl and Alt are set).
                        if (ch >= ' ' && ch != '\u007F' && (!ctrlPressed || altPressed))
                        {
                            buffer.Insert(cursorIndex, ch);
                            cursorIndex++;
                            bufferChanged = true;
                        }
                    }

                    if (resized)
                    {
                        ClearTaskBar();
                        RenderTaskBar();
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                    else if (bufferChanged)
                    {
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                    else if (cursorMoved)
                    {
                        PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    }
                }
            }
            finally
            {
                ClearTaskBar();
                if (!restored)
                {
                    try
                    {
                        SetConsoleMode(inputHandle, originalMode);
                    }
                    catch
                    {
                        // Ignore mode restore failures.
                    }
                    restored = true;
                }
            }
        }

        private DownloadCenterPromptResult ReadPromptFallback()
        {
            var buffer = new List<char>(128);
            int cursorIndex = 0;
            int previousRenderedDisplayWidth = 0;
            int inputStartCol = Console.CursorLeft;
            int inputStartRow = Console.CursorTop;

            EnsureRoomAboveBottomBar(ref inputStartRow, 1);
            RenderTaskBar();
            PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);

            try
            {
                while (true)
                {
                    ConsoleKeyInfo key = Console.ReadKey(intercept: true);

                    if ((key.Modifiers & ConsoleModifiers.Control) != 0 && key.Key == ConsoleKey.Q)
                    {
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        return new DownloadCenterPromptResult(DownloadCenterAction.Quit);
                    }

                    if (key.Key == ConsoleKey.F2)
                    {
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        return new DownloadCenterPromptResult(DownloadCenterAction.OpenSettings);
                    }

                    if (key.Key == ConsoleKey.F3)
                    {
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        return new DownloadCenterPromptResult(DownloadCenterAction.OpenSaveDirectory);
                    }

                    if (key.Key == ConsoleKey.Enter)
                    {
                        string submitted = new string(buffer.ToArray());
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        Console.WriteLine();
                        return new DownloadCenterPromptResult(DownloadCenterAction.SubmitInput, submitted);
                    }

                    if (key.Key == ConsoleKey.Backspace && cursorIndex > 0)
                    {
                        buffer.RemoveAt(cursorIndex - 1);
                        cursorIndex--;
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                    else if (key.Key == ConsoleKey.Delete && cursorIndex < buffer.Count)
                    {
                        buffer.RemoveAt(cursorIndex);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                    else if (key.Key == ConsoleKey.LeftArrow && cursorIndex > 0)
                    {
                        cursorIndex--;
                        PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    }
                    else if (key.Key == ConsoleKey.RightArrow && cursorIndex < buffer.Count)
                    {
                        cursorIndex++;
                        PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    }
                    else if (key.Key == ConsoleKey.Home)
                    {
                        cursorIndex = 0;
                        PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    }
                    else if (key.Key == ConsoleKey.End)
                    {
                        cursorIndex = buffer.Count;
                        PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                    }
                    else if (key.Key == ConsoleKey.Escape)
                    {
                        buffer.Clear();
                        cursorIndex = 0;
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                    else if (key.KeyChar >= ' ' && key.KeyChar != '\u007F')
                    {
                        buffer.Insert(cursorIndex, key.KeyChar);
                        cursorIndex++;
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedDisplayWidth);
                    }
                }
            }
            finally
            {
                ClearTaskBar();
            }
        }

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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNumberOfConsoleInputEvents(IntPtr hConsoleInput, out uint lpcNumberOfEvents);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ReadConsoleInputW(
            IntPtr hConsoleInput,
            [Out] InputRecord[] lpBuffer,
            uint nLength,
            out uint lpNumberOfEventsRead);
    }
}
