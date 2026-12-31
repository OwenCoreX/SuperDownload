using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;

namespace SuperDownload.ConsoleApp.UI
{
    public sealed partial class DownloadSessionScreen
    {
        private IReadOnlyList<ColoredSegment>[] SnapshotRecentLogs(int maxCount)
        {
            lock (_dataLock)
            {
                if (_logCount == 0 || maxCount <= 0)
                {
                    return Array.Empty<IReadOnlyList<ColoredSegment>>();
                }

                int take = Math.Min(_logCount, maxCount);
                var result = new IReadOnlyList<ColoredSegment>[take];
                int startIdx = (_logWriteIndex - take + MaxLogEntries) % MaxLogEntries;

                for (int i = 0; i < take; i++)
                {
                    result[i] = _logRing[(startIdx + i) % MaxLogEntries];
                }

                return result;
            }
        }

        private IReadOnlyList<IReadOnlyList<ColoredSegment>> SnapshotAllLogs()
        {
            lock (_dataLock)
            {
                if (_logCount == 0)
                {
                    return Array.Empty<IReadOnlyList<ColoredSegment>>();
                }

                var result = new IReadOnlyList<ColoredSegment>[_logCount];
                int startIdx = (_logWriteIndex - _logCount + MaxLogEntries) % MaxLogEntries;

                for (int i = 0; i < _logCount; i++)
                {
                    result[i] = _logRing[(startIdx + i) % MaxLogEntries];
                }

                return result;
            }
        }

        private void WriteDiffRow(
            int row,
            IReadOnlyList<ColoredSegment> segments,
            int maxColumns,
            bool padRight,
            Rgb? padBg,
            bool ellipsize)
        {
            if (row < 0 || row >= _rowCache.Length || maxColumns <= 0)
            {
                return;
            }

            string rendered = AnsiWriter.RenderLine(segments, maxColumns, padRight, padBg, ellipsize);
            if (string.Equals(_rowCache[row], rendered, StringComparison.Ordinal))
            {
                return;
            }

            _rowCache[row] = rendered;
            AnsiWriter.WriteAt(0, row, segments, maxColumns, padRight, padBg, ellipsize);
        }

        private void OnKeyPressed(ConsoleKeyEvent evt)
        {
            if (Volatile.Read(ref _inLogViewer) != 0)
            {
                return;
            }

            // Handle inline speed limit prompt input without clearing the live screen.
            bool promptHandled = false;
            Action<long>? applyCallback = null;
            long appliedBps = 0;

            lock (_dataLock)
            {
                if (_speedLimitPromptActive)
                {
                    promptHandled = true;
                    if (evt.ConsoleKey == ConsoleKey.Escape || (evt.Ctrl && evt.ConsoleKey == ConsoleKey.C))
                    {
                        _speedLimitPromptActive = false;
                        _speedLimitInput = string.Empty;
                        _speedLimitError = null;
                        _speedLimitErrorExpiresTick = 0;
                        _onSpeedLimitApply = null;
                    }
                    else if (evt.ConsoleKey == ConsoleKey.Enter)
                    {
                        if (SpeedLimitParser.TryParse(_speedLimitInput, out long parsedBps, out string? parseError))
                        {
                            applyCallback = _onSpeedLimitApply;
                            appliedBps = parsedBps;
                            _speedLimitPromptActive = false;
                            _speedLimitInput = string.Empty;
                            _speedLimitError = null;
                            _speedLimitErrorExpiresTick = 0;
                            _onSpeedLimitApply = null;
                        }
                        else
                        {
                            _speedLimitError = parseError ?? (_strings.IsZhCn ? "格式无效" : "Invalid format");
                            _speedLimitErrorExpiresTick = Environment.TickCount64 + 3500;
                        }
                    }
                    else if (evt.ConsoleKey == ConsoleKey.Backspace)
                    {
                        if (_speedLimitInput.Length > 0)
                        {
                            _speedLimitInput = _speedLimitInput[..^1];
                        }

                        _speedLimitError = null;
                        _speedLimitErrorExpiresTick = 0;
                    }
                    else if (!evt.Ctrl && !evt.Alt &&
                             evt.UnicodeChar >= 0x20 && evt.UnicodeChar != 0x7F &&
                             _speedLimitInput.Length < 32)
                    {
                        _speedLimitInput += evt.UnicodeChar;
                        _speedLimitError = null;
                        _speedLimitErrorExpiresTick = 0;
                    }
                }
            }

            if (promptHandled)
            {
                MarkDirty();
                applyCallback?.Invoke(appliedBps);
                return;
            }

            HtopItem[] actions;
            lock (_dataLock)
            {
                actions = _actions;
            }

            string? matchedActionId = MatchActionByKey(actions, evt);
            if (matchedActionId == null && !evt.Ctrl && !evt.Alt)
            {
                char upper = char.ToUpperInvariant(evt.UnicodeChar);
                if (evt.ConsoleKey == ConsoleKey.L || upper == 'L')
                {
                    matchedActionId = "speed_limit";
                }
                else if (evt.ConsoleKey == ConsoleKey.T || upper == 'T')
                {
                    matchedActionId = "telemetry_mode";
                }
            }

            if (matchedActionId == null)
            {
                return;
            }

            DispatchAction(matchedActionId);
        }

