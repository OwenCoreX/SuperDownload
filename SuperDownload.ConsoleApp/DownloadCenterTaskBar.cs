using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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
        private const int StdOutputHandle = -11;

        private const uint EnableProcessedInput = 0x0001;
        private const uint EnableLineInput = 0x0002;
        private const uint EnableEchoInput = 0x0004;
        private const uint EnableWindowInput = 0x0008;
        private const uint EnableMouseInput = 0x0010;
        private const uint EnableQuickEditMode = 0x0040;
        private const uint EnableExtendedFlags = 0x0080;
        private const uint EnableVirtualTerminalInput = 0x0200;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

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

        private readonly record struct Hitbox(int StartCol, int EndColExclusive, DownloadCenterAction Action);

        private readonly HtopTaskBarItem[] _items;
        private readonly List<Hitbox> _hitboxes = [];
        private readonly bool _vtEnabled;

        private int _lastBarRow = -1;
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
            int bottomRow = GetBottomRow();
            int endRow = inputStartRow + Math.Max(1, requiredRows) - 1;

            if (endRow < bottomRow)
            {
                return;
            }

            int linesToScroll = endRow - bottomRow + 1;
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
            int currentDisplayWidth = MeasureDisplayWidth(text);
            int maxDisplayWidth = Math.Max(currentDisplayWidth, previousRenderedDisplayWidth);
            int requiredRows = ((inputStartCol + maxDisplayWidth) / windowWidth) + 1;

            int bottomRow = GetBottomRow();
            bool scrolled = inputStartRow + requiredRows - 1 >= bottomRow;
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
                widthBeforeCursor += IsWideCharacter(buffer[i]) ? 2 : 1;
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

        private void RenderTaskBar()
        {
            _lastWindowWidth = Console.WindowWidth;
            _lastWindowHeight = Console.WindowHeight;

            int bottomRow = GetBottomRow();
            int safeWidth = Math.Max(1, Console.WindowWidth - 1);

            if (_lastBarRow >= 0 && _lastBarRow != bottomRow)
            {
                ClearRow(_lastBarRow);
            }

            _hitboxes.Clear();

            try
            {
                Console.SetCursorPosition(0, bottomRow);
                Console.ResetColor();

                int currentCol = 0;

                for (int i = 0; i < _items.Length; i++)
                {
                    if (currentCol >= safeWidth)
                    {
                        break;
                    }

                    HtopTaskBarItem item = _items[i];
                    bool isLastItem = i == _items.Length - 1;

                    int itemStartCol = currentCol;

                    // htop key cap: light gray text on default/black background (e.g. "F2", "Ctrl+Q").
                    // htop 按键帽：浅灰字 + 默认/黑底（如 "F2"、"Ctrl+Q"）。
                    string keyPart = FitToDisplayWidth(item.KeyLabel, safeWidth - currentCol, padRight: false);
                    int keyWidth = MeasureDisplayWidth(keyPart);
                    if (keyWidth > 0)
                    {
                        WriteHtopKeyCap(keyPart);
                        currentCol += keyWidth;
                    }

                    if (currentCol < safeWidth)
                    {
                        // htop label block: black text on cyan background with 1-space leading padding and no trailing gap;
                        // the last item extends its cyan bar all the way to the right edge of the window.
                        // htop 标签块：黑字 + 青色底，左侧留 1 格间距，右侧紧凑衔接下一项；最后一项延伸至窗口最右侧。
                        string paddedLabel = $" {item.TextLabel}";
                        string labelPart = FitToDisplayWidth(
                            paddedLabel,
                            safeWidth - currentCol,
                            padRight: isLastItem);
                        int labelWidth = MeasureDisplayWidth(labelPart);
                        if (labelWidth > 0)
                        {
                            WriteHtopLabelBlock(labelPart);
                            currentCol += labelWidth;
                        }
                    }

                    if (currentCol > itemStartCol)
                    {
                        _hitboxes.Add(new Hitbox(itemStartCol, currentCol, item.Action));
                    }
                }

                if (currentCol < safeWidth)
                {
                    Console.ResetColor();
                    Console.Write(new string(' ', safeWidth - currentCol));
                }

                Console.ResetColor();
                _lastBarRow = bottomRow;
            }
            catch
            {
                Console.ResetColor();
            }
        }

        private void ClearTaskBar()
        {
            if (_lastBarRow >= 0)
            {
                ClearRow(_lastBarRow);
                _lastBarRow = -1;
            }

            _hitboxes.Clear();
        }

        private static void ClearRow(int row)
        {
            if (row < 0 || row >= Console.BufferHeight)
            {
                return;
            }

            int safeWidth = Math.Max(1, Console.WindowWidth - 1);
            try
            {
                Console.ResetColor();
                Console.SetCursorPosition(0, row);
                Console.Write(new string(' ', safeWidth));
            }
            catch
            {
                // Ignore transient bounds errors during resize.
            }
        }

        private bool TryHitTest(int consoleX, int consoleY, out DownloadCenterAction action)
        {
            action = DownloadCenterAction.None;
            if (_lastBarRow < 0)
            {
                return false;
            }

            int viewportBarRow = _lastBarRow - Console.WindowTop;
            if (consoleY != _lastBarRow && consoleY != viewportBarRow)
            {
                return false;
            }

            foreach (Hitbox box in _hitboxes)
            {
                if (consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                {
                    action = box.Action;
                    return true;
                }
            }

            return false;
        }

        private void WriteHtopKeyCap(string text)
        {
            if (_vtEnabled)
            {
                Console.Write($"\x1b[0;37m{text}\x1b[0m");
            }
            else
            {
                Console.ResetColor();
                Console.ForegroundColor = ConsoleColor.Gray;
                Console.Write(text);
                Console.ResetColor();
            }
        }

        private void WriteHtopLabelBlock(string text)
        {
            if (_vtEnabled)
            {
                // Classic Linux htop style: crisp black text on vibrant cyan (#00AFD7).
                // 经典 Linux htop 样式：纯黑文字 + 青色高亮底块 (#00AFD7)。
                Console.Write($"\x1b[48;2;0;175;215;38;2;0;0;0m{text}\x1b[0m");
            }
            else
            {
                Console.BackgroundColor = ConsoleColor.Cyan;
                Console.ForegroundColor = ConsoleColor.Black;
                Console.Write(text);
                Console.ResetColor();
            }
        }

        private static int GetBottomRow()
        {
            int bottom = Console.WindowTop + Console.WindowHeight - 1;
            return Math.Clamp(bottom, 0, Math.Max(0, Console.BufferHeight - 1));
        }

        private static int MeasureDisplayWidth(string text)
        {
            int width = 0;
            foreach (char ch in text)
            {
                width += IsWideCharacter(ch) ? 2 : 1;
            }
            return width;
        }

        private static string FitToDisplayWidth(string text, int maxColumns, bool padRight)
        {
            if (maxColumns <= 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            int currentWidth = 0;

            foreach (char ch in text)
            {
                if (ch is '\r' or '\n')
                {
                    continue;
                }

                int charWidth = IsWideCharacter(ch) ? 2 : 1;
                if (currentWidth + charWidth > maxColumns)
                {
                    break;
                }

                sb.Append(ch);
                currentWidth += charWidth;
            }

            if (padRight && currentWidth < maxColumns)
            {
                sb.Append(' ', maxColumns - currentWidth);
            }

            return sb.ToString();
        }

        private static bool IsWideCharacter(char ch)
        {
            return (ch >= 0x1100 && ch <= 0x115F) ||
                   (ch >= 0x2E80 && ch <= 0xA4CF) ||
                   (ch >= 0xAC00 && ch <= 0xD7A3) ||
                   (ch >= 0xF900 && ch <= 0xFAFF) ||
                   (ch >= 0xFE10 && ch <= 0xFE6F) ||
                   (ch >= 0xFF00 && ch <= 0xFF60) ||
                   (ch >= 0xFFE0 && ch <= 0xFFE6);
        }

        internal static bool TryEnableVirtualTerminalOutput()
        {
            if (!OperatingSystem.IsWindows())
            {
                return true;
            }

            try
            {
                IntPtr handle = GetStdHandle(StdOutputHandle);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                {
                    return false;
                }

                if (!GetConsoleMode(handle, out uint mode))
                {
                    return false;
                }

                if ((mode & EnableVirtualTerminalProcessing) != 0)
                {
                    return true;
                }

                return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
            }
            catch
            {
                return false;
            }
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
