using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Persistence;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Represents a mouse click event captured from the console input buffer.
    /// 表示从控制台输入缓冲区捕获的鼠标点击事件。
    /// </summary>
    public readonly record struct ConsoleMouseClick(int X, int Y, bool IsLeftButton);

    /// <summary>
    /// Represents a mouse pointer hover/move event captured from the console input buffer.
    /// 表示从控制台输入缓冲区捕获的鼠标悬停/移动事件。
    /// </summary>
    public readonly record struct ConsoleMouseMove(int X, int Y);

    /// <summary>
    /// Represents a mouse wheel scroll event captured from the console input buffer.
    /// <c>Delta &gt; 0</c> indicates scrolling up; <c>Delta &lt; 0</c> indicates scrolling down.
    /// 表示从控制台输入缓冲区捕获的鼠标滚轮事件。<c>Delta &gt; 0</c> 为向上滚动，<c>Delta &lt; 0</c> 为向下滚动。
    /// </summary>
    public readonly record struct ConsoleMouseWheel(int X, int Y, int Delta);

    /// <summary>
    /// Represents a keyboard press event with virtual key code, Unicode character, and modifier flags.
    /// 表示包含虚拟键码、Unicode 字符与修饰键状态的键盘按键事件。
    /// </summary>
    public readonly record struct ConsoleKeyEvent(
        ushort VirtualKeyCode,
        char UnicodeChar,
        bool Ctrl,
        bool Alt,
        bool Shift,
        ConsoleKey ConsoleKey);

    /// <summary>
    /// Unified cross-platform console input reader supporting Windows <c>ReadConsoleInputW</c>
    /// (keyboard, mouse clicks, and window resize) with non-Windows <see cref="Console.ReadKey(bool)"/> fallback.
    /// 统一的跨平台控制台输入读取器，在 Windows 上使用 <c>ReadConsoleInputW</c> 捕获键盘、鼠标点击与窗口缩放，
    /// 在非 Windows 平台自动回退至 <see cref="Console.ReadKey(bool)"/>。
    /// </summary>
    public sealed partial class ConsoleInput : IDisposable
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

        private const ushort KeyEventType = 0x0001;
        private const ushort MouseEventType = 0x0002;
        private const ushort WindowBufferSizeEventType = 0x0004;

        private const uint FromLeft1stButtonPressed = 0x0001;
        private const uint RightmostButtonPressed = 0x0002;
        private const uint MouseMovedFlag = 0x0001;
        private const uint MouseWheeled = 0x0004;

        private const uint RightAltPressed = 0x0001;
        private const uint LeftAltPressed = 0x0002;
        private const uint RightCtrlPressed = 0x0004;
        private const uint LeftCtrlPressed = 0x0008;
        private const uint ShiftPressed = 0x0010;

        private readonly object _stateLock = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        private IntPtr _inputHandle = IntPtr.Zero;
        private uint _originalMode;
        private bool _hasOriginalMode;
        private bool _wasLeftButtonDown;
        private bool _wasRightButtonDown;
        private int _lastHoverX = -1;
        private int _lastHoverY = -1;
        private int _lastWindowWidth = -1;
        private int _lastWindowHeight = -1;
        private bool _started;
        private bool _disposed;

        public event Action<ConsoleKeyEvent>? KeyPressed;
        public event Action<ConsoleMouseClick>? MouseClicked;
        public event Action<ConsoleMouseWheel>? MouseWheelScrolled;
        public event Action<ConsoleMouseClick>? MouseRightClicked;
        public event Action<ConsoleMouseClick>? MouseDragged;
        public event Action<ConsoleMouseMove>? MouseMoved;
        public event Action<int, int>? Resized;

        /// <summary>
        /// Starts the background input polling loop and configures console input modes.
        /// 启动后台输入轮询循环并配置控制台输入模式。
        /// </summary>
        public void Start()
        {
            lock (_stateLock)
            {
                if (_disposed || _started || Console.IsInputRedirected)
                {
                    return;
                }

                _started = true;
                _cts = new CancellationTokenSource();

                TryReadWindowSize(out _lastWindowWidth, out _lastWindowHeight);

                if (OperatingSystem.IsWindows() && TryConfigureWindowsInputMode())
                {
                    _loopTask = Task.Run(() =>
                    {
                        if (OperatingSystem.IsWindows())
                        {
                            WindowsInputLoop(_cts.Token);
                        }
                    });
                }
                else
                {
                    _loopTask = Task.Run(() => FallbackInputLoop(_cts.Token));
                }
            }
        }

        [SupportedOSPlatform("windows")]
        private bool TryConfigureWindowsInputMode()
        {
            try
            {
                IntPtr handle = GetStdHandle(StdInputHandle);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                {
                    return false;
                }

                if (!GetConsoleMode(handle, out uint originalMode))
                {
                    return false;
                }

                _inputHandle = handle;
                _originalMode = originalMode;
                _hasOriginalMode = true;

                uint newMode = (originalMode | EnableProcessedInput | EnableMouseInput | EnableExtendedFlags | EnableWindowInput)
                               & ~EnableQuickEditMode
                               & ~EnableLineInput
                               & ~EnableEchoInput
                               & ~EnableVirtualTerminalInput;

                SetConsoleMode(handle, newMode);
                return true;
            }
            catch
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        private void WindowsInputLoop(CancellationToken ct)
        {
            var records = new InputRecord[32];

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    PollWindowResize();

                    if (!GetNumberOfConsoleInputEvents(_inputHandle, out uint available) || available == 0)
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
                            readOk = ReadConsoleInputW(_inputHandle, ptr, (uint)records.Length, out readCount);
                        }
                    }

                    if (!readOk)
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    for (int i = 0; i < readCount && !ct.IsCancellationRequested; i++)
                    {
                        ref InputRecord rec = ref records[i];

                        if (rec.EventType == WindowBufferSizeEventType)
                        {
                            PollWindowResize(forceEmitIfChanged: true);
                            continue;
                        }

                        if (rec.EventType == MouseEventType)
                        {
                            HandleWindowsMouseRecord(ref rec.MouseEvent);
                            continue;
                        }

                        if (rec.EventType == KeyEventType && rec.KeyEvent.bKeyDown != 0)
                        {
                            HandleWindowsKeyRecord(ref rec.KeyEvent);
                        }
                    }
                }
                catch
                {
                    if (!ct.IsCancellationRequested)
                    {
                        Thread.Sleep(40);
                    }
                }
            }
        }

        private void HandleWindowsMouseRecord(ref MouseEventRecord mouse)
        {
            if ((mouse.dwEventFlags & MouseWheeled) != 0)
            {
                int delta = unchecked((short)(mouse.dwButtonState >> 16));
                if (delta != 0)
                {
                    MouseWheelScrolled?.Invoke(new ConsoleMouseWheel(mouse.dwMousePosition.X, mouse.dwMousePosition.Y, delta));
                }

                return;
            }

            bool isLeftDown = (mouse.dwButtonState & FromLeft1stButtonPressed) != 0;
            bool isRightDown = (mouse.dwButtonState & RightmostButtonPressed) != 0;
            bool isMoved = (mouse.dwEventFlags & MouseMovedFlag) != 0;

            bool isLeftPress = isLeftDown && !_wasLeftButtonDown && !isMoved;
            bool isRightPress = isRightDown && !_wasRightButtonDown && !isMoved;
            bool isLeftDrag = isLeftDown && isMoved;

            _wasLeftButtonDown = isLeftDown;
            _wasRightButtonDown = isRightDown;

            if (isLeftPress)
            {
                UiHintsStore.MarkMouseUsed();
                MouseClicked?.Invoke(new ConsoleMouseClick(mouse.dwMousePosition.X, mouse.dwMousePosition.Y, IsLeftButton: true));
            }
            else if (isRightPress)
            {
                UiHintsStore.MarkMouseUsed();
                var rightClick = new ConsoleMouseClick(mouse.dwMousePosition.X, mouse.dwMousePosition.Y, IsLeftButton: false);
                MouseClicked?.Invoke(rightClick);
                MouseRightClicked?.Invoke(rightClick);
            }
            else if (isLeftDrag)
            {
                MouseDragged?.Invoke(new ConsoleMouseClick(mouse.dwMousePosition.X, mouse.dwMousePosition.Y, IsLeftButton: true));
            }
            else if (isMoved && !isLeftDown && !isRightDown)
            {
                EmitMouseMove(mouse.dwMousePosition.X, mouse.dwMousePosition.Y);
            }
        }

        private void EmitMouseMove(int x, int y)
        {
            if (x == _lastHoverX && y == _lastHoverY)
            {
                return;
            }

            _lastHoverX = x;
            _lastHoverY = y;
            MouseMoved?.Invoke(new ConsoleMouseMove(x, y));
        }

        private void HandleWindowsKeyRecord(ref KeyEventRecord key)
        {
            uint state = key.dwControlKeyState;
            bool ctrl = (state & (LeftCtrlPressed | RightCtrlPressed)) != 0;
            bool alt = (state & (LeftAltPressed | RightAltPressed)) != 0;
            bool shift = (state & ShiftPressed) != 0;
            ushort vk = key.wVirtualKeyCode;

            var evt = new ConsoleKeyEvent(
                VirtualKeyCode: vk,
                UnicodeChar: key.UnicodeChar,
                Ctrl: ctrl,
                Alt: alt,
                Shift: shift,
                ConsoleKey: (ConsoleKey)vk);

            KeyPressed?.Invoke(evt);
        }

        private void FallbackInputLoop(CancellationToken ct)
        {
            using IDisposable mouseTracking = EnableVtMouseTracking();
            var pendingKeys = new System.Collections.Generic.Queue<ConsoleKeyInfo>();

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    PollWindowResize();

                    ConsoleKeyInfo key;
                    if (pendingKeys.Count > 0)
                    {
                        key = pendingKeys.Dequeue();
                    }
                    else
                    {
                        if (!Console.KeyAvailable)
                        {
                            Thread.Sleep(20);
                            continue;
                        }

                        key = Console.ReadKey(intercept: true);
                    }

                    if (TryReadVtMouseEvent(key, pendingKeys, out VtMouseEvent mouseEvt))
                    {
                        DispatchVtMouseEvent(mouseEvt);
                        continue;
                    }

                    var evt = new ConsoleKeyEvent(
                        VirtualKeyCode: (ushort)key.Key,
                        UnicodeChar: key.KeyChar,
                        Ctrl: (key.Modifiers & ConsoleModifiers.Control) != 0,
                        Alt: (key.Modifiers & ConsoleModifiers.Alt) != 0,
                        Shift: (key.Modifiers & ConsoleModifiers.Shift) != 0,
                        ConsoleKey: key.Key);

                    KeyPressed?.Invoke(evt);
                }
                catch
                {
                    if (!ct.IsCancellationRequested)
                    {
                        Thread.Sleep(40);
                    }
                }
            }
        }

        private void DispatchVtMouseEvent(VtMouseEvent mouseEvt)
        {
            switch (mouseEvt.Kind)
            {
                case VtMouseEventKind.Wheel:
                    if (mouseEvt.Delta != 0)
                    {
                        MouseWheelScrolled?.Invoke(new ConsoleMouseWheel(mouseEvt.X, mouseEvt.Y, mouseEvt.Delta));
                    }
                    break;

                case VtMouseEventKind.LeftClick:
                    UiHintsStore.MarkMouseUsed();
                    MouseClicked?.Invoke(new ConsoleMouseClick(mouseEvt.X, mouseEvt.Y, IsLeftButton: true));
                    break;

                case VtMouseEventKind.RightClick:
                    UiHintsStore.MarkMouseUsed();
                    var rightClick = new ConsoleMouseClick(mouseEvt.X, mouseEvt.Y, IsLeftButton: false);
                    MouseClicked?.Invoke(rightClick);
                    MouseRightClicked?.Invoke(rightClick);
                    break;

                case VtMouseEventKind.LeftDrag:
                    MouseDragged?.Invoke(new ConsoleMouseClick(mouseEvt.X, mouseEvt.Y, IsLeftButton: true));
                    break;

                case VtMouseEventKind.Move:
                    EmitMouseMove(mouseEvt.X, mouseEvt.Y);
                    break;
            }
        }

        internal enum VtMouseEventKind
        {
            None = 0,
            LeftClick = 1,
            RightClick = 2,
            LeftDrag = 3,
            Wheel = 4,
            Move = 5
        }

        internal readonly record struct VtMouseEvent(VtMouseEventKind Kind, int X, int Y, int Delta = 0);

        private sealed class VtMouseTrackingScope : IDisposable
        {
            private static readonly object MouseModeLock = new();
            private static int _depth;
            private int _disposed;

            public static IDisposable Enter()
            {
                if (OperatingSystem.IsWindows() || Console.IsInputRedirected || Console.IsOutputRedirected)
                {
                    return EmptyDisposable.Instance;
                }

                lock (MouseModeLock)
                {
                    _depth++;
                    if (_depth == 1)
                    {
                        try
                        {
                            Console.Write("\x1b[?1000h\x1b[?1002h\x1b[?1003h\x1b[?1006h");
                        }
                        catch
                        {
                            // Ignore terminals that reject mouse tracking sequences.
                        }
                    }
                }

                return new VtMouseTrackingScope();
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                lock (MouseModeLock)
                {
                    if (_depth <= 0)
                    {
                        return;
                    }

                    _depth--;
                    if (_depth == 0)
                    {
                        try
                        {
                            Console.Write("\x1b[?1006l\x1b[?1003l\x1b[?1002l\x1b[?1000l");
                        }
                        catch
                        {
                            // Ignore terminal restore errors.
                        }
                    }
                }
            }

            private sealed class EmptyDisposable : IDisposable
            {
                public static readonly EmptyDisposable Instance = new();
                public void Dispose() { }
            }
        }

        /// <summary>
        /// Enables xterm SGR mouse tracking (press, drag, wheel) on non-Windows terminals using ref-counting.
        /// 在非 Windows 终端上以引用计数方式启用 xterm SGR 鼠标追踪（点击、拖拽与滚轮）。
        /// </summary>
        internal static IDisposable EnableVtMouseTracking() => VtMouseTrackingScope.Enter();

        /// <summary>
        /// Parses an xterm SGR mouse sequence (<c>ESC [ &lt; b ; x ; y M/m</c>) from <see cref="Console.ReadKey"/>.
        /// Unrelated keys read while peeking are pushed back into <paramref name="pendingKeys"/>.
        /// </summary>
        internal static bool TryReadVtMouseEvent(
            ConsoleKeyInfo firstKey,
            System.Collections.Generic.Queue<ConsoleKeyInfo> pendingKeys,
            out VtMouseEvent mouseEvent)
        {
            mouseEvent = default;

            if (firstKey.KeyChar != '\x1b' && firstKey.Key != ConsoleKey.Escape)
            {
                return false;
            }

            // Wait briefly for '[' to distinguish SGR mouse sequence from a real Escape keypress.
            if (!WaitForNextKey(timeoutMs: 18, out ConsoleKeyInfo bracketKey))
            {
                return false;
            }

            if (bracketKey.KeyChar != '[')
            {
                pendingKeys.Enqueue(bracketKey);
                return false;
            }

            if (!WaitForNextKey(timeoutMs: 18, out ConsoleKeyInfo ltKey))
            {
                pendingKeys.Enqueue(bracketKey);
                return false;
            }

            if (ltKey.KeyChar != '<')
            {
                pendingKeys.Enqueue(bracketKey);
                pendingKeys.Enqueue(ltKey);
                return false;
            }

            // Read "button;col;row" followed by 'M' (press/motion/wheel) or 'm' (release).
            var payload = new System.Text.StringBuilder(24);
            char terminator = '\0';
            while (payload.Length < 32 && WaitForNextKey(timeoutMs: 20, out ConsoleKeyInfo chKey))
            {
                char ch = chKey.KeyChar;
                if (ch is 'M' or 'm')
                {
                    terminator = ch;
                    break;
                }

                if ((ch >= '0' && ch <= '9') || ch == ';')
                {
                    payload.Append(ch);
                }
                else
                {
                    break;
                }
            }

            if (terminator == '\0')
            {
                return true; // Consume incomplete sequence safely.
            }

            string[] parts = payload.ToString().Split(';');
            if (parts.Length != 3 ||
                !int.TryParse(parts[0], out int buttonCode) ||
                !int.TryParse(parts[1], out int col1Based) ||
                !int.TryParse(parts[2], out int row1Based))
            {
                return true;
            }

            int x = Math.Max(0, col1Based - 1);
            int y = Math.Max(0, row1Based - 1);
            bool isRelease = terminator == 'm';
            bool isMotion = (buttonCode & 32) != 0;
            bool isWheel = (buttonCode & 64) != 0;
            int baseButton = buttonCode & 3;

            if (isWheel)
            {
                int delta = baseButton switch
                {
                    0 => 120,  // wheel up
                    1 => -120, // wheel down
                    _ => 0
                };
                mouseEvent = new VtMouseEvent(VtMouseEventKind.Wheel, x, y, delta);
                return true;
            }

            if (!isRelease && !isMotion)
            {
                if (baseButton == 0)
                {
                    mouseEvent = new VtMouseEvent(VtMouseEventKind.LeftClick, x, y);
                }
                else if (baseButton == 2)
                {
                    mouseEvent = new VtMouseEvent(VtMouseEventKind.RightClick, x, y);
                }
            }
            else if (!isRelease && isMotion && baseButton == 0)
            {
                mouseEvent = new VtMouseEvent(VtMouseEventKind.LeftDrag, x, y);
            }
            else if (!isRelease && isMotion && baseButton == 3)
            {
                mouseEvent = new VtMouseEvent(VtMouseEventKind.Move, x, y);
            }

            return true;
        }

        private static bool WaitForNextKey(int timeoutMs, out ConsoleKeyInfo key)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                try
                {
                    if (Console.KeyAvailable)
                    {
                        key = Console.ReadKey(intercept: true);
                        return true;
                    }
                }
                catch
                {
                    key = default;
                    return false;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    key = default;
                    return false;
                }

                Thread.Sleep(2);
            }
        }

        private void PollWindowResize(bool forceEmitIfChanged = false)
        {
            if (!TryReadWindowSize(out int w, out int h))
            {
                return;
            }

            if (w <= 0 || h <= 0)
            {
                return;
            }

            if (w != _lastWindowWidth || h != _lastWindowHeight || (forceEmitIfChanged && (_lastWindowWidth < 0 || _lastWindowHeight < 0)))
            {
                _lastWindowWidth = w;
                _lastWindowHeight = h;
                Resized?.Invoke(w, h);
            }
        }

        private static bool TryReadWindowSize(out int width, out int height)
        {
            try
            {
                width = Console.WindowWidth;
                height = Console.WindowHeight;
                return true;
            }
            catch
            {
                width = -1;
                height = -1;
                return false;
            }
        }

        public void Dispose()
        {
            Task? taskToWait;
            CancellationTokenSource? ctsToDispose;

            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                ctsToDispose = _cts;
                taskToWait = _loopTask;
                _cts = null;
                _loopTask = null;
            }

            try
            {
                ctsToDispose?.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions.
            }

            try
            {
                taskToWait?.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // Ignore task wait exceptions on shutdown.
            }

            if (_hasOriginalMode && _inputHandle != IntPtr.Zero && OperatingSystem.IsWindows())
            {
                try
                {
                    SetConsoleMode(_inputHandle, _originalMode);
                }
                catch
                {
                    // Ignore console mode restore failures.
                }

                _hasOriginalMode = false;
            }

            ctsToDispose?.Dispose();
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
