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
    /// <summary>
    /// Fixed top-banner metadata for an active download session.
    /// 当前下载会话顶部固定栏展示的元数据。
    /// </summary>
    public sealed record SessionHeaderInfo(
        string FileName,
        string FileSize,
        bool SupportsRange,
        bool MultiThread,
        int ChunkCount,
        string ProxyLabel);

    /// <summary>
    /// Live worker, chunk, diagnostic health, and HTTP status metrics shown in the footer status bar.
    /// 底部状态栏展示的实时线程、分块、健康告警与最新 HTTP 状态码指标。
    /// </summary>
    public sealed record SessionStatusInfo(
        string StateText,
        int TotalWorkers,
        int ActiveWorkers,
        int IdleWorkers,
        int StealCount,
        int CompletedChunks,
        int TotalChunks,
        int WarningCount,
        int ErrorCount,
        int? LastHttpStatusCode,
        long SpeedLimitBytesPerSecond = 0,
        Version? HttpVersion = null,
        TlsConnectionInfo? TlsInfo = null,
        DownloadTelemetrySnapshot? DownloadTelemetry = null,
        SchedulerTelemetrySnapshot? SchedulerTelemetry = null,
        double ProgressPercent = 0.0);

    /// <summary>
    /// Full-frame htop-style live download session screen with strict non-overlapping regions,
    /// differential row rendering (<= 10 fps), clickable wrapped action bar, and modal full-log viewer.
    /// 全帧自绘 htop 风格实时下载会话屏幕，具备严格不重叠分区、差量行渲染（<=10fps）、可点击折行功能栏与模态完整日志查看器。
    /// </summary>
    public sealed class DownloadSessionScreen : ILogSink, IDisposable
    {
        private const int MaxLogEntries = 2000;
        private const int RepaintIntervalMs = 100; // <= 10 fps
        private const int SpinnerIntervalMs = 250; // 4 fps subtle spinner
        private static readonly Rgb IdmDarkGreen = new(21, 128, 61);
        private static readonly Rgb IdmLightGreen = new(74, 222, 128);
        private static readonly string[] SpinnerFrames = ["-", "\\", "|", "/"];

        private readonly ConsoleStrings _strings;
        private readonly string _performanceBarStyle;
        private readonly bool _isRedirected;
        private readonly SpeedChartRenderer _speedChart = new();

        private readonly object _dataLock = new();
        private readonly object _lifecycleLock = new();
        private readonly object _renderLock = new();

        private readonly IReadOnlyList<ColoredSegment>[] _logRing = new IReadOnlyList<ColoredSegment>[MaxLogEntries];
        private int _logWriteIndex;
        private int _logCount;

        private SessionHeaderInfo? _header;
        private IReadOnlyList<ColoredSegment> _progressSegments = Array.Empty<ColoredSegment>();
        private bool _useIdmProgressBar;
        private double _idmProgressPercent;
        private byte[]? _idmWorkerBuckets;
        private IReadOnlyList<ColoredSegment>? _idmTransferStatsSegments;
        private PerformanceSnapshot _perfSnapshot;
        private SessionStatusInfo? _status;
        private HtopItem[] _actions;
        private bool _geekTelemetryMode;

        // Inline speed limit prompt state (rendered on the bottom action bar without clearing the screen).
        private bool _speedLimitPromptActive;
        private string _speedLimitInput = string.Empty;
        private long _speedLimitCurrentBps;
        private string? _speedLimitError;
        private long _speedLimitErrorExpiresTick;
        private Action<long>? _onSpeedLimitApply;

        private IReadOnlyList<HtopHitbox> _actionHitboxes = Array.Empty<HtopHitbox>();
        private int _actionBarStartRow = -1;

        private ConsoleInput? _input;
        private CancellationTokenSource? _cts;
        private Task? _renderLoopTask;
        private Task? _logViewerTask;

        private int _dirty;
        private int _inLogViewer;
        private bool _forceFullRedraw = true;
        private bool _started;
        private bool _disposed;

        private int _lastWidth = -1;
        private int _lastHeight = -1;
        private int _lastSpinnerFrame = -1;
        private string?[] _rowCache = Array.Empty<string?>();

        public event Action<string>? ActionInvoked;

        public DownloadSessionScreen(
            ConsoleStrings strings,
            string performanceBarStyle = "htop",
            string telemetryMode = "geek")
        {
            _strings = strings ?? throw new ArgumentNullException(nameof(strings));
            _performanceBarStyle = string.IsNullOrWhiteSpace(performanceBarStyle) ? "htop" : performanceBarStyle.Trim();
            _geekTelemetryMode = !string.Equals(telemetryMode?.Trim(), "compact", StringComparison.OrdinalIgnoreCase);
            _isRedirected = Console.IsOutputRedirected;

            _actions =
            [
                new HtopItem("P", _strings.ActionPauseLabel, "pause"),
                new HtopItem("C", _strings.ActionCancelLabel, "cancel"),
                new HtopItem("E", _strings.ActionExpandLog, "expand")
            ];
        }

        public bool IsGeekTelemetryMode
        {
            get
            {
                lock (_dataLock)
                {
                    return _geekTelemetryMode;
                }
            }
        }

        public bool ToggleTelemetryMode()
        {
            bool next;
            lock (_dataLock)
            {
                _geekTelemetryMode = !_geekTelemetryMode;
                next = _geekTelemetryMode;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }

            return next;
        }

        public void SetTelemetryMode(string? mode)
        {
            bool next = !string.Equals(mode?.Trim(), "compact", StringComparison.OrdinalIgnoreCase);
            lock (_dataLock)
            {
                _geekTelemetryMode = next;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void AddSpeedSample(double bytesPerSecond)
        {
            _speedChart.AddSample(bytesPerSecond);
            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void ResetSpeedChart()
        {
            _speedChart.Reset();
            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void OpenSpeedLimitPrompt(long currentLimitBytesPerSecond, Action<long> onApply)
        {
            if (_isRedirected)
            {
                return;
            }

            lock (_dataLock)
            {
                _speedLimitPromptActive = true;
                _speedLimitInput = string.Empty;
                _speedLimitCurrentBps = Math.Max(0L, currentLimitBytesPerSecond);
                _speedLimitError = null;
                _speedLimitErrorExpiresTick = 0;
                _onSpeedLimitApply = onApply;
            }

            MarkDirty();
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _started)
                {
                    return;
                }

                _started = true;
                if (_isRedirected)
                {
                    return;
                }

                try { Console.CursorVisible = false; } catch { }
                try { Console.Clear(); } catch { }

                lock (_renderLock)
                {
                    _lastWidth = -1;
                    _lastHeight = -1;
                    _rowCache = Array.Empty<string?>();
                    _forceFullRedraw = true;
                }

                _cts = new CancellationTokenSource();
                _input = new ConsoleInput();
                _input.KeyPressed += OnKeyPressed;
                _input.MouseClicked += OnMouseClicked;
                _input.Resized += OnResized;
                _input.Start();

                MarkDirty();
                RenderFrameIfNeeded(force: true);

                CancellationToken token = _cts.Token;
                _renderLoopTask = Task.Run(() => RenderLoop(token));
            }
        }

        public void Stop()
        {
            ConsoleInput? inputToDispose;
            CancellationTokenSource? ctsToDispose;
            Task? renderTask;
            Task? viewerTask;

            lock (_lifecycleLock)
            {
                if (!_started)
                {
                    return;
                }

                _started = false;
                inputToDispose = _input;
                ctsToDispose = _cts;
                renderTask = _renderLoopTask;
                viewerTask = _logViewerTask;

                _input = null;
                _cts = null;
                _renderLoopTask = null;
                _logViewerTask = null;
            }

            if (inputToDispose != null)
            {
                inputToDispose.KeyPressed -= OnKeyPressed;
                inputToDispose.MouseClicked -= OnMouseClicked;
                inputToDispose.Resized -= OnResized;
            }

            try { ctsToDispose?.Cancel(); } catch { }
            try { viewerTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
            try { renderTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
            try { inputToDispose?.Dispose(); } catch { }
            try { ctsToDispose?.Dispose(); } catch { }

            if (!_isRedirected)
            {
                try
                {
                    Console.ResetColor();
                    int targetRow = Math.Max(0, Console.WindowHeight - 1);
                    Console.SetCursorPosition(0, targetRow);
                    Console.WriteLine();
                }
                catch
                {
                    // Ignore terminal state restoration errors.
                }

                try { Console.CursorVisible = true; } catch { }
            }
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            Stop();
        }

        public void SetHeader(SessionHeaderInfo header)
        {
            if (header == null)
            {
                return;
            }

            lock (_dataLock)
            {
                _header = header;
            }

            if (_isRedirected)
            {
                string modeTag = header.MultiThread
                    ? _strings.SessionMultiThreadTag(header.ChunkCount)
                    : _strings.SessionSingleStreamTag;
                string rangeTag = header.SupportsRange
                    ? _strings.SessionResumableYes
                    : _strings.SessionResumableNo;
                Console.WriteLine($"{header.FileName} | {header.FileSize} | {rangeTag} | {modeTag} | {_strings.SessionProxyShort}: {header.ProxyLabel}");
                return;
            }

            MarkDirty();
        }

        public void AppendLog(IReadOnlyList<ColoredSegment> segments, string plainText)
        {
            IReadOnlyList<ColoredSegment> entry = segments is { Count: > 0 }
                ? segments
                : [new ColoredSegment(plainText ?? string.Empty, Fg: UIColors.White, FallbackFg: ConsoleColor.White)];

            lock (_dataLock)
            {
                _logRing[_logWriteIndex] = entry;
                _logWriteIndex = (_logWriteIndex + 1) % MaxLogEntries;
                if (_logCount < MaxLogEntries)
                {
                    _logCount++;
                }
            }

            if (_isRedirected)
            {
                Console.WriteLine(plainText ?? string.Empty);
                return;
            }

            MarkDirty();
        }

        public void AppendLog(string plainText, Rgb? fg = null, ConsoleColor? fallbackFg = null)
        {
            string text = plainText ?? string.Empty;
            ColoredSegment[] segments =
            [
                new ColoredSegment(text, Fg: fg ?? UIColors.White, FallbackFg: fallbackFg ?? ConsoleColor.White)
            ];
            AppendLog(segments, text);
        }

        public void SetProgress(IReadOnlyList<ColoredSegment> progressSegments)
        {
            lock (_dataLock)
            {
                _useIdmProgressBar = false;
                _progressSegments = progressSegments ?? Array.Empty<ColoredSegment>();
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void SetProgressBar(
            double progressPercent,
            byte[]? workerBuckets,
            IReadOnlyList<ColoredSegment>? transferStatsSegments = null)
        {
            byte[]? bucketsCopy = workerBuckets is { Length: > 0 } ? (byte[])workerBuckets.Clone() : null;

            lock (_dataLock)
            {
                _useIdmProgressBar = true;
                _idmProgressPercent = progressPercent;
                _idmWorkerBuckets = bucketsCopy;
                _idmTransferStatsSegments = transferStatsSegments;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void UpdatePerformance(PerformanceSnapshot snapshot)
        {
            lock (_dataLock)
            {
                _perfSnapshot = snapshot;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void UpdateStatus(SessionStatusInfo status)
        {
            if (status == null)
            {
                return;
            }

            lock (_dataLock)
            {
                _status = status;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        public void SetActions(params HtopItem[] items)
        {
            lock (_dataLock)
            {
                _actions = items is { Length: > 0 } ? [.. items] : Array.Empty<HtopItem>();
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        private void MarkDirty()
        {
            Interlocked.Exchange(ref _dirty, 1);
        }

        private void RenderLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (Volatile.Read(ref _inLogViewer) == 0)
                    {
                        RenderFrameIfNeeded(force: false);
                    }

                    Thread.Sleep(RepaintIntervalMs);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (!ct.IsCancellationRequested)
                    {
                        Thread.Sleep(RepaintIntervalMs);
                    }
                }
            }
        }

        private void RenderFrameIfNeeded(bool force)
        {
            if (_isRedirected || Volatile.Read(ref _inLogViewer) != 0)
            {
                return;
            }

            bool wasDirty = Interlocked.Exchange(ref _dirty, 0) != 0;
            long nowTick = Environment.TickCount64;
            int spinnerFrame = (int)(nowTick / SpinnerIntervalMs) % SpinnerFrames.Length;
            bool shouldAnimateSpinner;
            bool promptErrorExpired = false;
            lock (_dataLock)
            {
                shouldAnimateSpinner = ShouldAnimateSpinner(_useIdmProgressBar, _idmProgressPercent, _idmTransferStatsSegments, _status);
                if (_speedLimitPromptActive && _speedLimitError != null && _speedLimitErrorExpiresTick > 0 && nowTick >= _speedLimitErrorExpiresTick)
                {
                    _speedLimitError = null;
                    _speedLimitErrorExpiresTick = 0;
                    promptErrorExpired = true;
                }
            }

            bool spinnerAdvanced = shouldAnimateSpinner && spinnerFrame != _lastSpinnerFrame;
            if (!force && !wasDirty && !spinnerAdvanced && !promptErrorExpired)
            {
                return;
            }

            lock (_renderLock)
            {
                _lastSpinnerFrame = spinnerFrame;
                if (Volatile.Read(ref _inLogViewer) != 0)
                {
                    return;
                }

                int width;
                int height;
                try
                {
                    width = Math.Max(20, Console.WindowWidth);
                    height = Math.Max(6, Console.WindowHeight);
                }
                catch
                {
                    return;
                }

                if (_forceFullRedraw || width != _lastWidth || height != _lastHeight)
                {
                    try { Console.Clear(); } catch { }
                    _lastWidth = width;
                    _lastHeight = height;
                    _rowCache = new string?[height];
                    _forceFullRedraw = false;
                }

                // Snapshot state under _dataLock
                SessionHeaderInfo? header;
                IReadOnlyList<ColoredSegment> progressSegments;
                bool useIdmProgressBar;
                double idmProgressPercent;
                byte[]? idmWorkerBuckets;
                IReadOnlyList<ColoredSegment>? idmTransferStats;
                PerformanceSnapshot perfSnapshot;
                SessionStatusInfo? status;
                HtopItem[] actions;
                bool geekMode;
                bool promptActive;
                string promptInput;
                long promptCurrentLimit;
                string? promptError;
                lock (_dataLock)
                {
                    header = _header;
                    progressSegments = _progressSegments;
                    useIdmProgressBar = _useIdmProgressBar;
                    idmProgressPercent = _idmProgressPercent;
                    idmWorkerBuckets = _idmWorkerBuckets;
                    idmTransferStats = _idmTransferStatsSegments;
                    perfSnapshot = _perfSnapshot;
                    status = _status;
                    actions = _actions;
                    geekMode = _geekTelemetryMode;
                    promptActive = _speedLimitPromptActive;
                    promptInput = _speedLimitInput;
                    promptCurrentLimit = _speedLimitCurrentBps;
                    promptError = _speedLimitError;
                }

                int safeBottomWidth = GetSafeRowWidth(width, height);

                // 1. Top Fixed Metadata Header (1-2 rows) + Separator (1 row)
                IReadOnlyList<IReadOnlyList<ColoredSegment>> headerRows = BuildHeaderRows(header, width);
                int headerRowCount = Math.Min(headerRows.Count, Math.Max(1, height - 5));
                bool showTopSep = height >= headerRowCount + 5;
                int logStartRow = headerRowCount + (showTopSep ? 1 : 0);

                // 2. Bottom Regions (computed bottom-up so nothing ever overlaps)
                IReadOnlyList<IReadOnlyList<ColoredSegment>> actionRows;
                IReadOnlyList<HtopHitbox> hitboxes;
                if (promptActive)
                {
                    actionRows = [BuildSpeedLimitPromptRow(promptInput, promptCurrentLimit, promptError, safeBottomWidth)];
                    hitboxes = Array.Empty<HtopHitbox>();
                }
                else
                {
                    actionRows = HtopBar.Layout(actions, safeBottomWidth, out hitboxes);
                }

                int actionRowCount = Math.Min(Math.Max(1, actionRows.Count), 2);

                IReadOnlyList<IReadOnlyList<ColoredSegment>> statusRows = geekMode
                    ? BuildGeekStatusRows(status, width)
                    : BuildStatusRows(status, width);
                int maxStatusRows = geekMode ? 4 : 3;
                int statusRowCount = Math.Min(Math.Max(1, statusRows.Count), maxStatusRows);

                IReadOnlyList<IReadOnlyList<ColoredSegment>> perfRows;
                if (geekMode)
                {
                    (_, double avgBps, double peakBps, _) = _speedChart.GetStats();
                    string sparkline = _speedChart.RenderSparkline(width >= 110 ? 12 : 8);
                    double? diskIoLatMs = status?.DownloadTelemetry is { DiskWriteLatencyMs: > 0.0 } dt
                        ? dt.DiskWriteLatencyMs
                        : null;
                    perfRows = PerformanceMonitor.RenderGeek(
                        perfSnapshot,
                        _performanceBarStyle,
                        width,
                        _strings,
                        diskIoLatencyMs: diskIoLatMs,
                        netSparkline: sparkline,
                        netAvgBps: avgBps,
                        netPeakBps: peakBps);
                }
                else
                {
                    perfRows = PerformanceMonitor.Render(
                        perfSnapshot,
                        _performanceBarStyle,
                        width,
                        _strings);
                }

                int perfRowCount = Math.Min(Math.Max(1, perfRows.Count), 2);

                bool showTransferStatsRow = useIdmProgressBar && idmTransferStats is { Count: > 0 };
                int progressRowCount = showTransferStatsRow ? 2 : 1;
                int footerTotalWithoutProgSep = actionRowCount + statusRowCount + perfRowCount + progressRowCount;

                // Shrink footer gracefully on tiny terminals (< 12 rows)
                if (logStartRow + footerTotalWithoutProgSep >= height)
                {
                    perfRowCount = Math.Min(perfRowCount, 1);
                    statusRowCount = Math.Min(statusRowCount, 1);
                    actionRowCount = Math.Min(actionRowCount, 1);
                    footerTotalWithoutProgSep = actionRowCount + statusRowCount + perfRowCount + progressRowCount;
                    if (logStartRow + footerTotalWithoutProgSep >= height && showTransferStatsRow)
                    {
                        showTransferStatsRow = false;
                        progressRowCount = 1;
                        footerTotalWithoutProgSep = actionRowCount + statusRowCount + perfRowCount + progressRowCount;
                    }
                }

                bool showProgressSep = (height - footerTotalWithoutProgSep - logStartRow) >= 2;
                int progressSepRow = showProgressSep ? height - footerTotalWithoutProgSep - 1 : -1;
                int progressStartRow = height - footerTotalWithoutProgSep;
                int perfStartRow = progressStartRow + progressRowCount;
                int statusStartRow = perfStartRow + perfRowCount;
                int actionStartRow = statusStartRow + statusRowCount;

                lock (_dataLock)
                {
                    _actionBarStartRow = actionStartRow;
                    _actionHitboxes = hitboxes;
                }

                // 3. Docked Live Speed Chart directly above progressSepRow (auto-shrinks or hides on short terminals)
                int middleEndRowExclusive = showProgressSep ? progressSepRow : progressStartRow;
                int middleHeight = Math.Max(0, middleEndRowExclusive - logStartRow);
                int chartRowCount = ComputeChartRowCount(middleHeight, width);
                bool showChartSep = chartRowCount > 0 && (middleHeight - chartRowCount) >= 1;
                int chartStartRow = middleEndRowExclusive - chartRowCount;
                int chartSepRow = showChartSep ? chartStartRow - 1 : -1;
                int logEndRowExclusive = showChartSep ? chartSepRow : chartStartRow;
                int logHeight = Math.Max(0, logEndRowExclusive - logStartRow);

                // Render Region 1: Header + Top Separator
                for (int i = 0; i < headerRowCount; i++)
                {
                    WriteDiffRow(i, headerRows[i], width, padRight: true, padBg: null, ellipsize: true);
                }

                ColoredSegment[] separatorSegments =
                [
                    new ColoredSegment(new string('─', width), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                ];

                if (showTopSep)
                {
                    WriteDiffRow(headerRowCount, separatorSegments, width, padRight: true, padBg: null, ellipsize: false);
                }

                // Render Region 2: Middle Event Log Region (supports multi-line wrapping so long log entries aren't clipped)
                if (logHeight > 0)
                {
                    IReadOnlyList<ColoredSegment>[] recentLogs = SnapshotRecentLogs(logHeight);
                    var visualRows = new List<IReadOnlyList<ColoredSegment>>(logHeight * 2);
                    for (int i = 0; i < recentLogs.Length; i++)
                    {
                        visualRows.AddRange(WrapLogSegments(recentLogs[i], width, maxLinesPerEntry: 3));
                    }

                    int startIdx = Math.Max(0, visualRows.Count - logHeight);
                    for (int i = 0; i < logHeight; i++)
                    {
                        int row = logStartRow + i;
                        int srcIdx = startIdx + i;
                        IReadOnlyList<ColoredSegment> line = srcIdx < visualRows.Count
                            ? visualRows[srcIdx]
                            : Array.Empty<ColoredSegment>();
                        WriteDiffRow(row, line, width, padRight: true, padBg: null, ellipsize: false);
                    }
                }

                // Render Region 2b: Docked Live Speed Chart (directly above progressSepRow)
                if (showChartSep && chartSepRow >= 0 && chartSepRow < height)
                {
                    WriteDiffRow(chartSepRow, separatorSegments, width, padRight: true, padBg: null, ellipsize: false);
                }

                if (chartRowCount > 0)
                {
                    IReadOnlyList<IReadOnlyList<ColoredSegment>> chartRows = _speedChart.RenderChart(width, chartRowCount, _strings);
                    for (int i = 0; i < chartRowCount; i++)
                    {
                        int row = chartStartRow + i;
                        if (row < 0 || row >= height)
                        {
                            continue;
                        }

                        IReadOnlyList<ColoredSegment> segs = i < chartRows.Count
                            ? chartRows[i]
                            : Array.Empty<ColoredSegment>();
                        WriteDiffRow(row, segs, width, padRight: true, padBg: null, ellipsize: false);
                    }
                }

                // Render Region 3: Separator + Optional Transfer Stats + Full-Width IDM Progress Bar (or legacy Progress Row)
                if (showProgressSep && progressSepRow >= 0 && progressSepRow < height)
                {
                    WriteDiffRow(progressSepRow, separatorSegments, width, padRight: true, padBg: null, ellipsize: false);
                }

                if (useIdmProgressBar)
                {
                    int barRow = progressStartRow;
                    if (showTransferStatsRow && idmTransferStats != null && progressStartRow >= 0 && progressStartRow < height)
                    {
                        IReadOnlyList<ColoredSegment> statsWithPct = BuildTransferStatsWithPercentSegments(
                            idmProgressPercent,
                            idmTransferStats,
                            status?.StateText,
                            spinnerFrame);
                        WriteDiffRow(progressStartRow, statsWithPct, width, padRight: true, padBg: null, ellipsize: true);
                        barRow = progressStartRow + 1;
                    }

                    if (barRow >= 0 && barRow < height)
                    {
                        IReadOnlyList<ColoredSegment> barSegs = BuildIdmProgressBarSegments(
                            idmProgressPercent,
                            idmWorkerBuckets,
                            width,
                            includePercent: !showTransferStatsRow);
                        WriteDiffRow(barRow, barSegs, width, padRight: true, padBg: null, ellipsize: false);
                    }
                }
                else if (progressStartRow >= 0 && progressStartRow < height)
                {
                    WriteDiffRow(progressStartRow, progressSegments, width, padRight: true, padBg: null, ellipsize: true);
                }

                // Render Region 4: Performance Bar
                bool isTextPerf = string.Equals(_performanceBarStyle, "text", StringComparison.OrdinalIgnoreCase);
                Rgb? perfPadBg = isTextPerf ? UIColors.PerfPurpleBg : null;
                for (int i = 0; i < perfRowCount; i++)
                {
                    int row = perfStartRow + i;
                    if (row < 0 || row >= height)
                    {
                        continue;
                    }

                    IReadOnlyList<ColoredSegment> segs = i < perfRows.Count
                        ? perfRows[i]
                        : Array.Empty<ColoredSegment>();
                    WriteDiffRow(row, segs, width, padRight: true, padBg: perfPadBg, ellipsize: true);
                }

                // Render Region 5: Status Bar
                for (int i = 0; i < statusRowCount; i++)
                {
                    int row = statusStartRow + i;
                    if (row < 0 || row >= height)
                    {
                        continue;
                    }

                    IReadOnlyList<ColoredSegment> segs = i < statusRows.Count
                        ? statusRows[i]
                        : Array.Empty<ColoredSegment>();
                    WriteDiffRow(row, segs, width, padRight: true, padBg: null, ellipsize: true);
                }

                // Render Region 6: Clickable htop Action Bar
                for (int i = 0; i < actionRowCount; i++)
                {
                    int row = actionStartRow + i;
                    if (row < 0 || row >= height)
                    {
                        continue;
                    }

                    int rowMaxCols = row == height - 1 ? safeBottomWidth : width;
                    IReadOnlyList<ColoredSegment> segs = i < actionRows.Count
                        ? actionRows[i]
                        : Array.Empty<ColoredSegment>();
                    WriteDiffRow(row, segs, rowMaxCols, padRight: true, padBg: null, ellipsize: false);
                }
            }
        }

        private IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildHeaderRows(SessionHeaderInfo? header, int width)
        {
            if (header == null)
            {
                return
                [
                    HtopBar.Title(_strings.DownloadCenterTitle, width)
                ];
            }

            var groups = new List<IReadOnlyList<ColoredSegment>>(5)
            {
                new ColoredSegment[]
                {
                    new(header.FileName, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)
                },
                new ColoredSegment[]
                {
                    new(header.FileSize, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.SessionResumableLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new(
                        header.SupportsRange ? _strings.SessionYes : _strings.SessionNo,
                        Fg: header.SupportsRange ? UIColors.Green : UIColors.Red,
                        Bold: true,
                        FallbackFg: header.SupportsRange ? ConsoleColor.Green : ConsoleColor.Red)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.SessionMultiThreadLabel}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new(
                        header.MultiThread
                            ? _strings.SessionMultiThreadYes(header.ChunkCount)
                            : _strings.SessionMultiThreadNo,
                        Fg: header.MultiThread ? UIColors.Green : UIColors.Red,
                        Bold: true,
                        FallbackFg: header.MultiThread ? ConsoleColor.Green : ConsoleColor.Red)
                }
            };

            if (!string.IsNullOrWhiteSpace(header.ProxyLabel))
            {
                groups.Add(
                [
                    new ColoredSegment($"{_strings.SessionProxyShort}: ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(header.ProxyLabel, Fg: UIColors.Blue, FallbackFg: ConsoleColor.Blue)
                ]);
            }

            var sep = new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            int sepWidth = TextWidth.Measure(sep.Text);

            var rows = new List<IReadOnlyList<ColoredSegment>>(2);
            var currentRow = new List<ColoredSegment>();
            int currentWidth = 0;

            for (int i = 0; i < groups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = groups[i];
                int groupWidth = MeasureSegments(group);
                int needed = currentWidth > 0 ? sepWidth + groupWidth : groupWidth;

                if (currentWidth > 0 && currentWidth + needed > width && rows.Count == 0)
                {
                    rows.Add(currentRow);
                    currentRow = new List<ColoredSegment>();
                    currentWidth = 0;
                }

                if (currentWidth > 0)
                {
                    currentRow.Add(sep);
                    currentWidth += sepWidth;
                }

                for (int s = 0; s < group.Count; s++)
                {
                    currentRow.Add(group[s]);
                }

                currentWidth += groupWidth;
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            return rows;
        }

        private IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildStatusRows(SessionStatusInfo? status, int width)
        {
            if (status == null)
            {
                return
                [
                    [new ColoredSegment(_strings.StatusBarFallbackTitle, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)]
                ];
            }

            Rgb stateColor = ResolveStateColor(status.StateText);

            var leftGroups = new List<IReadOnlyList<ColoredSegment>>(5)
            {
                new ColoredSegment[]
                {
                    new($"{_strings.StatusState}: ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new(status.StateText, Fg: stateColor, Bold: true, FallbackFg: AnsiWriter.ApproximateConsoleColor(stateColor))
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusThreadsActive}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}({1}, {2})",
                            status.TotalWorkers,
                            status.ActiveWorkers,
                            status.SchedulerTelemetry is { ConfiguredWorkers: > 0 } st ? st.ConfiguredWorkers : status.TotalWorkers),
                        Fg: UIColors.White,
                        FallbackFg: ConsoleColor.White)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusIdleShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(status.IdleWorkers.ToString(CultureInfo.InvariantCulture), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusStealsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        status.StealCount.ToString(CultureInfo.InvariantCulture),
                        Fg: status.StealCount > 0 ? UIColors.Yellow : UIColors.Gray,
                        FallbackFg: status.StealCount > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray)
                },
                new ColoredSegment[]
                {
                    new($"{_strings.StatusChunks}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new(
                        string.Format(CultureInfo.InvariantCulture, "{0}/{1}", status.CompletedChunks, status.TotalChunks),
                        Fg: UIColors.BrightGreen,
                        FallbackFg: ConsoleColor.Green)
                }
            };

            if (status.SpeedLimitBytesPerSecond > 0)
            {
                leftGroups.Add(
                [
                    new ColoredSegment(
                        _strings.StatusSpeedLimitTag(FileHelper.FormatSpeed(status.SpeedLimitBytesPerSecond)),
                        Fg: UIColors.Yellow,
                        Bold: true,
                        FallbackFg: ConsoleColor.Yellow)
                ]);
            }

            List<ColoredSegment> rightSegments = BuildRightHealthAndHttpSegments(status);
            int rightWidth = MeasureSegments(rightSegments);

            var sep = new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            int sepWidth = TextWidth.Measure(sep.Text);

            // Check if all left groups + gap + right segments fit on a single row
            int totalLeftWidth = 0;
            for (int i = 0; i < leftGroups.Count; i++)
            {
                if (i > 0) totalLeftWidth += sepWidth;
                totalLeftWidth += MeasureSegments(leftGroups[i]);
            }

            if (totalLeftWidth + 2 + rightWidth <= width)
            {
                var singleRow = new List<ColoredSegment>(20);
                for (int i = 0; i < leftGroups.Count; i++)
                {
                    if (i > 0) singleRow.Add(sep);
                    singleRow.AddRange(leftGroups[i]);
                }

                int padSpaces = width - totalLeftWidth - rightWidth;
                if (padSpaces > 0)
                {
                    singleRow.Add(new ColoredSegment(new string(' ', padSpaces)));
                }

                singleRow.AddRange(rightSegments);
                return [singleRow];
            }

            // Wrap cleanly into 2 rows, placing right-aligned health + HTTP status on row 2
            var row1 = new List<ColoredSegment>();
            var row2 = new List<ColoredSegment>();
            int row1Width = 0;
            int row2Width = 0;
            bool onRow2 = false;

            for (int i = 0; i < leftGroups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = leftGroups[i];
                int groupWidth = MeasureSegments(group);

                if (!onRow2)
                {
                    int needed = row1Width > 0 ? sepWidth + groupWidth : groupWidth;
                    if (row1Width > 0 && row1Width + needed > width)
                    {
                        onRow2 = true;
                    }
                }

                if (!onRow2)
                {
                    if (row1Width > 0)
                    {
                        row1.Add(sep);
                        row1Width += sepWidth;
                    }

                    row1.AddRange(group);
                    row1Width += groupWidth;
                }
                else
                {
                    if (row2Width > 0)
                    {
                        row2.Add(sep);
                        row2Width += sepWidth;
                    }

                    row2.AddRange(group);
                    row2Width += groupWidth;
                }
            }

            int row2Gap = width - row2Width - rightWidth;
            if (row2Gap >= 2)
            {
                row2.Add(new ColoredSegment(new string(' ', row2Gap)));
            }
            else if (row2Width > 0)
            {
                row2.Add(sep);
            }

            row2.AddRange(rightSegments);

            return [row1, row2];
        }

        private List<ColoredSegment> BuildRightHealthAndHttpSegments(SessionStatusInfo status)
        {
            var segs = new List<ColoredSegment>(6);

            if (status.WarningCount <= 0 && status.ErrorCount <= 0)
            {
                segs.Add(new ColoredSegment(
                    _strings.StatusHealthy,
                    Fg: UIColors.Green,
                    Bold: true,
                    FallbackFg: ConsoleColor.Green));
            }
            else
            {
                if (status.WarningCount > 0)
                {
                    segs.Add(new ColoredSegment(
                        _strings.StatusWarningsCount(status.WarningCount),
                        Fg: UIColors.Orange,
                        Bold: true,
                        FallbackFg: ConsoleColor.DarkYellow));
                }

                if (status.ErrorCount > 0)
                {
                    if (status.WarningCount > 0)
                    {
                        segs.Add(new ColoredSegment(" ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                    }

                    segs.Add(new ColoredSegment(
                        _strings.StatusErrorsCount(status.ErrorCount),
                        Fg: UIColors.Red,
                        Bold: true,
                        FallbackFg: ConsoleColor.Red));
                }
            }

            segs.Add(new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));

            if (status.LastHttpStatusCode.HasValue)
            {
                int code = status.LastHttpStatusCode.Value;
                (Rgb fg, ConsoleColor fallback) = ResolveHttpStatusColor(code);
                segs.Add(new ColoredSegment(
                    FormatHttpStatus(code),
                    Fg: fg,
                    Bold: true,
                    FallbackFg: fallback));
            }
            else
            {
                segs.Add(new ColoredSegment(
                    "HTTP ---",
                    Fg: UIColors.DarkGray,
                    Bold: false,
                    FallbackFg: ConsoleColor.DarkGray));
            }

            if (status.HttpVersion != null)
            {
                segs.Add(new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                segs.Add(new ColoredSegment(
                    FormatHttpVersion(status.HttpVersion),
                    Fg: UIColors.HtopCyan,
                    Bold: true,
                    FallbackFg: ConsoleColor.Cyan));
            }

            string? tlsLabel = FormatTlsInfo(status.TlsInfo, status.HttpVersion, out Rgb tlsColor, out ConsoleColor tlsFallback);
            if (!string.IsNullOrEmpty(tlsLabel))
            {
                segs.Add(new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                segs.Add(new ColoredSegment(
                    tlsLabel,
                    Fg: tlsColor,
                    Bold: false,
                    FallbackFg: tlsFallback));
            }

            return segs;
        }

        internal static string FormatHttpVersion(Version version)
        {
            return version.Major switch
            {
                3 => "HTTP/3",
                2 => "HTTP/2",
                1 => string.Format(CultureInfo.InvariantCulture, "HTTP/1.{0}", version.Minor),
                _ => string.Format(CultureInfo.InvariantCulture, "HTTP/{0}.{1}", version.Major, version.Minor)
            };
        }

        internal static string? FormatTlsInfo(
            TlsConnectionInfo? tlsInfo,
            Version? httpVersion,
            out Rgb color,
            out ConsoleColor fallback)
        {
            if (tlsInfo is { IsTls: true })
            {
                string protocolText = tlsInfo.Protocol switch
                {
                    SslProtocols.Tls13 => "TLS 1.3",
                    SslProtocols.Tls12 => "TLS 1.2",
                    (SslProtocols)768 => "TLS 1.1",
                    (SslProtocols)192 => "TLS 1.0",
                    _ => tlsInfo.Protocol != SslProtocols.None ? tlsInfo.Protocol.ToString() : "TLS"
                };

                color = tlsInfo.Protocol == SslProtocols.Tls13 ? UIColors.BrightGreen : UIColors.Green;
                fallback = ConsoleColor.Green;

                string? suite = ShortenCipherSuiteName(tlsInfo.CipherSuiteName);
                return string.IsNullOrEmpty(suite)
                    ? protocolText
                    : $"{protocolText} {suite}";
            }

            if (httpVersion is { Major: 3 })
            {
                color = UIColors.BrightGreen;
                fallback = ConsoleColor.Green;
                return "TLS 1.3 (QUIC)";
            }

            if (tlsInfo is { IsTls: false })
            {
                color = UIColors.Yellow;
                fallback = ConsoleColor.Yellow;
                return "No TLS";
            }

            color = UIColors.DarkGray;
            fallback = ConsoleColor.DarkGray;
            return null;
        }

        private static string? ShortenCipherSuiteName(string? rawSuite)
        {
            if (string.IsNullOrWhiteSpace(rawSuite))
            {
                return null;
            }

            string trimmed = rawSuite.Trim();
            if (trimmed.StartsWith("TLS_", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[4..];
            }

            trimmed = trimmed.Replace("_WITH_", "_", StringComparison.OrdinalIgnoreCase);
            return trimmed;
        }

        private static bool IsPausedState(string? stateText)
        {
            if (string.IsNullOrWhiteSpace(stateText))
            {
                return false;
            }

            return stateText.Contains("Paused", StringComparison.OrdinalIgnoreCase)
                || stateText.Contains("暂停", StringComparison.Ordinal);
        }

        private static bool ShouldAnimateSpinner(
            bool useIdmProgressBar,
            double progressPercent,
            IReadOnlyList<ColoredSegment>? transferStats,
            SessionStatusInfo? status)
        {
            return useIdmProgressBar
                && transferStats is { Count: > 0 }
                && ClampProgressPercent(progressPercent) < 100.0
                && !IsPausedState(status?.StateText);
        }

        private static ColoredSegment BuildSpinnerSegment(double clampedPercent, string? stateText, int spinnerFrame)
        {
            if (clampedPercent >= 100.0)
            {
                return new ColoredSegment("✓", Fg: UIColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green);
            }

            if (IsPausedState(stateText))
            {
                return new ColoredSegment("‖", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow);
            }

            int idx = ((spinnerFrame % SpinnerFrames.Length) + SpinnerFrames.Length) % SpinnerFrames.Length;
            return new ColoredSegment(SpinnerFrames[idx], Fg: UIColors.Gray, Bold: false, FallbackFg: ConsoleColor.Gray);
        }

        private static int ComputeChartRowCount(int middleHeight, int width)
        {
            if (width < 28 || middleHeight < 5)
            {
                return 0;
            }

            if (middleHeight >= 10)
            {
                return 6; // 1 header + 5 bar rows
            }

            if (middleHeight >= 7)
            {
                return 5; // 1 header + 4 bar rows
            }

            return 3; // Auto-shrink: 1 header + 2 bar rows
        }

        private IReadOnlyList<ColoredSegment> BuildSpeedLimitPromptRow(
            string inputText,
            long currentLimitBps,
            string? errorText,
            int width)
        {
            string curLabel = currentLimitBps > 0
                ? FileHelper.FormatSpeed(currentLimitBps)
                : (_strings.IsZhCn ? "不限速" : "Unlimited");

            var segments = new List<ColoredSegment>(9)
            {
                new(" L ", Fg: UIColors.HtopBlack, Bg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Black, FallbackBg: ConsoleColor.Yellow),
                new($" [{curLabel}] ", Fg: UIColors.Gray, Bold: false, FallbackFg: ConsoleColor.Gray),
                new(_strings.SpeedLimitPromptLabel, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                new(inputText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                new("█", Fg: UIColors.Yellow, Bold: false, FallbackFg: ConsoleColor.Yellow)
            };

            if (!string.IsNullOrWhiteSpace(errorText))
            {
                segments.Add(new ColoredSegment(
                    "  ✗ " + _strings.SpeedLimitInvalidInput(errorText),
                    Fg: UIColors.Red,
                    Bold: true,
                    FallbackFg: ConsoleColor.Red));
            }
            else if (width >= 72)
            {
                string hint = _strings.IsZhCn ? "  [Enter]应用 [Esc]取消" : "  [Enter]Apply [Esc]Cancel";
                segments.Add(new ColoredSegment(hint, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
            }

            return segments;
        }

        private IReadOnlyList<IReadOnlyList<ColoredSegment>> BuildGeekStatusRows(SessionStatusInfo? status, int width)
        {
            if (status == null)
            {
                return BuildStatusRows(null, width);
            }

            Rgb stateColor = ResolveStateColor(status.StateText);
            SchedulerTelemetrySnapshot? sched = status.SchedulerTelemetry;
            DownloadTelemetrySnapshot? dt = status.DownloadTelemetry;

            // --- Status Row 1 ---
            // State Thr(Act) [Adaptive phase/cap] Idle Steals Chunks │ W: min~max/s (+ Slow: #id (rem) when >= 90%)
            var row1Groups = new List<IReadOnlyList<ColoredSegment>>(8)
            {
                new ColoredSegment[]
                {
                    new($"{_strings.StatusState}: ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new(status.StateText, Fg: stateColor, Bold: true, FallbackFg: AnsiWriter.ApproximateConsoleColor(stateColor))
                }
            };

            int configuredWorkers = sched is { ConfiguredWorkers: > 0 } ? sched.ConfiguredWorkers : status.TotalWorkers;
            var thrGroup = new List<ColoredSegment>(4)
            {
                new($"{_strings.StatusThreadsActive}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new(
                    string.Format(CultureInfo.InvariantCulture, "{0}({1}, {2})", status.TotalWorkers, status.ActiveWorkers, configuredWorkers),
                    Fg: UIColors.White,
                    FallbackFg: ConsoleColor.White)
            };

            if (sched != null && sched.AdaptivePhase != AdaptiveScalingPhase.Disabled)
            {
                (string phaseTag, Rgb phaseColor, ConsoleColor phaseFallback) = sched.AdaptivePhase switch
                {
                    AdaptiveScalingPhase.SlowStart => ("SS", UIColors.Yellow, ConsoleColor.Yellow),
                    AdaptiveScalingPhase.Probing => ("Probe", UIColors.HtopCyan, ConsoleColor.Cyan),
                    AdaptiveScalingPhase.Locked => ("Lock", UIColors.BrightGreen, ConsoleColor.Green),
                    AdaptiveScalingPhase.Throttled => ("Throt", UIColors.Orange, ConsoleColor.DarkYellow),
                    _ => ("Auto", UIColors.Gray, ConsoleColor.Gray)
                };
                thrGroup.Add(new ColoredSegment(
                    string.Format(CultureInfo.InvariantCulture, " [{0} {1}/{2}]", phaseTag, sched.EffectiveMaxWorkers, sched.MaxAdaptiveWorkers),
                    Fg: phaseColor,
                    Bold: false,
                    FallbackFg: phaseFallback));
            }

            row1Groups.Add(thrGroup);

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusIdleShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(status.IdleWorkers.ToString(CultureInfo.InvariantCulture), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
            ]);

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusStealsShort}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(
                    status.StealCount.ToString(CultureInfo.InvariantCulture),
                    Fg: status.StealCount > 0 ? UIColors.Yellow : UIColors.Gray,
                    FallbackFg: status.StealCount > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray)
            ]);

            row1Groups.Add(
            [
                new ColoredSegment($"{_strings.StatusChunks}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                new ColoredSegment(
                    string.Format(CultureInfo.InvariantCulture, "{0}/{1}", status.CompletedChunks, status.TotalChunks),
                    Fg: UIColors.BrightGreen,
                    FallbackFg: ConsoleColor.Green)
            ]);

            if (status.SpeedLimitBytesPerSecond > 0)
            {
                row1Groups.Add(
                [
                    new ColoredSegment(
                        _strings.StatusSpeedLimitTag(FileHelper.FormatSpeed(status.SpeedLimitBytesPerSecond)),
                        Fg: UIColors.Yellow,
                        Bold: true,
                        FallbackFg: ConsoleColor.Yellow)
                ]);
            }

            if (sched != null && (sched.FastestWorkerBps > 0.0 || sched.SlowestWorkerBps > 0.0))
            {
                row1Groups.Add(
                [
                    new ColoredSegment("W: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(
                        $"{PerformanceMonitor.FormatCompactRate(sched.SlowestWorkerBps)}~{PerformanceMonitor.FormatCompactRate(sched.FastestWorkerBps)}",
                        Fg: UIColors.White,
                        FallbackFg: ConsoleColor.White)
                ]);
            }

            if (status.ProgressPercent >= 90.0 && sched?.SlowestActiveChunkIndex is int slowChunkIdx)
            {
                string remText = PerformanceMonitor.FormatCompactBytes(Math.Max(0L, sched.SlowestActiveChunkRemainingBytes));
                row1Groups.Add(
                [
                    new ColoredSegment(
                        string.Format(CultureInfo.InvariantCulture, "Slow: #{0} ({1})", slowChunkIdx, remText),
                        Fg: UIColors.Orange,
                        Bold: true,
                        FallbackFg: ConsoleColor.DarkYellow)
                ]);
            }

            // --- Status Row 2 ---
            // Conn: act/tot (Reuse%) RTT: Xms (±Yms) │ IP/CDN Route │ Retry: N (breakdown) │ ChanQ: Q │ HMAC/Integrity │ HTTP │ TLS
            var row2Groups = new List<IReadOnlyList<ColoredSegment>>(10);

            if (dt != null)
            {
                string connText = dt.TotalRequests > 0
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}/{1} ({2:F0}%)",
                        dt.NewConnections,
                        dt.TotalRequests,
                        Math.Clamp(dt.ConnectionReuseRate, 0.0, 100.0))
                    : "0/0";
                row2Groups.Add(
                [
                    new ColoredSegment("Conn: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(connText, Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                ]);

                if (dt.RttMs > 0.0)
                {
                    string rttText = dt.JitterMs > 0.0
                        ? string.Format(CultureInfo.InvariantCulture, "{0:F0}ms (±{1:F0}ms)", dt.RttMs, dt.JitterMs)
                        : string.Format(CultureInfo.InvariantCulture, "{0:F0}ms", dt.RttMs);
                    row2Groups.Add(
                    [
                        new ColoredSegment("RTT: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                        new ColoredSegment(rttText, Fg: dt.RttMs >= 250.0 ? UIColors.Yellow : UIColors.BrightGreen, FallbackFg: dt.RttMs >= 250.0 ? ConsoleColor.Yellow : ConsoleColor.Green)
                    ]);
                }

                string routeSummary = FormatEndpointRoute(dt);
                if (!string.IsNullOrEmpty(routeSummary))
                {
                    row2Groups.Add(
                    [
                        new ColoredSegment(routeSummary, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                    ]);
                }

                // Retry breakdown: gray if 0, yellow/red if >0
                (string retryValue, Rgb retryFg, ConsoleColor retryFallback) = FormatRetrySummary(dt);
                row2Groups.Add(
                [
                    new ColoredSegment("Retry: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(retryValue, Fg: retryFg, Bold: dt.TotalRetryCount > 0, FallbackFg: retryFallback)
                ]);
            }

            if (sched != null)
            {
                row2Groups.Add(
                [
                    new ColoredSegment("ChanQ: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(sched.QueuedChunkCount.ToString(CultureInfo.InvariantCulture), Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                ]);
            }

            if (!string.IsNullOrWhiteSpace(dt?.IntegrityBadge))
            {
                string badge = dt.IntegrityBadge.Trim();
                (Rgb badgeColor, ConsoleColor badgeFallback) = badge.Contains("Mismatch", StringComparison.OrdinalIgnoreCase)
                    ? (UIColors.Red, ConsoleColor.Red)
                    : badge.Contains("Pending", StringComparison.OrdinalIgnoreCase)
                        ? (UIColors.Yellow, ConsoleColor.Yellow)
                        : (UIColors.BrightGreen, ConsoleColor.Green);

                row2Groups.Add(
                [
                    new ColoredSegment(badge, Fg: badgeColor, Bold: false, FallbackFg: badgeFallback)
                ]);
            }

            var row1Sep = new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);
            var row2Sep = new ColoredSegment(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);

            var row3 = new List<ColoredSegment>(12)
            {
                new(" ", Fg: UIColors.White, FallbackFg: ConsoleColor.White)
            };
            row3.AddRange(BuildRightHealthAndHttpSegments(status));

            var rows = new List<IReadOnlyList<ColoredSegment>>(4)
            {
                FitGroupsToSingleRow(row1Groups, width, row1Sep),
                FitGroupsToSingleRow(row2Groups, width, row2Sep),
                row3
            };

            // Row 4: Dedicated Server Physical Location line directly under the health/HTTP/TLS row.
            if (dt != null)
            {
                string unknownLabel = _strings.IsZhCn ? "未知(Unknown)" : "Unknown";
                string locText = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? dt.ServerLocation.Trim()
                    : unknownLabel;
                Rgb locFg = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? UIColors.White
                    : UIColors.Gray;
                ConsoleColor locFallback = !string.IsNullOrWhiteSpace(dt.ServerLocation)
                    ? ConsoleColor.White
                    : ConsoleColor.Gray;
                rows.Add(
                [
                    new ColoredSegment(" ", Fg: UIColors.White, FallbackFg: ConsoleColor.White),
                    new ColoredSegment($"{_strings.StatusLocationLabel}: ", Fg: UIColors.HtopCyan, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(locText, Fg: locFg, FallbackFg: locFallback)
                ]);
            }

            return rows;
        }

        private static List<IReadOnlyList<ColoredSegment>> WrapLogSegments(
            IReadOnlyList<ColoredSegment> segments,
            int maxWidth,
            int maxLinesPerEntry = 3)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>(2);
            if (segments == null || segments.Count == 0 || maxWidth <= 0)
            {
                lines.Add(Array.Empty<ColoredSegment>());
                return lines;
            }

            const string continuationIndent = "  ";
            int indentWidth = TextWidth.Measure(continuationIndent);
            var currentLine = new List<ColoredSegment>(segments.Count);
            int currentWidth = 0;

            void FlushLine()
            {
                lines.Add(currentLine.ToArray());
                currentLine.Clear();
                currentLine.Add(new ColoredSegment(continuationIndent, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                currentWidth = indentWidth;
            }

            for (int s = 0; s < segments.Count; s++)
            {
                ColoredSegment seg = segments[s];
                string text = seg.Text ?? string.Empty;
                if (text.Length == 0)
                {
                    continue;
                }

                int idx = 0;
                while (idx < text.Length)
                {
                    int remainingWidth = maxWidth - currentWidth;
                    if (remainingWidth <= 0)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        remainingWidth = maxWidth - currentWidth;
                    }

                    // Consume as many characters as fit into remainingWidth, preferring a space break when wrapping.
                    int takeWidth = 0;
                    int end = idx;
                    int lastSpaceEnd = -1;

                    while (end < text.Length)
                    {
                        char ch = text[end];
                        if (ch is '\r' or '\n' or '\0')
                        {
                            end++;
                            continue;
                        }

                        int cw = TextWidth.IsWide(ch) ? 2 : 1;
                        if (takeWidth + cw > remainingWidth)
                        {
                            break;
                        }

                        takeWidth += cw;
                        end++;
                        if (ch == ' ')
                        {
                            lastSpaceEnd = end;
                        }
                    }

                    bool wrappedMidSegment = end < text.Length;
                    if (wrappedMidSegment && lastSpaceEnd > idx && lines.Count + 1 < maxLinesPerEntry)
                    {
                        end = lastSpaceEnd;
                    }
                    else if (end == idx)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        continue;
                    }

                    string slice = text[idx..end];
                    if (wrappedMidSegment && lines.Count + 1 >= maxLinesPerEntry)
                    {
                        slice = TextWidth.Ellipsize(slice, remainingWidth);
                        currentLine.Add(seg with { Text = slice });
                        goto DoneWrapping;
                    }

                    currentLine.Add(seg with { Text = slice });
                    currentWidth += TextWidth.Measure(slice);
                    idx = end;

                    if (wrappedMidSegment)
                    {
                        if (lines.Count + 1 >= maxLinesPerEntry)
                        {
                            goto DoneWrapping;
                        }

                        FlushLine();
                        while (idx < text.Length && text[idx] == ' ')
                        {
                            idx++;
                        }
                    }
                }
            }

        DoneWrapping:
            if (currentLine.Count > 0)
            {
                lines.Add(currentLine.ToArray());
            }

            return lines;
        }

        private static string FormatEndpointRoute(DownloadTelemetrySnapshot dt)
        {
            string route = string.IsNullOrWhiteSpace(dt.RouteLabel) ? "Direct" : dt.RouteLabel.Trim();
            bool hasIp = !string.IsNullOrWhiteSpace(dt.RemoteIp);
            bool hasCdn = !string.IsNullOrWhiteSpace(dt.ServerOrCdnHint);

            if (hasIp && hasCdn)
            {
                return $"{dt.RemoteIp} ({dt.ServerOrCdnHint}) {route}";
            }

            if (hasIp)
            {
                return $"{dt.RemoteIp} {route}";
            }

            if (hasCdn)
            {
                return $"{dt.ServerOrCdnHint} {route}";
            }

            return route;
        }

        private static (string Text, Rgb Fg, ConsoleColor Fallback) FormatRetrySummary(DownloadTelemetrySnapshot dt)
        {
            if (dt.TotalRetryCount <= 0)
            {
                return ("0", UIColors.Gray, ConsoleColor.Gray);
            }

            var parts = new List<string>(5);
            if (dt.Retry429Count > 0) parts.Add($"429:{dt.Retry429Count}");
            if (dt.Retry503Count > 0) parts.Add($"503:{dt.Retry503Count}");
            if (dt.RetryTimeoutCount > 0) parts.Add($"TO:{dt.RetryTimeoutCount}");
            if (dt.RetryResetCount > 0) parts.Add($"RST:{dt.RetryResetCount}");
            if (dt.RetryOtherCount > 0) parts.Add($"Oth:{dt.RetryOtherCount}");

            string text = parts.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} ({1})", dt.TotalRetryCount, string.Join(' ', parts))
                : dt.TotalRetryCount.ToString(CultureInfo.InvariantCulture);

            bool isSevere = dt.Retry429Count > 0 || dt.Retry503Count > 0 || dt.TotalRetryCount >= 5;
            return isSevere
                ? (text, UIColors.Red, ConsoleColor.Red)
                : (text, UIColors.Yellow, ConsoleColor.Yellow);
        }

        private static IReadOnlyList<ColoredSegment> FitGroupsToSingleRow(
            IReadOnlyList<IReadOnlyList<ColoredSegment>> groups,
            int width,
            ColoredSegment separator)
        {
            var row = new List<ColoredSegment>(24);
            int currentWidth = 0;
            int sepWidth = TextWidth.Measure(separator.Text);

            for (int i = 0; i < groups.Count; i++)
            {
                IReadOnlyList<ColoredSegment> group = groups[i];
                int groupWidth = MeasureSegments(group);
                int needed = currentWidth > 0 ? sepWidth + groupWidth : groupWidth;

                if (currentWidth > 0 && currentWidth + needed > width)
                {
                    break;
                }

                if (currentWidth > 0)
                {
                    row.Add(separator);
                    currentWidth += sepWidth;
                }

                for (int s = 0; s < group.Count; s++)
                {
                    row.Add(group[s]);
                }

                currentWidth += groupWidth;
            }

            return row;
        }

        private static IReadOnlyList<ColoredSegment> BuildTransferStatsWithPercentSegments(
            double progressPercent,
            IReadOnlyList<ColoredSegment> transferStats,
            string? stateText,
            int spinnerFrame)
        {
            double clamped = ClampProgressPercent(progressPercent);
            string pctText = string.Format(CultureInfo.InvariantCulture, " {0:F1}%", clamped);
            var segments = new List<ColoredSegment>(transferStats.Count + 3)
            {
                BuildSpinnerSegment(clamped, stateText, spinnerFrame),
                new(pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                new(" │ ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            };

            for (int i = 0; i < transferStats.Count; i++)
            {
                segments.Add(transferStats[i]);
            }

            return segments;
        }

        private static double ClampProgressPercent(double progressPercent)
        {
            return double.IsNaN(progressPercent) || double.IsInfinity(progressPercent)
                ? 0.0
                : Math.Clamp(progressPercent, 0.0, 100.0);
        }

        private static IReadOnlyList<ColoredSegment> BuildIdmProgressBarSegments(
            double progressPercent,
            byte[]? workerBuckets,
            int width,
            bool includePercent = false)
        {
            double clamped = ClampProgressPercent(progressPercent);

            string? pctText = includePercent
                ? string.Format(CultureInfo.InvariantCulture, "{0,5:F1}%", clamped)
                : null;
            int pctSuffixWidth = pctText != null ? TextWidth.Measure(pctText) + 1 : 0; // ' ' + pctText
            int barCols = Math.Max(4, width - pctSuffixWidth - 2); // '[' + bar + ']' (+ optional ' ' + pctText)

            var segments = new List<ColoredSegment>(16)
            {
                new("[", Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)
            };

            if (workerBuckets is { Length: > 0 })
            {
                int bucketLen = workerBuckets.Length;
                byte currentBucket = 255;
                int runLength = 0;

                for (int i = 0; i < barCols; i++)
                {
                    int idx = (int)((long)i * bucketLen / barCols);
                    if (idx >= bucketLen)
                    {
                        idx = bucketLen - 1;
                    }

                    byte b = workerBuckets[idx];
                    byte normalized = b == 1 ? (byte)1 : b == 2 ? (byte)2 : (byte)0;
                    if (normalized == currentBucket)
                    {
                        runLength++;
                    }
                    else
                    {
                        if (runLength > 0)
                        {
                            segments.Add(CreateIdmRunSegment(currentBucket, runLength));
                        }

                        currentBucket = normalized;
                        runLength = 1;
                    }
                }

                if (runLength > 0)
                {
                    segments.Add(CreateIdmRunSegment(currentBucket, runLength));
                }
            }
            else
            {
                int filledCols = Math.Clamp((int)Math.Round(clamped / 100.0 * barCols), 0, barCols);
                int emptyCols = Math.Max(0, barCols - filledCols);

                if (filledCols > 0)
                {
                    segments.Add(new ColoredSegment(
                        new string('█', filledCols),
                        Fg: UIColors.BrightGreen,
                        FallbackFg: ConsoleColor.Green));
                }

                if (emptyCols > 0)
                {
                    segments.Add(new ColoredSegment(
                        new string('░', emptyCols),
                        Fg: UIColors.DarkGray,
                        FallbackFg: ConsoleColor.DarkGray));
                }
            }

            segments.Add(new ColoredSegment("]", Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White));
            if (pctText != null)
            {
                segments.Add(new ColoredSegment(" " + pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White));
            }

            return segments;
        }

        private static ColoredSegment CreateIdmRunSegment(byte bucketState, int count)
        {
            return bucketState switch
            {
                1 => new ColoredSegment(new string('█', count), Fg: IdmDarkGreen, FallbackFg: ConsoleColor.DarkGreen),
                2 => new ColoredSegment(new string('█', count), Fg: IdmLightGreen, FallbackFg: ConsoleColor.Green),
                _ => new ColoredSegment(new string('░', count), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            };
        }

        internal static string FormatHttpStatus(int statusCode)
        {
            string? reason = statusCode switch
            {
                200 => "OK",
                206 => "Partial Content",
                301 => "Moved Permanently",
                302 => "Found",
                304 => "Not Modified",
                307 => "Temporary Redirect",
                308 => "Permanent Redirect",
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                404 => "Not Found",
                405 => "Method Not Allowed",
                408 => "Request Timeout",
                412 => "Precondition Failed",
                416 => "Range Not Satisfiable",
                421 => "Misdirected Request",
                425 => "Too Early",
                429 => "Too Many Requests",
                499 => "Client Closed Request",
                500 => "Internal Server Error",
                502 => "Bad Gateway",
                503 => "Service Unavailable",
                504 => "Gateway Timeout",
                520 => "Web Server Error",
                521 => "Web Server Down",
                522 => "Connection Timed Out",
                523 => "Origin Unreachable",
                524 => "Timeout Occurred",
                530 => "Origin DNS Error",
                _ => Enum.IsDefined(typeof(HttpStatusCode), statusCode)
                    ? SplitPascalCase(((HttpStatusCode)statusCode).ToString())
                    : null
            };

            return string.IsNullOrEmpty(reason)
                ? string.Format(CultureInfo.InvariantCulture, "HTTP {0}", statusCode)
                : string.Format(CultureInfo.InvariantCulture, "HTTP {0} {1}", statusCode, reason);
        }

        private static string SplitPascalCase(string enumName)
        {
            if (string.IsNullOrEmpty(enumName))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(enumName.Length + 6);
            for (int i = 0; i < enumName.Length; i++)
            {
                char c = enumName[i];
                if (i > 0 && char.IsUpper(c) &&
                    (char.IsLower(enumName[i - 1]) || (i + 1 < enumName.Length && char.IsLower(enumName[i + 1]))))
                {
                    sb.Append(' ');
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        internal static (Rgb Fg, ConsoleColor Fallback) ResolveHttpStatusColor(int statusCode)
        {
            if (statusCode >= 200 && statusCode <= 299)
            {
                return (UIColors.Green, ConsoleColor.Green);
            }

            if (statusCode >= 300 && statusCode <= 399)
            {
                return (UIColors.Cyan, ConsoleColor.Cyan);
            }

            if (IsRetryableHttpStatus(statusCode))
            {
                return (UIColors.Orange, ConsoleColor.DarkYellow);
            }

            return (UIColors.Red, ConsoleColor.Red);
        }

        private static bool IsRetryableHttpStatus(int code)
        {
            return code is 408 or 421 or 425 or 429 or 499
                or 500 or 502 or 503 or 504 or 530
                || (code >= 520 && code <= 524);
        }

        private static Rgb ResolveStateColor(string stateText)
        {
            if (string.IsNullOrWhiteSpace(stateText))
            {
                return UIColors.Gray;
            }

            if (stateText.Contains("下载中", StringComparison.Ordinal) ||
                stateText.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.BrightGreen;
            }

            if (stateText.Contains("暂停", StringComparison.Ordinal) ||
                stateText.Contains("Paus", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Yellow;
            }

            if (stateText.Contains("完成", StringComparison.Ordinal) ||
                stateText.Contains("Completed", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Green;
            }

            if (stateText.Contains("失败", StringComparison.Ordinal) ||
                stateText.Contains("取消", StringComparison.Ordinal) ||
                stateText.Contains("Fail", StringComparison.OrdinalIgnoreCase) ||
                stateText.Contains("Cancel", StringComparison.OrdinalIgnoreCase))
            {
                return UIColors.Red;
            }

            return UIColors.Cyan;
        }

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
