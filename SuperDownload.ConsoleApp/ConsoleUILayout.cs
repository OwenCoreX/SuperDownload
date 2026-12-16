using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Interactive actions exposed on the bottom hotkey/button bar during a download session.
    /// 下载期间底部快捷键/可点击按钮栏支持的交互操作。
    /// </summary>
    public enum ConsoleUiAction
    {
        None = 0,
        PauseResume = 1,
        BackKeepCheckpoint = 2,
        Cancel = 3
    }

    /// <summary>
    /// Definition of a clickable button block rendered on the bottom action bar.
    /// 底部操作栏上可点击色块按钮的定义。
    /// </summary>
    public readonly record struct ConsoleActionButton(
        ConsoleUiAction Action,
        string Label,
        bool UseSkyBlue);

    /// <summary>
    /// Manages the resize-safe console visual layout: scrolling colored log area above,
    /// pinned green status bar (footer row 1), and pinned clickable DarkBlue/SkyBlue hotkey action bar (footer row 2).
    /// 管理抗窗口缩放乱版的控制台视觉布局：上方为彩色滚动日志区，底部固定两行（第一行为绿色状态栏，第二行为深蓝/天蓝分块可点击快捷键栏）。
    /// </summary>
    public sealed class ConsoleUILayout : IDisposable
    {
        private const int FooterHeight = 2;
        private const int MaxLogHistory = 300;
        private const int StdOutputHandle = -11;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        private readonly record struct ButtonHitbox(int StartCol, int EndColExclusive, ConsoleUiAction Action);

        private readonly object _syncLock = new();
        private readonly List<(string Key, string Value)> _statusItems = [];
        private readonly Queue<(string Text, ConsoleColor? Color)[]> _logHistory = new();
        private readonly List<ButtonHitbox> _actionHitboxes = [];
        private readonly bool _isInteractive;
        private readonly bool _vtEnabled;
        private readonly string _fallbackStatusTitle;

        private ConsoleActionButton[] _actionButtons = [];
        private string _actionBarHint = string.Empty;

        private int _logRow;
        private int _lastStatusRow = -1;
        private int _lastActionRow = -1;
        private int _lastWindowWidth = -1;
        private int _lastWindowHeight = -1;
        private bool _isActive;
        private bool _isDisposed;

        public ConsoleUILayout(string? fallbackStatusTitle = null)
        {
            _isInteractive = !Console.IsOutputRedirected;
            _vtEnabled = _isInteractive && TryEnableVirtualTerminalOutput();
            _fallbackStatusTitle = string.IsNullOrWhiteSpace(fallbackStatusTitle)
                ? " SuperDownload Status Bar"
                : fallbackStatusTitle;
        }

        /// <summary>
        /// Activates the pinned two-row bottom footer and hides the cursor during live updates.
        /// 启用底部双行固定栏，并在实时刷新期间隐藏光标。
        /// </summary>
        public void Start()
        {
            lock (_syncLock)
            {
                if (_isActive || !_isInteractive) return;

                _isActive = true;
                _lastWindowWidth = Console.WindowWidth;
                _lastWindowHeight = Console.WindowHeight;
                _logRow = Console.CursorTop;

                try { Console.CursorVisible = false; } catch { }

                EnsureSpaceForFooterLocked();
                RenderFooterLocked();
            }
        }

        /// <summary>
        /// Configures the clickable buttons and trailing hint displayed on the bottom blue action bar.
        /// 设置底部蓝色操作栏上显示的可点击按钮与尾部提示文本。
        /// </summary>
        public void SetActionBar(string hintText, params ConsoleActionButton[] buttons)
        {
            lock (_syncLock)
            {
                _actionBarHint = hintText ?? string.Empty;
                _actionButtons = buttons ?? [];

                if (_isActive && _isInteractive)
                {
                    HandleResizeIfNeededLocked();
                    RenderFooterLocked();
                }
            }
        }

        /// <summary>
        /// Checks whether a console mouse click coordinate hits one of the rendered action bar buttons.
        /// 检测控制台鼠标点击坐标是否命中底部操作栏的某个按钮区域。
        /// </summary>
        public bool TryHitTestAction(int consoleX, int consoleY, out ConsoleUiAction action)
        {
            lock (_syncLock)
            {
                action = ConsoleUiAction.None;
                if (!_isActive || _lastActionRow < 0)
                {
                    return false;
                }

                // Match against either buffer Y or viewport-relative Y to handle both conhost and Windows Terminal coordinates.
                // 同时兼容缓冲区行坐标与视口相对行坐标，适配 conhost 与 Windows Terminal。
                int viewportActionRow = _lastActionRow - Console.WindowTop;
                if (consoleY != _lastActionRow && consoleY != viewportActionRow)
                {
                    return false;
                }

                foreach (var box in _actionHitboxes)
                {
                    if (consoleX >= box.StartCol && consoleX < box.EndColExclusive)
                    {
                        action = box.Action;
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Batch-updates multiple status items and repaints the pinned footer cleanly.
        /// 批量更新多个状态项并安全重绘底部双行固定栏。
        /// </summary>
        public void UpdateStatusItems(params (string Key, string Value)[] items)
        {
            lock (_syncLock)
            {
                foreach (var (key, value) in items)
                {
                    int idx = _statusItems.FindIndex(item => string.Equals(item.Key, key, StringComparison.Ordinal));
                    if (idx >= 0)
                    {
                        _statusItems[idx] = (key, value);
                    }
                    else
                    {
                        _statusItems.Add((key, value));
                    }
                }

                if (_isActive && _isInteractive)
                {
                    HandleResizeIfNeededLocked();
                    RenderFooterLocked();
                }
            }
        }

        /// <summary>
        /// Writes a log line into the scrolling area above the bottom footer.
        /// 向底部固定栏上方的滚动区域写入一行日志。
        /// </summary>
        public void WriteLog(string message, ConsoleColor? foregroundColor = null)
        {
            WriteColoredSegments((message, foregroundColor));
        }

        /// <summary>
        /// Writes a single log line composed of multiple colored text segments above the bottom footer.
        /// 向底部固定栏上方的滚动区域写入由多个彩色片段组成的单行日志。
        /// </summary>
        public void WriteColoredSegments(params (string Text, ConsoleColor? Color)[] segments)
        {
            lock (_syncLock)
            {
                if (!_isInteractive || !_isActive)
                {
                    WriteColoredSegmentsDirect(segments, maxColumns: null);
                    return;
                }

                EnqueueHistoryLocked(segments);

                if (HandleResizeIfNeededLocked())
                {
                    // Resize redraw already rendered the updated history including this new line.
                    // 窗口尺寸变化后的全量重绘已经包含这条新日志。
                    return;
                }

                ClearFooterLocked();

                int maxLogRow = GetMaxLogRow();
                int width = GetSafeWidth();

                if (_logRow > maxLogRow)
                {
                    ScrollUpForLogLocked();
                }

                Console.ResetColor();
                Console.SetCursorPosition(0, Math.Clamp(_logRow, 0, Math.Max(0, Console.BufferHeight - 1)));
                WriteColoredSegmentsDirect(segments, width);
                _logRow = Math.Min(Console.CursorTop, maxLogRow + 1);

                EnsureSpaceForFooterLocked();
                RenderFooterLocked();
            }
        }

        /// <summary>
        /// Stops the live two-row bottom footer, clears it cleanly, and restores cursor visibility.
        /// 停止底部双行固定栏，干净清除底行并恢复光标可见性。
        /// </summary>
        public void Stop()
        {
            lock (_syncLock)
            {
                if (!_isActive || !_isInteractive) return;

                ClearFooterLocked();
                Console.ResetColor();
                int targetRow = Math.Clamp(_logRow, 0, Math.Max(0, Console.BufferHeight - 1));
                try { Console.SetCursorPosition(0, targetRow); } catch { }
                try { Console.CursorVisible = true; } catch { }

                _actionHitboxes.Clear();
                _isActive = false;
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            Stop();
            _isDisposed = true;
        }

        private void EnqueueHistoryLocked((string Text, ConsoleColor? Color)[] segments)
        {
            _logHistory.Enqueue(segments);
            while (_logHistory.Count > MaxLogHistory)
            {
                _logHistory.Dequeue();
            }
        }

        /// <summary>
        /// Detects terminal resize events and cleanly redraws recent logs and the two-row footer so layout never corrupts.
        /// 检测终端窗口尺寸变化，清屏并重绘最近日志与底部双行栏，彻底杜绝窗口缩放导致的乱版问题。
        /// </summary>
        private bool HandleResizeIfNeededLocked()
        {
            int curWidth = Console.WindowWidth;
            int curHeight = Console.WindowHeight;

            if (curWidth == _lastWindowWidth && curHeight == _lastWindowHeight)
            {
                return false;
            }

            _lastWindowWidth = curWidth;
            _lastWindowHeight = curHeight;
            _lastStatusRow = -1;
            _lastActionRow = -1;

            try
            {
                Console.ResetColor();
                Console.Clear();
            }
            catch
            {
                return false;
            }

            int width = GetSafeWidth();
            int visibleLogLines = Math.Max(0, curHeight - FooterHeight);
            var recent = _logHistory.Count > visibleLogLines
                ? _logHistory.Skip(_logHistory.Count - visibleLogLines)
                : _logHistory;

            int row = Console.WindowTop;
            foreach (var line in recent)
            {
                if (row >= Console.WindowTop + visibleLogLines)
                {
                    break;
                }

                Console.SetCursorPosition(0, Math.Clamp(row, 0, Math.Max(0, Console.BufferHeight - 1)));
                WriteColoredSegmentsDirect(line, width);
                row++;
            }

            _logRow = row;
            RenderFooterLocked();
            return true;
        }

        private void EnsureSpaceForFooterLocked()
        {
            int maxLogRow = GetMaxLogRow();
            while (_logRow > maxLogRow)
            {
                ScrollUpForLogLocked();
                maxLogRow = GetMaxLogRow();
            }
        }

        private void ScrollUpForLogLocked()
        {
            int bottomRow = GetBottomRow();
            Console.ResetColor();
            Console.SetCursorPosition(0, bottomRow);
            Console.WriteLine();
            _logRow = Math.Max(Console.WindowTop, GetMaxLogRow());
        }

        private void ClearFooterLocked()
        {
            ClearRowLocked(_lastStatusRow);
            ClearRowLocked(_lastActionRow);
            _lastStatusRow = -1;
            _lastActionRow = -1;
        }

        private static void ClearRowLocked(int row)
        {
            if (row < 0 || row >= Console.BufferHeight)
            {
                return;
            }

            int width = GetSafeWidth();
            Console.ResetColor();
            try
            {
                Console.SetCursorPosition(0, row);
                Console.Write(new string(' ', width));
            }
            catch
            {
                // Ignore transient cursor bounds exceptions during rapid window resize.
                // 忽略窗口快速拖拽缩放期间的瞬时光标越界异常。
            }
        }

        private void RenderFooterLocked()
        {
            int bottomRow = GetBottomRow();
            int statusRow = Math.Max(Console.WindowTop, bottomRow - 1);
            int actionRow = bottomRow;
            int width = GetSafeWidth();

            if (_lastStatusRow >= 0 && _lastStatusRow != statusRow)
            {
                ClearRowLocked(_lastStatusRow);
            }

            if (_lastActionRow >= 0 && _lastActionRow != actionRow)
            {
                ClearRowLocked(_lastActionRow);
            }

            // Footer Row 1: Green status bar (black text on green background).
            // 底部第一行：绿色状态栏（黑字绿底）。
            string statusText = _statusItems.Count == 0
                ? _fallbackStatusTitle
                : " " + string.Join("  |  ", _statusItems.Select(x => $"{x.Key}: {x.Value}"));
            statusText = FitToDisplayWidth(statusText, width, padRight: true);

            try
            {
                Console.SetCursorPosition(0, statusRow);
                Console.BackgroundColor = ConsoleColor.Green;
                Console.ForegroundColor = ConsoleColor.Black;
                Console.Write(statusText);
                Console.ResetColor();
                _lastStatusRow = statusRow;
            }
            catch
            {
                Console.ResetColor();
            }

            // Footer Row 2: Clickable DarkBlue & SkyBlue hotkey action bar (white text).
            // 底部第二行：深蓝与天蓝分块的可点击快捷键栏（白色文字）。
            _actionHitboxes.Clear();
            try
            {
                Console.SetCursorPosition(0, actionRow);
                int currentCol = 0;

                foreach (var button in _actionButtons)
                {
                    if (currentCol >= width)
                    {
                        break;
                    }

                    string fittedLabel = FitToDisplayWidth(button.Label, width - currentCol, padRight: false);
                    int labelWidth = MeasureDisplayWidth(fittedLabel);
                    if (labelWidth <= 0)
                    {
                        continue;
                    }

                    _actionHitboxes.Add(new ButtonHitbox(currentCol, currentCol + labelWidth, button.Action));
                    WriteBlueBlock(fittedLabel, button.UseSkyBlue);
                    currentCol += labelWidth;
                }

                if (currentCol < width)
                {
                    string remainingHint = FitToDisplayWidth(_actionBarHint, width - currentCol, padRight: true);
                    WriteBlueBlock(remainingHint, useSkyBlue: false);
                }

                Console.ResetColor();
                _lastActionRow = actionRow;
            }
            catch
            {
                Console.ResetColor();
            }
        }

        private void WriteBlueBlock(string text, bool useSkyBlue)
        {
            if (_vtEnabled)
            {
                // Deep Navy Blue (#0F3D7A) vs Sky Blue (#0284C7) with bright white text (#FFFFFF).
                // 深蓝色 (#0F3D7A) 与天蓝色 (#0284C7) 配色分块，搭配纯白文字 (#FFFFFF)。
                string bgAnsi = useSkyBlue ? "\x1b[48;2;2;132;199m" : "\x1b[48;2;15;61;122m";
                Console.Write($"{bgAnsi}\x1b[97m{text}\x1b[0m");
            }
            else
            {
                Console.BackgroundColor = useSkyBlue ? ConsoleColor.DarkCyan : ConsoleColor.DarkBlue;
                Console.ForegroundColor = ConsoleColor.White;
                Console.Write(text);
                Console.ResetColor();
            }
        }

        private static int GetBottomRow()
        {
            int bottom = Console.WindowTop + Console.WindowHeight - 1;
            return Math.Clamp(bottom, 0, Math.Max(0, Console.BufferHeight - 1));
        }

        private static int GetMaxLogRow()
        {
            int bottom = GetBottomRow();
            return Math.Max(Console.WindowTop, bottom - FooterHeight);
        }

        private static int GetSafeWidth()
        {
            return Math.Max(1, Console.WindowWidth - 1);
        }

        private static void WriteColoredSegmentsDirect((string Text, ConsoleColor? Color)[] segments, int? maxColumns)
        {
            Console.ResetColor();
            var defaultFg = Console.ForegroundColor;
            int remaining = maxColumns ?? int.MaxValue;

            try
            {
                foreach (var (text, color) in segments)
                {
                    if (string.IsNullOrEmpty(text) || remaining <= 0)
                    {
                        continue;
                    }

                    string toWrite = maxColumns.HasValue
                        ? FitToDisplayWidth(text, remaining, padRight: false)
                        : text;

                    if (toWrite.Length == 0)
                    {
                        break;
                    }

                    Console.ForegroundColor = color ?? defaultFg;
                    Console.Write(toWrite);

                    if (maxColumns.HasValue)
                    {
                        remaining -= MeasureDisplayWidth(toWrite);
                    }
                }
            }
            finally
            {
                Console.ResetColor();
            }

            Console.WriteLine();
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

        private static bool TryEnableVirtualTerminalOutput()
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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
    }
}
