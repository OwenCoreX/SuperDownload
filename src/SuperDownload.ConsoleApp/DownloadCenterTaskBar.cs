using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Persistence;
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
        Quit = 4,
        EditSettings = 5,
        Paste = 6,
        OpenHistory = 7,
        OpenAbout = 8,
        ClearInput = 9,
        ResumeTask = 10,
        ToggleMaskSensitiveData = 11
    }

    /// <summary>
    /// Result of reading user input or taskbar interaction in the Download Center.
    /// 下载中心读取用户输入或任务栏交互的结果。
    /// </summary>
    public readonly record struct DownloadCenterPromptResult(
        DownloadCenterAction Action,
        string? InputText = null,
        int? TaskIndex = null);

    /// <summary>
    /// Definition of a clickable htop-style button item rendered on the bottom taskbar.
    /// 底部 htop 风格任务栏上可点击按钮项的定义。
    /// </summary>
    public readonly record struct HtopTaskBarItem(
        string KeyLabel,
        string TextLabel,
        DownloadCenterAction Action,
        string? TrueLabel = null,
        string? FalseLabel = null);

    /// <summary>
    /// Renders a Linux htop-style clickable bottom taskbar while supporting full interactive line editing,
    /// paste, keyboard shortcuts (Ctrl+Q, F2), mouse clicks, and terminal resize.
    /// 渲染 Linux htop 风格的可点击底部任务栏，同时支持完整的交互式行编辑、粘贴、快捷键（Ctrl+Q、F2）、鼠标点击与窗口缩放。
    /// </summary>
    public sealed partial class DownloadCenterTaskBar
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
        private const uint RightmostButtonPressed = 0x0002;
        private const uint MouseMoved = 0x0001;
        private const uint MouseWheeled = 0x0004;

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
        private const ushort VkA = 0x41;
        private const ushort VkQ = 0x51;
        private const ushort VkV = 0x56;
        private const ushort VkF2 = 0x71;
        private const ushort VkF3 = 0x72;
        private const ushort VkF4 = 0x73;
        private const ushort VkF5 = 0x74;
        private const ushort VkF6 = 0x75;

        private readonly record struct Hitbox(int Row, int StartCol, int EndColExclusive, DownloadCenterAction Action, string ActionId);
        private readonly record struct ContentHitbox(int Row, int StartCol, int EndColExclusive, DownloadCenterAction Action, int? TaskIndex);

        private readonly HtopTaskBarItem[] _items;
        private readonly List<Hitbox> _hitboxes = [];
        private readonly List<ContentHitbox> _contentHitboxes = [];
        private readonly bool _vtEnabled;

        private int _lastBarStartRow = -1;
        private int _lastBarRowCount;
        private int _lastWindowWidth = -1;
        private int _lastWindowHeight = -1;
        private string? _footerNotice;
        private string? _mouseOnboardingHint;
        private bool _hasInputContent;
        private string? _hoveredActionId;

        public bool IsVtEnabled => _vtEnabled;

        public DownloadCenterTaskBar(params HtopTaskBarItem[] items)
        {
            _items = items ?? [];
            _vtEnabled = !Console.IsOutputRedirected && TryEnableVirtualTerminalOutput();
        }

        /// <summary>
        /// Registers a clickable region rendered in the Download Center header/content area.
        /// 注册下载中心头部或内容区域中渲染的可点击热区。
        /// </summary>
        public void RegisterContentHitbox(
            int row,
            int startCol,
            int endColExclusive,
            DownloadCenterAction action,
            int? taskIndex = null)
        {
            if (row < 0 || endColExclusive <= startCol)
            {
                return;
            }

            _contentHitboxes.Add(new ContentHitbox(row, startCol, endColExclusive, action, taskIndex));
        }

        /// <summary>
        /// Displays the htop-style bottom taskbar and waits for either a submitted line, hotkey, or taskbar mouse click.
        /// 显示 htop 风格底部任务栏，并等待用户提交输入、按下快捷键或点击任务栏按钮。
        /// </summary>
        public DownloadCenterPromptResult ReadPrompt(
            Action? renderHeader = null,
            string? footerNotice = null,
            Task<string?>? prefillUrlTask = null,
            string? probingStatusText = null,
            string? mouseOnboardingHint = null)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                renderHeader?.Invoke();
                string? line = Console.ReadLine();
                return line == null
                    ? new DownloadCenterPromptResult(DownloadCenterAction.Quit)
                    : new DownloadCenterPromptResult(DownloadCenterAction.SubmitInput, line);
            }

            _footerNotice = footerNotice;
            _mouseOnboardingHint = mouseOnboardingHint;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    return ReadPromptWindows(renderHeader, prefillUrlTask, probingStatusText);
                }

                return ReadPromptFallback(renderHeader, prefillUrlTask, probingStatusText);
            }
            finally
            {
                _footerNotice = null;
                _mouseOnboardingHint = null;
                _hasInputContent = false;
                _hoveredActionId = null;
            }
        }

        [SupportedOSPlatform("windows")]
        private DownloadCenterPromptResult ReadPromptWindows(
            Action? renderHeader,
            Task<string?>? prefillUrlTask,
            string? probingStatusText)
        {
            IntPtr inputHandle = GetStdHandle(StdInputHandle);
            if (inputHandle == IntPtr.Zero || inputHandle == new IntPtr(-1) ||
                !GetConsoleMode(inputHandle, out uint originalMode))
            {
                return ReadPromptFallback(renderHeader, prefillUrlTask, probingStatusText);
            }

            bool restored = false;
            var buffer = new List<char>(128);
            int cursorIndex = 0;
            int previousRenderedRowCount = 0;
            bool wasLeftButtonDown = false;
            bool wasRightButtonDown = false;
            bool prefillApplied = false;
            bool userEditedInput = false;

            int inputStartCol = 0;
            int inputStartRow = 0;

            using IDisposable? altScreen = renderHeader != null ? AnsiWriter.EnterAlternateScreen() : null;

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

                if (renderHeader == null)
                {
                    inputStartCol = Console.CursorLeft;
                    inputStartRow = Console.CursorTop;
                }

                TryApplyPendingPrefill(prefillUrlTask, ref prefillApplied, userEditedInput, buffer, ref cursorIndex);
                _hasInputContent = buffer.Count > 0;
                bool isProbing = prefillUrlTask != null && !prefillApplied;

                RenderFullScreen(
                    renderHeader,
                    ref inputStartCol,
                    ref inputStartRow,
                    buffer,
                    cursorIndex,
                    ref previousRenderedRowCount,
                    isProbing ? probingStatusText : null);

                var records = new InputRecord[64];

                while (true)
                {
                    bool resizedByPoll = CheckWindowResize(
                        renderHeader,
                        ref inputStartCol,
                        ref inputStartRow,
                        buffer,
                        cursorIndex,
                        ref previousRenderedRowCount,
                        isProbing ? probingStatusText : null);

                    bool prefillCompletedNow = TryCompletePendingPrefill(
                        prefillUrlTask,
                        ref prefillApplied,
                        userEditedInput,
                        buffer,
                        ref cursorIndex);
                    if (prefillCompletedNow)
                    {
                        isProbing = false;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                    }

                    if (!GetNumberOfConsoleInputEvents(inputHandle, out uint available) || available == 0)
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    uint readCount;
                    bool readOk;
                    unsafe
                    {
                        fixed (InputRecord* ptr = records)
                        {
                            readOk = ReadConsoleInputW(inputHandle, ptr, (uint)records.Length, out readCount);
                        }
                    }

                    if (!readOk)
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    bool bufferChanged = false;
                    bool cursorMoved = false;
                    bool resized = false;
                    bool hasHoverMove = false;
                    int hoverX = 0;
                    int hoverY = 0;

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
                            if ((rec.MouseEvent.dwEventFlags & MouseWheeled) != 0)
                            {
                                continue;
                            }

                            bool isLeftDown = (rec.MouseEvent.dwButtonState & FromLeft1stButtonPressed) != 0;
                            bool isRightDown = (rec.MouseEvent.dwButtonState & RightmostButtonPressed) != 0;
                            bool isMoved = (rec.MouseEvent.dwEventFlags & MouseMoved) != 0;

                            bool isLeftPress = isLeftDown && !wasLeftButtonDown && !isMoved;
                            bool isRightPress = isRightDown && !wasRightButtonDown && !isMoved;
                            wasLeftButtonDown = isLeftDown;
                            wasRightButtonDown = isRightDown;

                            if (isLeftPress && TryHitTest(rec.MouseEvent.dwMousePosition.X, rec.MouseEvent.dwMousePosition.Y, out DownloadCenterAction clickedAction, out int? clickedTaskIndex))
                            {
                                bool dismissedHint = DismissMouseOnboardingHint();

                                if (clickedAction == DownloadCenterAction.Paste)
                                {
                                    if (!isProbing && TryInsertClipboardText(buffer, ref cursorIndex))
                                    {
                                        bufferChanged = true;
                                    }
                                    else if (dismissedHint)
                                    {
                                        cursorMoved = true;
                                    }

                                    continue;
                                }

                                if (clickedAction == DownloadCenterAction.ClearInput)
                                {
                                    if (!isProbing && buffer.Count > 0)
                                    {
                                        buffer.Clear();
                                        cursorIndex = 0;
                                        bufferChanged = true;
                                    }
                                    else if (dismissedHint)
                                    {
                                        cursorMoved = true;
                                    }

                                    continue;
                                }

                                if (clickedAction == DownloadCenterAction.ToggleMaskSensitiveData)
                                {
                                    ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                                    continue;
                                }

                                ClearTaskBar();
                                RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                                return new DownloadCenterPromptResult(clickedAction, TaskIndex: clickedTaskIndex);
                            }

                            if (isRightPress)
                            {
                                bool dismissedHint = DismissMouseOnboardingHint();
                                if (!isProbing && TryInsertClipboardText(buffer, ref cursorIndex))
                                {
                                    bufferChanged = true;
                                }
                                else if (dismissedHint)
                                {
                                    cursorMoved = true;
                                }
                            }
                            else if (isMoved && !isLeftDown && !isRightDown)
                            {
                                hasHoverMove = true;
                                hoverX = rec.MouseEvent.dwMousePosition.X;
                                hoverY = rec.MouseEvent.dwMousePosition.Y;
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

                        // Ctrl+Q -> Quit (always allowed even while probing)
                        if (ctrlPressed && !altPressed && (vk == VkQ || ch == '\u0011'))
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(DownloadCenterAction.Quit);
                        }

                        // F6 -> Toggle sensitive URL data masking anytime
                        if (vk == VkF6 && ResolveFunctionKeyAction(vk) == DownloadCenterAction.ToggleMaskSensitiveData)
                        {
                            ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                            continue;
                        }

                        // Block typing, pasting, and submission while startup clipboard URL probe is running.
                        if (isProbing)
                        {
                            continue;
                        }

                        // Alt+A -> Open About & Diagnostics screen
                        if (altPressed && !ctrlPressed && (vk == VkA || ch is 'a' or 'A'))
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(DownloadCenterAction.OpenAbout);
                        }

                        // Ctrl+V -> Paste inline from clipboard
                        if (ctrlPressed && !altPressed && (vk == VkV || ch == '\u0016'))
                        {
                            if (TryInsertClipboardText(buffer, ref cursorIndex))
                            {
                                bufferChanged = true;
                            }

                            continue;
                        }

                        // F2 / F3 / F4 / F5 / F6 -> resolve against configured taskbar items with sensible defaults
                        if (vk is VkF2 or VkF3 or VkF4 or VkF5 or VkF6)
                        {
                            DownloadCenterAction fnAction = ResolveFunctionKeyAction(vk);
                            if (fnAction == DownloadCenterAction.ToggleMaskSensitiveData)
                            {
                                ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                                continue;
                            }

                            if (fnAction == DownloadCenterAction.Paste)
                            {
                                if (TryInsertClipboardText(buffer, ref cursorIndex))
                                {
                                    bufferChanged = true;
                                }

                                continue;
                            }

                            if (fnAction != DownloadCenterAction.None)
                            {
                                ClearTaskBar();
                                RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                                return new DownloadCenterPromptResult(fnAction);
                            }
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
                        if (!resizedByPoll ||
                            SafeWindowWidth() != _lastWindowWidth ||
                            SafeWindowHeight() != _lastWindowHeight)
                        {
                            RenderFullScreen(
                                renderHeader,
                                ref inputStartCol,
                                ref inputStartRow,
                                buffer,
                                cursorIndex,
                                ref previousRenderedRowCount,
                                isProbing ? probingStatusText : null);
                        }
                    }
                    else
                    {
                        if (bufferChanged)
                        {
                            userEditedInput = true;
                            SyncClearButtonVisibility(buffer.Count);
                            RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                        }
                        else if (cursorMoved)
                        {
                            PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                        }

                        if (hasHoverMove)
                        {
                            UpdateTaskBarHover(hoverX, hoverY, inputStartCol, inputStartRow, buffer, cursorIndex, isProbing);
                        }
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

        private DownloadCenterPromptResult ReadPromptFallback(
            Action? renderHeader,
            Task<string?>? prefillUrlTask,
            string? probingStatusText)
        {
            var buffer = new List<char>(128);
            int cursorIndex = 0;
            int previousRenderedRowCount = 0;
            int inputStartCol = 0;
            int inputStartRow = 0;
            bool prefillApplied = false;
            bool userEditedInput = false;

            using IDisposable? altScreen = renderHeader != null ? AnsiWriter.EnterAlternateScreen() : null;

            if (renderHeader == null)
            {
                inputStartCol = Console.CursorLeft;
                inputStartRow = Console.CursorTop;
            }

            TryApplyPendingPrefill(prefillUrlTask, ref prefillApplied, userEditedInput, buffer, ref cursorIndex);
            _hasInputContent = buffer.Count > 0;
            bool isProbing = prefillUrlTask != null && !prefillApplied;

            RenderFullScreen(
                renderHeader,
                ref inputStartCol,
                ref inputStartRow,
                buffer,
                cursorIndex,
                ref previousRenderedRowCount,
                isProbing ? probingStatusText : null);

            using IDisposable mouseTracking = ConsoleInput.EnableVtMouseTracking();
            var pendingKeys = new Queue<ConsoleKeyInfo>();

            try
            {
                while (true)
                {
                    if (TryCompletePendingPrefill(prefillUrlTask, ref prefillApplied, userEditedInput, buffer, ref cursorIndex))
                    {
                        isProbing = false;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                    }

                    ConsoleKeyInfo key;
                    if (pendingKeys.Count > 0)
                    {
                        key = pendingKeys.Dequeue();
                    }
                    else
                    {
                        if (!Console.KeyAvailable)
                        {
                            CheckWindowResize(
                                renderHeader,
                                ref inputStartCol,
                                ref inputStartRow,
                                buffer,
                                cursorIndex,
                                ref previousRenderedRowCount,
                                isProbing ? probingStatusText : null);
                            Thread.Sleep(20);
                            continue;
                        }

                        key = Console.ReadKey(intercept: true);
                    }

                    if (ConsoleInput.TryReadVtMouseEvent(key, pendingKeys, out ConsoleInput.VtMouseEvent mouseEvt))
                    {
                        if (mouseEvt.Kind == ConsoleInput.VtMouseEventKind.LeftClick &&
                            TryHitTest(mouseEvt.X, mouseEvt.Y, out DownloadCenterAction clickedAction, out int? clickedTaskIndex))
                        {
                            bool dismissedHint = DismissMouseOnboardingHint();

                            if (clickedAction == DownloadCenterAction.Paste)
                            {
                                if (!isProbing && TryInsertClipboardText(buffer, ref cursorIndex))
                                {
                                    userEditedInput = true;
                                    SyncClearButtonVisibility(buffer.Count);
                                    RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                                }
                                else if (dismissedHint && !isProbing)
                                {
                                    PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                                }

                                continue;
                            }

                            if (clickedAction == DownloadCenterAction.ClearInput)
                            {
                                if (!isProbing && buffer.Count > 0)
                                {
                                    buffer.Clear();
                                    cursorIndex = 0;
                                    userEditedInput = true;
                                    SyncClearButtonVisibility(buffer.Count);
                                    RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                                }
                                else if (dismissedHint && !isProbing)
                                {
                                    PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                                }

                                continue;
                            }

                            if (clickedAction == DownloadCenterAction.ToggleMaskSensitiveData)
                            {
                                ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                                continue;
                            }

                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(clickedAction, TaskIndex: clickedTaskIndex);
                        }

                        if (mouseEvt.Kind == ConsoleInput.VtMouseEventKind.RightClick)
                        {
                            bool dismissedHint = DismissMouseOnboardingHint();
                            if (!isProbing && TryInsertClipboardText(buffer, ref cursorIndex))
                            {
                                userEditedInput = true;
                                SyncClearButtonVisibility(buffer.Count);
                                RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                            }
                            else if (dismissedHint && !isProbing)
                            {
                                PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                            }
                        }
                        else if (mouseEvt.Kind == ConsoleInput.VtMouseEventKind.Move)
                        {
                            UpdateTaskBarHover(mouseEvt.X, mouseEvt.Y, inputStartCol, inputStartRow, buffer, cursorIndex, isProbing);
                        }

                        continue;
                    }

                    if ((key.Modifiers & ConsoleModifiers.Control) != 0 && key.Key == ConsoleKey.Q)
                    {
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        return new DownloadCenterPromptResult(DownloadCenterAction.Quit);
                    }

                    if (key.Key == ConsoleKey.F6 &&
                        ResolveFunctionKeyAction(VkF6) == DownloadCenterAction.ToggleMaskSensitiveData)
                    {
                        ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                        continue;
                    }

                    if (isProbing)
                    {
                        continue;
                    }

                    if ((key.Modifiers & ConsoleModifiers.Alt) != 0 && key.Key == ConsoleKey.A)
                    {
                        ClearTaskBar();
                        RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                        return new DownloadCenterPromptResult(DownloadCenterAction.OpenAbout);
                    }

                    if ((key.Modifiers & ConsoleModifiers.Control) != 0 && key.Key == ConsoleKey.V)
                    {
                        if (TryInsertClipboardText(buffer, ref cursorIndex))
                        {
                            userEditedInput = true;
                            SyncClearButtonVisibility(buffer.Count);
                            RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                        }

                        continue;
                    }

                    if (key.Key is ConsoleKey.F2 or ConsoleKey.F3 or ConsoleKey.F4 or ConsoleKey.F5 or ConsoleKey.F6)
                    {
                        ushort mappedVk = key.Key switch
                        {
                            ConsoleKey.F2 => VkF2,
                            ConsoleKey.F3 => VkF3,
                            ConsoleKey.F4 => VkF4,
                            ConsoleKey.F5 => VkF5,
                            _ => VkF6
                        };
                        DownloadCenterAction fnAction = ResolveFunctionKeyAction(mappedVk);
                        if (fnAction == DownloadCenterAction.ToggleMaskSensitiveData)
                        {
                            ToggleMaskSensitiveDataInPrompt(isProbing, inputStartCol, inputStartRow, buffer, cursorIndex);
                            continue;
                        }

                        if (fnAction == DownloadCenterAction.Paste)
                        {
                            if (TryInsertClipboardText(buffer, ref cursorIndex))
                            {
                                userEditedInput = true;
                                SyncClearButtonVisibility(buffer.Count);
                                RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                            }

                            continue;
                        }

                        if (fnAction != DownloadCenterAction.None)
                        {
                            ClearTaskBar();
                            RestoreCursorAfterExit(inputStartCol, inputStartRow, buffer);
                            return new DownloadCenterPromptResult(fnAction);
                        }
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
                        userEditedInput = true;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                    }
                    else if (key.Key == ConsoleKey.Delete && cursorIndex < buffer.Count)
                    {
                        buffer.RemoveAt(cursorIndex);
                        userEditedInput = true;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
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
                        userEditedInput = true;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                    }
                    else if (key.KeyChar >= ' ' && key.KeyChar != '\u007F')
                    {
                        buffer.Insert(cursorIndex, key.KeyChar);
                        cursorIndex++;
                        userEditedInput = true;
                        SyncClearButtonVisibility(buffer.Count);
                        RedrawInputBuffer(ref inputStartRow, inputStartCol, buffer, cursorIndex, ref previousRenderedRowCount);
                    }
                }
            }
            finally
            {
                ClearTaskBar();
            }
        }

        private bool DismissMouseOnboardingHint()
        {
            UiHintsStore.MarkMouseUsed();
            if (_mouseOnboardingHint == null)
            {
                return false;
            }

            _mouseOnboardingHint = null;
            RenderTaskBar();
            return true;
        }

        private void ToggleMaskSensitiveDataInPrompt(
            bool isProbing,
            int inputStartCol,
            int inputStartRow,
            List<char> buffer,
            int cursorIndex)
        {
            SensitiveDataDisplayState.Toggle();
            if (!isProbing)
            {
                try { Console.CursorVisible = false; } catch { }
            }

            RenderTaskBar();

            if (!isProbing)
            {
                PlaceCursorAt(inputStartCol, inputStartRow, buffer, cursorIndex);
                try { Console.CursorVisible = true; } catch { }
            }
        }

        private DownloadCenterAction ResolveFunctionKeyAction(ushort vk)
        {
            string keyLabel = vk switch
            {
                VkF2 => "F2",
                VkF3 => "F3",
                VkF4 => "F4",
                VkF5 => "F5",
                VkF6 => "F6",
                _ => string.Empty
            };

            if (!string.IsNullOrEmpty(keyLabel))
            {
                for (int i = 0; i < _items.Length; i++)
                {
                    if (string.Equals(_items[i].KeyLabel, keyLabel, StringComparison.OrdinalIgnoreCase))
                    {
                        return _items[i].Action;
                    }
                }
            }

            return vk switch
            {
                VkF2 => DownloadCenterAction.OpenSettings,
                VkF3 => DownloadCenterAction.EditSettings,
                VkF4 => DownloadCenterAction.OpenSaveDirectory,
                VkF5 => DownloadCenterAction.OpenHistory,
                _ => DownloadCenterAction.None
            };
        }

        private static bool TryInsertClipboardText(List<char> buffer, ref int cursorIndex)
        {
            string? clipText = ClipboardHelper.TryGetText();
            return TryInsertPrintableText(clipText, buffer, ref cursorIndex);
        }

        internal static bool TryCompletePendingPrefill(
            Task<string?>? prefillUrlTask,
            ref bool prefillApplied,
            bool userEditedInput,
            List<char> buffer,
            ref int cursorIndex)
        {
            if (prefillApplied || prefillUrlTask == null || !prefillUrlTask.IsCompleted)
            {
                return false;
            }

            TryApplyPendingPrefill(prefillUrlTask, ref prefillApplied, userEditedInput, buffer, ref cursorIndex);
            return true;
        }

        internal static bool TryApplyPendingPrefill(
            Task<string?>? prefillUrlTask,
            ref bool prefillApplied,
            bool userEditedInput,
            List<char> buffer,
            ref int cursorIndex)
        {
            if (prefillApplied || prefillUrlTask == null || !prefillUrlTask.IsCompleted)
            {
                return false;
            }

            prefillApplied = true;
            if (userEditedInput || buffer.Count > 0 || prefillUrlTask.Status != TaskStatus.RanToCompletion)
            {
                return false;
            }

            string? url = prefillUrlTask.Result;
            return TryInsertPrintableText(url, buffer, ref cursorIndex);
        }

        private static bool TryInsertPrintableText(string? text, List<char> buffer, ref int cursorIndex)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            bool inserted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c is '\r' or '\n' || c < ' ' || c == '\u007F')
                {
                    continue;
                }

                buffer.Insert(cursorIndex, c);
                cursorIndex++;
                inserted = true;
            }

            return inserted;
        }

    }
}