        private void OnMouseClicked(ConsoleMouseClick click)
        {
            if (Volatile.Read(ref _inLogViewer) != 0 || !click.IsLeftButton)
            {
                return;
            }

            string? hitActionId = null;
            lock (_dataLock)
            {
                if (_actionBarStartRow >= 0)
                {
                    int rowOffset = click.Y - _actionBarStartRow;
                    if (rowOffset >= 0)
                    {
                        for (int i = 0; i < _actionHitboxes.Count; i++)
                        {
                            HtopHitbox hb = _actionHitboxes[i];
                            if (hb.RowOffset == rowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                            {
                                hitActionId = hb.ActionId;
                                break;
                            }
                        }
                    }
                }
            }

            if (hitActionId != null)
            {
                DispatchAction(hitActionId);
            }
        }

        private void OnMouseMoved(ConsoleMouseMove move)
        {
            if (Volatile.Read(ref _inLogViewer) != 0)
            {
                return;
            }

            bool changed = false;
            lock (_dataLock)
            {
                string? nextHover = _speedLimitPromptActive
                    ? null
                    : HtopBar.HitTest(_actionHitboxes, _actionBarStartRow, move.X, move.Y);
                if (!string.Equals(nextHover, _hoveredActionId, StringComparison.Ordinal))
                {
                    _hoveredActionId = nextHover;
                    changed = true;
                }
            }

            if (changed)
            {
                MarkDirty();
            }
        }

        private void OnResized(int width, int height)
        {
            if (Volatile.Read(ref _inLogViewer) != 0)
            {
                return;
            }

            lock (_renderLock)
            {
                _forceFullRedraw = true;
            }

            MarkDirty();
        }

        private void DispatchAction(string actionId)
        {
            if (string.Equals(actionId, "expand", StringComparison.OrdinalIgnoreCase))
            {
                OpenLogViewerModal();
                return;
            }

            ActionInvoked?.Invoke(actionId);
        }

        private void OpenLogViewerModal()
        {
            if (_isRedirected || _input == null)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _inLogViewer, 1, 0) != 0)
            {
                return;
            }

            ConsoleInput? input = _input;
            CancellationToken ct = _cts?.Token ?? CancellationToken.None;
            if (input == null)
            {
                Interlocked.Exchange(ref _inLogViewer, 0);
                return;
            }

            // Run LogViewer on a background task so ConsoleInput's reader loop is never blocked.
            _logViewerTask = Task.Run(() =>
            {
                try
                {
                    var viewer = new LogViewer(SnapshotAllLogs, input, _strings);
                    viewer.Run(ct);
                }
                finally
                {
                    lock (_renderLock)
                    {
                        _forceFullRedraw = true;
                    }

                    Interlocked.Exchange(ref _inLogViewer, 0);
                    MarkDirty();
                    RenderFrameIfNeeded(force: true);
                }
            });
        }

        private static string? MatchActionByKey(HtopItem[] actions, ConsoleKeyEvent evt)
        {
            char pressedChar = char.ToUpperInvariant(evt.UnicodeChar);

            for (int i = 0; i < actions.Length; i++)
            {
                HtopItem item = actions[i];
                if (!item.Enabled || string.IsNullOrWhiteSpace(item.Key))
                {
                    continue;
                }

                string key = item.Key.Trim();
                if (key.Length == 1)
                {
                    char targetChar = char.ToUpperInvariant(key[0]);
                    if (pressedChar == targetChar)
                    {
                        return item.ActionId;
                    }

                    if (targetChar >= 'A' && targetChar <= 'Z' &&
                        evt.ConsoleKey == (ConsoleKey)((int)ConsoleKey.A + (targetChar - 'A')))
                    {
                        return item.ActionId;
                    }
                }
                else if (Enum.TryParse<ConsoleKey>(key, ignoreCase: true, out ConsoleKey parsedKey) &&
                         evt.ConsoleKey == parsedKey)
                {
                    return item.ActionId;
                }
            }

            return null;
        }

        private static int MeasureSegments(IReadOnlyList<ColoredSegment> segments)
        {
            int total = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                total += TextWidth.Measure(segments[i].Text);
            }

            return total;
        }

        private static int GetSafeRowWidth(int width, int height)
        {
            try
            {
                if (Console.BufferHeight <= height && width > 1)
                {
                    return width - 1;
                }
            }
            catch
            {
                // Ignore buffer query failures.
            }

            return width;
        }
    }
}
