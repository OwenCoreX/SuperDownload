using System;
using System.Collections.Generic;
using System.Linq;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Manages the console visual layout: scrolling English log area above and a pinned green taskbar on the bottom line of the shell window.
    /// 管理控制台视觉布局：上方为滚动英文日志区，Shell 最底行为固定绿色任务栏（可通过 SetStatusItem 扩展更多状态项）。
    /// </summary>
    public sealed class ConsoleUILayout : IDisposable
    {
        private readonly object _syncLock = new();
        private readonly List<(string Key, string Value)> _statusItems = [];
        private readonly bool _isInteractive;
        private readonly string _fallbackStatusTitle;

        private int _logRow;
        private int _lastStatusRow = -1;
        private bool _isActive;
        private bool _isDisposed;

        public ConsoleUILayout(string? fallbackStatusTitle = null)
        {
            _isInteractive = !Console.IsOutputRedirected;
            _fallbackStatusTitle = string.IsNullOrWhiteSpace(fallbackStatusTitle)
                ? " SuperDownload Status Bar"
                : fallbackStatusTitle;
        }

        /// <summary>
        /// Activates the pinned bottom taskbar and hides the cursor during live updates.
        /// 启用底部固定任务栏，并在实时刷新期间隐藏光标。
        /// </summary>
        public void Start()
        {
            lock (_syncLock)
            {
                if (_isActive || !_isInteractive) return;

                _isActive = true;
                _logRow = Console.CursorTop;
                // Ignore if the current terminal does not support cursor visibility toggling.
                // 若当前终端不支持隐藏光标则忽略异常。
                try { Console.CursorVisible = false; } catch { }

                EnsureSpaceForStatusBarLocked();
                RenderStatusBarLocked();
            }
        }

        /// <summary>
        /// Adds or updates a key-value status item displayed in the bottom green taskbar.
        /// 新增或更新底部绿色任务栏中显示的键值对状态项（便于后续扩展更多状态信息）。
        /// </summary>
        public void SetStatusItem(string key, string value)
        {
            lock (_syncLock)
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

                if (_isActive && _isInteractive)
                {
                    RenderStatusBarLocked();
                }
            }
        }

        /// <summary>
        /// Batch-updates multiple status items and repaints the bottom green taskbar once.
        /// 批量更新多个状态项并一次性重绘底部绿色任务栏。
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
                    RenderStatusBarLocked();
                }
            }
        }

        /// <summary>
        /// Writes a log line into the scrolling area above the bottom taskbar.
        /// 向底部任务栏上方的滚动区域写入一行日志。
        /// </summary>
        public void WriteLog(string message, ConsoleColor? foregroundColor = null)
        {
            WriteColoredSegments((message, foregroundColor));
        }

        /// <summary>
        /// Writes a single log line composed of multiple colored text segments above the bottom taskbar.
        /// 向底部任务栏上方的滚动区域写入由多个彩色片段组成的单行日志。
        /// </summary>
        public void WriteColoredSegments(params (string Text, ConsoleColor? Color)[] segments)
        {
            lock (_syncLock)
            {
                if (!_isInteractive || !_isActive)
                {
                    WriteColoredSegmentsLine(segments);
                    return;
                }

                ClearStatusBarLocked();

                int bottomRow = GetBottomRow();
                if (_logRow >= bottomRow)
                {
                    // Scroll the console window up by 1 line so the bottom row stays reserved for the taskbar.
                    // 将控制台窗口向上滚动 1 行，确保最底行始终留给任务栏。
                    Console.SetCursorPosition(0, bottomRow);
                    Console.WriteLine();
                    bottomRow = GetBottomRow();
                    _logRow = Math.Max(Console.WindowTop, bottomRow - 1);
                }

                Console.SetCursorPosition(0, _logRow);
                WriteColoredSegmentsLine(segments);
                _logRow = Console.CursorTop;

                EnsureSpaceForStatusBarLocked();
                RenderStatusBarLocked();
            }
        }

        /// <summary>
        /// Stops the live bottom taskbar, clears it cleanly, and restores cursor position for final output.
        /// 停止实时底部任务栏，清理底行并恢复光标位置以便打印最终报告。
        /// </summary>
        public void Stop()
        {
            lock (_syncLock)
            {
                if (!_isActive || !_isInteractive) return;

                ClearStatusBarLocked();
                int targetRow = Math.Clamp(_logRow, 0, Math.Max(0, Console.BufferHeight - 1));
                Console.SetCursorPosition(0, targetRow);

                // Restore cursor visibility; ignore if unsupported by the terminal.
                // 恢复光标可见性；若终端不支持则忽略。
                try { Console.CursorVisible = true; } catch { }
                _isActive = false;
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            Stop();
            _isDisposed = true;
        }

        private void EnsureSpaceForStatusBarLocked()
        {
            int bottomRow = GetBottomRow();
            if (_logRow >= bottomRow)
            {
                Console.SetCursorPosition(0, bottomRow);
                Console.WriteLine();
                bottomRow = GetBottomRow();
                _logRow = Math.Max(Console.WindowTop, bottomRow - 1);
            }
        }

        private void ClearStatusBarLocked()
        {
            if (_lastStatusRow < 0 || _lastStatusRow >= Console.BufferHeight)
            {
                return;
            }

            int width = Math.Max(1, Console.WindowWidth - 1);
            var prevBg = Console.BackgroundColor;
            var prevFg = Console.ForegroundColor;

            Console.ResetColor();
            Console.SetCursorPosition(0, _lastStatusRow);
            Console.Write(new string(' ', width));

            Console.BackgroundColor = prevBg;
            Console.ForegroundColor = prevFg;
            _lastStatusRow = -1;
        }

        private void RenderStatusBarLocked()
        {
            int bottomRow = GetBottomRow();
            int width = Math.Max(1, Console.WindowWidth - 1);

            if (_lastStatusRow >= 0 && _lastStatusRow != bottomRow)
            {
                ClearStatusBarLocked();
            }

            string text = _statusItems.Count == 0
                ? _fallbackStatusTitle
                : " " + string.Join("  |  ", _statusItems.Select(x => $"{x.Key}: {x.Value}"));

            text = FitToDisplayWidth(text, width);

            var prevBg = Console.BackgroundColor;
            var prevFg = Console.ForegroundColor;

            Console.SetCursorPosition(0, bottomRow);
            Console.BackgroundColor = ConsoleColor.Green;
            Console.ForegroundColor = ConsoleColor.Black;
            Console.Write(text);

            Console.BackgroundColor = prevBg;
            Console.ForegroundColor = prevFg;
            _lastStatusRow = bottomRow;
        }

        private static int GetBottomRow()
        {
            int bottom = Console.WindowTop + Console.WindowHeight - 1;
            return Math.Clamp(bottom, 0, Math.Max(0, Console.BufferHeight - 1));
        }

        private static string FitToDisplayWidth(string text, int maxColumns)
        {
            var sb = new System.Text.StringBuilder(text.Length);
            int currentWidth = 0;

            foreach (char ch in text)
            {
                int charWidth = IsWideCharacter(ch) ? 2 : 1;
                if (currentWidth + charWidth > maxColumns)
                {
                    break;
                }

                sb.Append(ch);
                currentWidth += charWidth;
            }

            if (currentWidth < maxColumns)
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

        private static void WriteColoredSegmentsLine((string Text, ConsoleColor? Color)[] segments)
        {
            var originalFg = Console.ForegroundColor;
            try
            {
                foreach (var (text, color) in segments)
                {
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    Console.ForegroundColor = color ?? originalFg;
                    Console.Write(text);
                }
            }
            finally
            {
                Console.ForegroundColor = originalFg;
            }

            Console.WriteLine();
        }
    }
}
