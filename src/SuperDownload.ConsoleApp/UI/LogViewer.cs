using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Full-screen modal log viewer that displays untruncated wrapped log entries with keyboard and mouse scrolling
    /// while downloads continue uninterrupted in the background.
    /// 全屏模态日志查看器，在后台下载继续运行的同时以自动换行方式完整展示所有日志，支持键盘与鼠标滚动。
    /// </summary>
    public sealed class LogViewer
    {
        private readonly Func<IReadOnlyList<IReadOnlyList<ColoredSegment>>> _snapshotProvider;
        private readonly ConsoleInput _input;
        private readonly ConsoleStrings _strings;

        private readonly object _stateLock = new();
        private readonly ManualResetEventSlim _exitEvent = new(false);
        private readonly AutoResetEvent _wakeEvent = new(false);

        private int _scrollOffset;
        private bool _followBottom = true;
        private int _lastBodyHeight = 1;
        private int _lastTotalVisualLines;
        private int _footerStartRow;
        private IReadOnlyList<HtopHitbox> _footerHitboxes = Array.Empty<HtopHitbox>();
        private string? _hoveredActionId;
        private bool _forceFullRedraw = true;

        public LogViewer(
            Func<IReadOnlyList<IReadOnlyList<ColoredSegment>>> snapshotProvider,
            ConsoleInput input,
            ConsoleStrings strings)
        {
            _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        }

        /// <summary>
        /// Runs the modal log viewer loop until the user presses Esc/Q/E, clicks Back, or <paramref name="cancellationToken"/> fires.
        /// 运行模态日志查看器循环，直到用户按 Esc/Q/E、点击返回按钮或取消令牌触发。
        /// </summary>
        public void Run(CancellationToken cancellationToken = default)
        {
            if (Console.IsOutputRedirected)
            {
                return;
            }

            _exitEvent.Reset();
            lock (_stateLock)
            {
                _followBottom = true;
                _forceFullRedraw = true;
            }

            using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
            {
                _exitEvent.Set();
                _wakeEvent.Set();
            });

            using IDisposable altScreen = AnsiWriter.EnterAlternateScreen();

            _input.KeyPressed += OnKeyPressed;
            _input.MouseClicked += OnMouseClicked;
            _input.MouseMoved += OnMouseMoved;
            _input.Resized += OnResized;

            try
            {
                int lastWidth = -1;
                int lastHeight = -1;
                string?[] rowCache = Array.Empty<string?>();

                while (!_exitEvent.IsSet && !cancellationToken.IsCancellationRequested)
                {
                    RenderFrame(ref lastWidth, ref lastHeight, ref rowCache);
                    _wakeEvent.WaitOne(400);
                }
            }
            finally
            {
                _input.KeyPressed -= OnKeyPressed;
                _input.MouseClicked -= OnMouseClicked;
                _input.MouseMoved -= OnMouseMoved;
                _input.Resized -= OnResized;
            }
        }

        private void RenderFrame(ref int lastWidth, ref int lastHeight, ref string?[] rowCache)
        {
            int width;
            int height;
            try
            {
                width = Math.Max(20, Console.WindowWidth);
                height = Math.Max(4, Console.WindowHeight);
            }
            catch
            {
                return;
            }

            bool fullRedraw;
            string? hoveredActionId;
            lock (_stateLock)
            {
                fullRedraw = _forceFullRedraw || width != lastWidth || height != lastHeight;
                _forceFullRedraw = false;
                hoveredActionId = _hoveredActionId;
            }

            if (fullRedraw)
            {
                AnsiWriter.ClearViewport();
                lastWidth = width;
                lastHeight = height;
                rowCache = new string?[height];
            }

            HtopItem[] footerItems =
            [
                new HtopItem("↑↓", _strings.LogViewerActionScroll, "scroll_down"),
                new HtopItem("PgUp/PgDn", _strings.LogViewerActionPage, "page_down"),
                new HtopItem("Home/End", _strings.LogViewerActionHomeEnd, "end"),
                new HtopItem("Esc", _strings.LogViewerActionBack, "back")
            ];

            int safeBottomWidth = GetSafeRowWidth(width, height);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> footerRows = HtopBar.Layout(
                footerItems,
                safeBottomWidth,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: hoveredActionId);

            int footerHeight = Math.Clamp(footerRows.Count, 1, Math.Max(1, height - 2));
            int headerHeight = 1;
            int bodyHeight = Math.Max(1, height - headerHeight - footerHeight);
            int footerStartRow = height - footerHeight;

            IReadOnlyList<IReadOnlyList<ColoredSegment>> entries = _snapshotProvider();
            var wrappedLines = new List<IReadOnlyList<ColoredSegment>>(Math.Max(entries.Count, 1));
            for (int i = 0; i < entries.Count; i++)
            {
                WrapEntrySegments(entries[i], width, wrappedLines);
            }

            int totalVisualLines = wrappedLines.Count;
            int maxOffset = Math.Max(0, totalVisualLines - bodyHeight);

            int scrollOffset;
            lock (_stateLock)
            {
                _lastBodyHeight = bodyHeight;
                _lastTotalVisualLines = totalVisualLines;
                _footerStartRow = footerStartRow;
                _footerHitboxes = hitboxes;

                if (_followBottom)
                {
                    _scrollOffset = maxOffset;
                }
                else
                {
                    _scrollOffset = Math.Clamp(_scrollOffset, 0, maxOffset);
                }

                scrollOffset = _scrollOffset;
            }

            int displayLine = totalVisualLines == 0 ? 0 : Math.Min(totalVisualLines, scrollOffset + 1);
            IReadOnlyList<ColoredSegment> titleSegments = HtopBar.Title(
                _strings.LogViewerTitle(entries.Count, displayLine, totalVisualLines),
                width);

            WriteDiffRow(0, titleSegments, width, rowCache, padRight: true, padBg: null, ellipsize: false);

            // Body rows
            if (totalVisualLines == 0)
            {
                ColoredSegment[] emptySegments =
                [
                    new ColoredSegment($" {_strings.LogViewerEmpty}", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                ];
                WriteDiffRow(headerHeight, emptySegments, width, rowCache, padRight: true, padBg: null, ellipsize: true);

                for (int r = headerHeight + 1; r < footerStartRow; r++)
                {
                    WriteDiffRow(r, Array.Empty<ColoredSegment>(), width, rowCache, padRight: true, padBg: null, ellipsize: false);
                }
            }
            else
            {
                for (int i = 0; i < bodyHeight; i++)
                {
                    int row = headerHeight + i;
                    int lineIdx = scrollOffset + i;
                    if (lineIdx < totalVisualLines)
                    {
                        WriteDiffRow(row, wrappedLines[lineIdx], width, rowCache, padRight: true, padBg: null, ellipsize: false);
                    }
                    else
                    {
                        WriteDiffRow(row, Array.Empty<ColoredSegment>(), width, rowCache, padRight: true, padBg: null, ellipsize: false);
                    }
                }
            }

            // Footer rows
            for (int i = 0; i < footerHeight; i++)
            {
                int row = footerStartRow + i;
                int rowMaxCols = row == height - 1 ? safeBottomWidth : width;
                IReadOnlyList<ColoredSegment> rowSegs = i < footerRows.Count
                    ? footerRows[i]
                    : Array.Empty<ColoredSegment>();
                WriteDiffRow(row, rowSegs, rowMaxCols, rowCache, padRight: true, padBg: null, ellipsize: false);
            }
        }

        private void OnKeyPressed(ConsoleKeyEvent evt)
        {
            if (_exitEvent.IsSet)
            {
                return;
            }

            char ch = char.ToUpperInvariant(evt.UnicodeChar);

            if (evt.ConsoleKey == ConsoleKey.Escape || ch == 'Q' || ch == 'E')
            {
                _exitEvent.Set();
                _wakeEvent.Set();
                return;
            }

            lock (_stateLock)
            {
                int maxOffset = Math.Max(0, _lastTotalVisualLines - _lastBodyHeight);

                switch (evt.ConsoleKey)
                {
                    case ConsoleKey.UpArrow:
                        _followBottom = false;
                        _scrollOffset = Math.Max(0, _scrollOffset - 1);
                        break;

                    case ConsoleKey.DownArrow:
                        _scrollOffset = Math.Min(maxOffset, _scrollOffset + 1);
                        _followBottom = _scrollOffset >= maxOffset;
                        break;

                    case ConsoleKey.PageUp:
                        _followBottom = false;
                        _scrollOffset = Math.Max(0, _scrollOffset - Math.Max(1, _lastBodyHeight - 1));
                        break;

                    case ConsoleKey.PageDown:
                        _scrollOffset = Math.Min(maxOffset, _scrollOffset + Math.Max(1, _lastBodyHeight - 1));
                        _followBottom = _scrollOffset >= maxOffset;
                        break;

                    case ConsoleKey.Home:
                        _followBottom = false;
                        _scrollOffset = 0;
                        break;

                    case ConsoleKey.End:
                        _scrollOffset = maxOffset;
                        _followBottom = true;
                        break;

                    default:
                        if (ch == 'K')
                        {
                            _followBottom = false;
                            _scrollOffset = Math.Max(0, _scrollOffset - 1);
                        }
                        else if (ch == 'J')
                        {
                            _scrollOffset = Math.Min(maxOffset, _scrollOffset + 1);
                            _followBottom = _scrollOffset >= maxOffset;
                        }
                        else
                        {
                            return;
                        }

                        break;
                }
            }

            _wakeEvent.Set();
        }

        private void OnMouseClicked(ConsoleMouseClick click)
        {
            if (_exitEvent.IsSet || !click.IsLeftButton)
            {
                return;
            }

            string? hitAction = null;
            lock (_stateLock)
            {
                int rowOffset = click.Y - _footerStartRow;
                if (rowOffset >= 0)
                {
                    for (int i = 0; i < _footerHitboxes.Count; i++)
                    {
                        HtopHitbox hb = _footerHitboxes[i];
                        if (hb.RowOffset == rowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                        {
                            hitAction = hb.ActionId;
                            break;
                        }
                    }
                }

                if (hitAction == null)
                {
                    return;
                }

                int maxOffset = Math.Max(0, _lastTotalVisualLines - _lastBodyHeight);
                switch (hitAction)
                {
                    case "back":
                        _exitEvent.Set();
                        break;
                    case "scroll_down":
                        _scrollOffset = Math.Min(maxOffset, _scrollOffset + 3);
                        _followBottom = _scrollOffset >= maxOffset;
                        break;
                    case "page_down":
                        _scrollOffset = Math.Min(maxOffset, _scrollOffset + Math.Max(1, _lastBodyHeight - 1));
                        _followBottom = _scrollOffset >= maxOffset;
                        break;
                    case "end":
                        _scrollOffset = maxOffset;
                        _followBottom = true;
                        break;
                }
            }

            _wakeEvent.Set();
        }

        private void OnMouseMoved(ConsoleMouseMove move)
        {
            if (_exitEvent.IsSet)
            {
                return;
            }

            bool changed = false;
            lock (_stateLock)
            {
                string? nextHover = HtopBar.HitTest(_footerHitboxes, _footerStartRow, move.X, move.Y);
                if (!string.Equals(nextHover, _hoveredActionId, StringComparison.Ordinal))
                {
                    _hoveredActionId = nextHover;
                    changed = true;
                }
            }

            if (changed)
            {
                _wakeEvent.Set();
            }
        }

        private void OnResized(int width, int height)
        {
            lock (_stateLock)
            {
                _forceFullRedraw = true;
            }

            _wakeEvent.Set();
        }

        private static void WriteDiffRow(
            int row,
            IReadOnlyList<ColoredSegment> segments,
            int maxColumns,
            string?[] rowCache,
            bool padRight,
            Rgb? padBg,
            bool ellipsize)
        {
            if (row < 0 || row >= rowCache.Length || maxColumns <= 0)
            {
                return;
            }

            string rendered = AnsiWriter.RenderLine(segments, maxColumns, padRight, padBg, ellipsize);
            if (string.Equals(rowCache[row], rendered, StringComparison.Ordinal))
            {
                return;
            }

            rowCache[row] = rendered;
            AnsiWriter.WriteAt(0, row, segments, maxColumns, padRight, padBg, ellipsize);
        }

        /// <summary>
        /// Wraps a multi-segment log entry into visual lines of at most <paramref name="maxColumns"/> columns,
        /// preserving all segment colors and never truncating any text.
        /// 将多片段日志条目按最大列宽自动换行为多条视觉行，保留全部片段颜色且绝不截断文本。
        /// </summary>
        internal static void WrapEntrySegments(
            IReadOnlyList<ColoredSegment> entry,
            int maxColumns,
            List<IReadOnlyList<ColoredSegment>> output)
        {
            if (maxColumns <= 0)
            {
                return;
            }

            if (entry == null || entry.Count == 0)
            {
                output.Add(Array.Empty<ColoredSegment>());
                return;
            }

            // Fast path: single segment can delegate directly to TextWidth.Wrap.
            if (entry.Count == 1)
            {
                ColoredSegment only = entry[0];
                IReadOnlyList<string> wrapped = TextWidth.Wrap(only.Text, maxColumns);
                if (wrapped.Count == 0)
                {
                    output.Add(Array.Empty<ColoredSegment>());
                    return;
                }

                for (int i = 0; i < wrapped.Count; i++)
                {
                    output.Add([only with { Text = wrapped[i] }]);
                }

                return;
            }

            var currentLine = new List<ColoredSegment>();
            int currentWidth = 0;
            var chunk = new StringBuilder();

            for (int i = 0; i < entry.Count; i++)
            {
                ColoredSegment seg = entry[i];
                if (string.IsNullOrEmpty(seg.Text))
                {
                    continue;
                }

                string normalized = seg.Text.Replace("\r\n", "\n").Replace('\r', '\n');
                chunk.Clear();

                foreach (char ch in normalized)
                {
                    if (ch == '\0')
                    {
                        continue;
                    }

                    if (ch == '\n')
                    {
                        if (chunk.Length > 0)
                        {
                            currentLine.Add(seg with { Text = chunk.ToString() });
                            chunk.Clear();
                        }

                        output.Add(currentLine);
                        currentLine = new List<ColoredSegment>();
                        currentWidth = 0;
                        continue;
                    }

                    int charWidth = TextWidth.IsWide(ch) ? 2 : 1;
                    if (currentWidth > 0 && currentWidth + charWidth > maxColumns)
                    {
                        if (chunk.Length > 0)
                        {
                            currentLine.Add(seg with { Text = chunk.ToString() });
                            chunk.Clear();
                        }

                        output.Add(currentLine);
                        currentLine = new List<ColoredSegment>();
                        currentWidth = 0;
                    }

                    chunk.Append(ch);
                    currentWidth += charWidth;

                    if (currentWidth >= maxColumns)
                    {
                        currentLine.Add(seg with { Text = chunk.ToString() });
                        chunk.Clear();
                        output.Add(currentLine);
                        currentLine = new List<ColoredSegment>();
                        currentWidth = 0;
                    }
                }

                if (chunk.Length > 0)
                {
                    currentLine.Add(seg with { Text = chunk.ToString() });
                    chunk.Clear();
                }
            }

            if (currentLine.Count > 0)
            {
                output.Add(currentLine);
            }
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
