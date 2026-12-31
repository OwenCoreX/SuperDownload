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
    /// differential row rendering (&lt;= 10 fps), clickable wrapped action bar, and modal full-log viewer.
    /// 全帧自绘 htop 风格实时下载会话屏幕，具备严格不重叠分区、差量行渲染（&lt;=10fps）、可点击折行功能栏与模态完整日志查看器。
    /// </summary>
    public sealed partial class DownloadSessionScreen : ILogSink, IDisposable
    {
        private const int MaxLogEntries = 2000;
        private const int RepaintIntervalMs = 100; // <= 10 fps
        private const int SpinnerIntervalMs = 250; // 4 fps subtle spinner
        private static readonly Rgb IdmDarkGreen = new(21, 128, 61);
        private static readonly Rgb IdmLightGreen = new(74, 222, 128);
        private static readonly string[] SpinnerFrames = ["-", "\\", "|", "/"];

        private readonly ConsoleStrings _strings;
        private readonly bool _isRedirected;
        private readonly bool _enableTaskbarProgress;
        private readonly bool _enableTerminalTitle;
        private readonly SpeedChartRenderer _speedChart = new();

        private readonly object _dataLock = new();
        private readonly object _lifecycleLock = new();
        private readonly object _renderLock = new();
        private IDisposable? _altScreen;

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
        private bool _detailTelemetryMode;
        private TaskbarProgressState _taskbarState = TaskbarProgressState.None;
        private double _taskbarPercent;
        private string? _terminalTitle;

        // Inline speed limit prompt state (rendered on the bottom action bar without clearing the screen).
        private bool _speedLimitPromptActive;
        private string _speedLimitInput = string.Empty;
        private long _speedLimitCurrentBps;
        private string? _speedLimitError;
        private long _speedLimitErrorExpiresTick;
        private Action<long>? _onSpeedLimitApply;

        private IReadOnlyList<HtopHitbox> _actionHitboxes = Array.Empty<HtopHitbox>();
        private int _actionBarStartRow = -1;
        private string? _hoveredActionId;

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
            string telemetryMode = "detail",
            bool enableTaskbarProgress = true,
            bool enableTerminalTitle = true)
        {
            _strings = strings ?? throw new ArgumentNullException(nameof(strings));
            string normalizedTelemetry = Configuration.ConsoleAppSettings.NormalizeTelemetryMode(telemetryMode);
            _detailTelemetryMode = !string.Equals(normalizedTelemetry, "simple", StringComparison.OrdinalIgnoreCase);
            _isRedirected = Console.IsOutputRedirected;
            _enableTaskbarProgress = enableTaskbarProgress;
            _enableTerminalTitle = enableTerminalTitle;

            _actions =
            [
                new HtopItem("P", _strings.ActionPauseLabel, "pause"),
                new HtopItem("C", _strings.ActionCancelLabel, "cancel"),
                new HtopItem("E", _strings.ActionExpandLog, "expand")
            ];
        }

        public bool IsDetailTelemetryMode
        {
            get
            {
                lock (_dataLock)
                {
                    return _detailTelemetryMode;
                }
            }
        }

        public bool ToggleTelemetryMode()
        {
            bool next;
            lock (_dataLock)
            {
                _detailTelemetryMode = !_detailTelemetryMode;
                next = _detailTelemetryMode;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }

            return next;
        }

        public void SetTelemetryMode(string? mode)
        {
            string normalized = Configuration.ConsoleAppSettings.NormalizeTelemetryMode(mode);
            bool next = !string.Equals(normalized, "simple", StringComparison.OrdinalIgnoreCase);
            lock (_dataLock)
            {
                _detailTelemetryMode = next;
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

                _altScreen = AnsiWriter.EnterAlternateScreen();
                try { Console.CursorVisible = false; } catch { }
                AnsiWriter.ClearViewport();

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
                _input.MouseMoved += OnMouseMoved;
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
                inputToDispose.MouseMoved -= OnMouseMoved;
                inputToDispose.Resized -= OnResized;
            }

            try { ctsToDispose?.Cancel(); } catch { }
            try { viewerTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
            try { renderTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
            try { inputToDispose?.Dispose(); } catch { }
            try { ctsToDispose?.Dispose(); } catch { }

            if (_enableTaskbarProgress)
            {
                lock (_renderLock)
                {
                    TerminalTaskbarProgress.Clear();
                }
            }

            if (!_isRedirected)
            {
                bool wasAltScreen = AnsiWriter.IsInAlternateScreen;
                try { _altScreen?.Dispose(); } catch { }
                _altScreen = null;

                if (!wasAltScreen)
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
                }
                else
                {
                    try { Console.ResetColor(); } catch { }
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

        /// <summary>
        /// Sets the OS taskbar progress (OSC 9;4). Emitted from the render thread to avoid interleaving with frames.
        /// 设置系统任务栏进度（OSC 9;4），由渲染线程统一输出以避免与画面交错。
        /// </summary>
        public void SetTaskbarProgress(TaskbarProgressState state, double percent)
        {
            if (!_enableTaskbarProgress)
            {
                return;
            }

            lock (_dataLock)
            {
                _taskbarState = state;
                _taskbarPercent = percent;
            }

            if (!_isRedirected)
            {
                MarkDirty();
            }
        }

        /// <summary>
        /// Sets the terminal tab / window title (OSC 0). Emitted from the render thread to avoid interleaving with frames.
        /// 设置终端标签页 / 窗口标题（OSC 0），由渲染线程统一输出以避免与画面交错。
        /// </summary>
        public void SetTerminalTitle(string title)
        {
            if (!_enableTerminalTitle || string.IsNullOrWhiteSpace(title))
            {
                return;
            }

            lock (_dataLock)
            {
                _terminalTitle = title;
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

                if (_enableTaskbarProgress)
                {
                    TaskbarProgressState tbState;
                    double tbPercent;
                    lock (_dataLock)
                    {
                        tbState = _taskbarState;
                        tbPercent = _taskbarPercent;
                    }

                    TerminalTaskbarProgress.Update(tbState, tbPercent);
                }

                if (_enableTerminalTitle)
                {
                    string? termTitle;
                    lock (_dataLock)
                    {
                        termTitle = _terminalTitle;
                    }

                    if (!string.IsNullOrEmpty(termTitle))
                    {
                        TerminalTitle.Set(termTitle);
                    }
                }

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
                    AnsiWriter.ClearViewport();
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
                bool detailMode;
                bool promptActive;
                string promptInput;
                long promptCurrentLimit;
                string? promptError;
                string? hoveredActionId;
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
                    detailMode = _detailTelemetryMode;
                    promptActive = _speedLimitPromptActive;
                    promptInput = _speedLimitInput;
                    promptCurrentLimit = _speedLimitCurrentBps;
                    promptError = _speedLimitError;
                    hoveredActionId = _hoveredActionId;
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
                    actionRows = HtopBar.Layout(actions, safeBottomWidth, out hitboxes, hoveredActionId: hoveredActionId);
                }

                int actionRowCount = Math.Max(1, actionRows.Count);

                IReadOnlyList<IReadOnlyList<ColoredSegment>> statusRows = detailMode
                    ? BuildDetailStatusRows(status, width)
                    : BuildStatusRows(status, width);
                int statusRowCount = Math.Max(1, statusRows.Count);

                IReadOnlyList<IReadOnlyList<ColoredSegment>> perfRows;
                if (detailMode)
                {
                    (_, double avgBps, double peakBps, _) = _speedChart.GetStats();
                    string sparkline = _speedChart.RenderSparkline(width >= 110 ? 12 : 8);
                    double? diskIoLatMs = status?.DownloadTelemetry is { DiskWriteLatencyMs: > 0.0 } dt
                        ? dt.DiskWriteLatencyMs
                        : null;
                    perfRows = PerformanceMonitor.RenderDetail(
                        perfSnapshot,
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
                        width,
                        _strings);
                }

                int perfRowCount = Math.Max(1, perfRows.Count);

                bool showTransferStatsRow = useIdmProgressBar && idmTransferStats is { Count: > 0 };
                int progressRowCount = showTransferStatsRow ? 2 : 1;
                int footerTotalWithoutProgSep = actionRowCount + statusRowCount + perfRowCount + progressRowCount;

                // Shrink footer gracefully only when terminal height is too short to fit all wrapped rows.
                int maxFooterRows = Math.Max(1, height - logStartRow - 1);
                while (footerTotalWithoutProgSep > maxFooterRows && statusRowCount > 1)
                {
                    statusRowCount--;
                    footerTotalWithoutProgSep--;
                }

                while (footerTotalWithoutProgSep > maxFooterRows && perfRowCount > 1)
                {
                    perfRowCount--;
                    footerTotalWithoutProgSep--;
                }

                while (footerTotalWithoutProgSep > maxFooterRows && actionRowCount > 1)
                {
                    actionRowCount--;
                    footerTotalWithoutProgSep--;
                }

                if (footerTotalWithoutProgSep > maxFooterRows && showTransferStatsRow)
                {
                    showTransferStatsRow = false;
                    progressRowCount = 1;
                    footerTotalWithoutProgSep--;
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
                    WriteDiffRow(row, segs, width, padRight: true, padBg: null, ellipsize: true);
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

    }
}
