using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Captures both keyboard shortcuts (P / B / C) and Windows Console mouse clicks on the bottom action bar during an active download,
    /// cleanly restoring original console input modes on disposal.
    /// 在下载期间同时捕获键盘快捷键（P / B / C）与 Windows 控制台底部操作栏鼠标点击，并在释放时完整恢复原始控制台输入模式。
    /// </summary>
    public sealed class ConsoleInputMonitor : IDisposable
    {
        private const int StdInputHandle = -10;
        private const uint EnableMouseInput = 0x0010;
        private const uint EnableQuickEditMode = 0x0040;
        private const uint EnableExtendedFlags = 0x0080;
        private const uint EnableWindowInput = 0x0008;

        private const ushort KeyEvent = 0x0001;
        private const ushort MouseEvent = 0x0002;
        private const uint FromLeft1stButtonPressed = 0x0001;
        private const uint MouseMoved = 0x0001;

        private readonly ConsoleUILayout _ui;
        private readonly Action<ConsoleUiAction> _onAction;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task? _monitorTask;

        private IntPtr _inputHandle = IntPtr.Zero;
        private uint _originalConsoleMode;
        private bool _hasOriginalMode;
        private bool _wasLeftButtonDown;
        private bool _isDisposed;

        public ConsoleInputMonitor(ConsoleUILayout ui, Action<ConsoleUiAction> onAction)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _onAction = onAction ?? throw new ArgumentNullException(nameof(onAction));

            if (Console.IsInputRedirected)
            {
                return;
            }

            if (OperatingSystem.IsWindows() && TryEnableWindowsMouseAndKeyInput())
            {
                _monitorTask = Task.Run(() => WindowsInputLoop(_cts.Token));
            }
            else
            {
                _monitorTask = Task.Run(() => FallbackKeyboardLoop(_cts.Token));
            }
        }

        private bool TryEnableWindowsMouseAndKeyInput()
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
                _originalConsoleMode = originalMode;
                _hasOriginalMode = true;

                // Enable mouse clicks and disable QuickEdit while downloading so left-clicks reach our buttons instead of pausing console output.
                // 下载期间启用鼠标输入并临时关闭快速编辑模式，防止点击按钮时控制台被选中卡死。
                uint newMode = (originalMode | EnableMouseInput | EnableExtendedFlags | EnableWindowInput) & ~EnableQuickEditMode;
                SetConsoleMode(handle, newMode);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void WindowsInputLoop(CancellationToken ct)
        {
            var records = new InputRecord[16];

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!GetNumberOfConsoleInputEvents(_inputHandle, out uint available) || available == 0)
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    if (!ReadConsoleInputW(_inputHandle, records, (uint)records.Length, out uint readCount))
                    {
                        Thread.Sleep(50);
                        continue;
                    }

                    for (int i = 0; i < readCount; i++)
                    {
                        ref InputRecord rec = ref records[i];
                        if (rec.EventType == KeyEvent && rec.KeyEvent.bKeyDown != 0)
                        {
                            ConsoleUiAction keyAction = MapKey(rec.KeyEvent.wVirtualKeyCode, rec.KeyEvent.UnicodeChar);
                            if (keyAction != ConsoleUiAction.None)
                            {
                                _onAction(keyAction);
                            }
                        }
                        else if (rec.EventType == MouseEvent)
                        {
                            bool isLeftDown = (rec.MouseEvent.dwButtonState & FromLeft1stButtonPressed) != 0;
                            bool isClickPress = isLeftDown && !_wasLeftButtonDown && (rec.MouseEvent.dwEventFlags & MouseMoved) == 0;
                            _wasLeftButtonDown = isLeftDown;

                            if (isClickPress)
                            {
                                int x = rec.MouseEvent.dwMousePosition.X;
                                int y = rec.MouseEvent.dwMousePosition.Y;
                                if (_ui.TryHitTestAction(x, y, out ConsoleUiAction clickedAction))
                                {
                                    _onAction(clickedAction);
                                }
                            }
                        }
                    }
                }
                catch
                {
                    Thread.Sleep(50);
                }
            }
        }

        private void FallbackKeyboardLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!Console.KeyAvailable)
                    {
                        Thread.Sleep(40);
                        continue;
                    }

                    ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                    ConsoleUiAction action = key.Key switch
                    {
                        ConsoleKey.P or ConsoleKey.Spacebar => ConsoleUiAction.PauseResume,
                        ConsoleKey.B or ConsoleKey.Q => ConsoleUiAction.BackKeepCheckpoint,
                        ConsoleKey.C => ConsoleUiAction.Cancel,
                        _ => ConsoleUiAction.None
                    };

                    if (action != ConsoleUiAction.None)
                    {
                        _onAction(action);
                    }
                }
                catch
                {
                    Thread.Sleep(50);
                }
            }
        }

        private static ConsoleUiAction MapKey(ushort vk, char unicodeChar)
        {
            char upper = char.ToUpperInvariant(unicodeChar);
            if (upper == 'P' || vk == 0x50 || vk == 0x20) // P or Space
            {
                return ConsoleUiAction.PauseResume;
            }

            if (upper == 'B' || upper == 'Q' || vk == 0x42 || vk == 0x51) // B or Q
            {
                return ConsoleUiAction.BackKeepCheckpoint;
            }

            if (upper == 'C' || vk == 0x43) // C
            {
                return ConsoleUiAction.Cancel;
            }

            return ConsoleUiAction.None;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _cts.Cancel();

            try
            {
                _monitorTask?.Wait(TimeSpan.FromMilliseconds(300));
            }
            catch
            {
                // Ignore cancellation wait errors.
                // 忽略退出等待异常。
            }

            if (_hasOriginalMode && _inputHandle != IntPtr.Zero)
            {
                try
                {
                    SetConsoleMode(_inputHandle, _originalConsoleMode);
                    FlushConsoleInputBuffer(_inputHandle);
                }
                catch
                {
                    // Ignore console mode restoration errors.
                    // 忽略控制台输入模式恢复异常。
                }
            }

            _cts.Dispose();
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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushConsoleInputBuffer(IntPtr hConsoleInput);
    }
}
