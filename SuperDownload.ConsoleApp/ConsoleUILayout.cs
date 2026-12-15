using System;
using System.Collections.Generic;
using System.Linq;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Manages the console visual layout: scrolling English log area above and
    /// a pinned green taskbar on the bottom line of the shell window.
    /// Designed to be easily extensible via <see cref="SetStatusItem"/>.
    /// </summary>
    public sealed class ConsoleUILayout : IDisposable
    {
        private readonly object _syncLock = new();
        private readonly List<(string Key, string Value)> _statusItems = [];
        private readonly bool _isInteractive;

        private int _logRow;
        private int _lastStatusRow = -1;
        private bool _isActive;
        private bool _isDisposed;

        public ConsoleUILayout()
        {
            _isInteractive = !Console.IsOutputRedirected;
        }

        /// <summary>
        /// Activates the pinned bottom taskbar and hides the cursor during live updates.
        /// </summary>
        public void Start()
        {
            lock (_syncLock)
            {
                if (_isActive || !_isInteractive) return;

                _isActive = true;
                _logRow = Console.CursorTop;
                try { Console.CursorVisible = false; } catch { /* ignore on unsupported terminals */ }

                EnsureSpaceForStatusBarLocked();
                RenderStatusBarLocked();
            }
        }

        /// <summary>
        /// Adds or updates a key-value status item displayed in the bottom green taskbar.
        /// Call this to append more telemetry items to the taskbar in the future.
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
        /// </summary>
        public void WriteLog(string message, ConsoleColor? foregroundColor = null)
        {
            lock (_syncLock)
            {
                if (!_isInteractive || !_isActive)
                {
                    WriteColoredLine(message, foregroundColor);
                    return;
                }

                ClearStatusBarLocked();

                int bottomRow = GetBottomRow();
                if (_logRow >= bottomRow)
                {
                    // Scroll the console window up by 1 line so the bottom row stays reserved for the taskbar
                    Console.SetCursorPosition(0, bottomRow);
                    Console.WriteLine();
                    bottomRow = GetBottomRow();
                    _logRow = Math.Max(Console.WindowTop, bottomRow - 1);
                }

                Console.SetCursorPosition(0, _logRow);
                WriteColoredLine(message, foregroundColor);
                _logRow = Console.CursorTop;

                EnsureSpaceForStatusBarLocked();
                RenderStatusBarLocked();
            }
        }

        /// <summary>
        /// Stops the live bottom taskbar, clears it cleanly, and restores cursor position for final output.
        /// </summary>
        public void Stop()
        {
            lock (_syncLock)
            {
                if (!_isActive || !_isInteractive) return;

                ClearStatusBarLocked();
                int targetRow = Math.Clamp(_logRow, 0, Math.Max(0, Console.BufferHeight - 1));
                Console.SetCursorPosition(0, targetRow);

                try { Console.CursorVisible = true; } catch { /* ignore */ }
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
                ? " SuperDownload Status Bar"
                : " " + string.Join("  |  ", _statusItems.Select(x => $"{x.Key}: {x.Value}"));

            if (text.Length > width)
            {
                text = text[..width];
            }
            else if (text.Length < width)
            {
                text = text.PadRight(width);
            }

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

        private static void WriteColoredLine(string message, ConsoleColor? foregroundColor)
        {
            if (foregroundColor.HasValue)
            {
                var prevFg = Console.ForegroundColor;
                Console.ForegroundColor = foregroundColor.Value;
                Console.WriteLine(message);
                Console.ForegroundColor = prevFg;
            }
            else
            {
                Console.WriteLine(message);
            }
        }
    }
}
