using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;

namespace SuperDownload.Core.Engine;

/// <summary>
/// Core download engine driven by DownloadTask, orchestrating task lifecycle, lock-free disk IO, resumable checkpoints, pause/resume/cancel, and metrics reporting.
/// 核心下载引擎：以 DownloadTask 为数据模板驱动，编排任务生命周期、无锁落盘、断点续传、暂停/继续/取消与指标上报。
/// </summary>
public sealed class DownloadEngine : IDisposable
{
    private enum StopIntent
    {
        None = 0,
        Pause = 1,
        Cancel = 2,
        StallTimeout = 3
    }

    private readonly WorkerPoolScheduler _scheduler;
    private readonly ILogger<DownloadEngine> _logger;
    private readonly DownloadOption _option;
    private readonly DownloadDiagnostics _diagnostics;

    private CancellationTokenSource? _cts;
    private PeriodicTimer? _metricsTimer;
    private SafeFileHandle? _fileHandle;
    private TaskCompletionSource? _runCompletedTcs;
    private Stopwatch? _sessionTransferStopwatch;
    private string? _lastMetricsTaskId;
    private int _stopIntent;
    private int _htmlWarningReportedForTask;
    private DownloadException? _stallTimeoutException;
    private bool _deletePartialFilesOnCancel = true;
    private bool _isDisposed;

    /// <summary>
    /// Current download task data model bound to this engine.
    /// 当前引擎绑定的下载任务数据模型 (Data-Driven Model)。
    /// </summary>
    public DownloadTask? CurrentTask { get; private set; }

    /// <summary>
    /// State machine transition event for ViewModel / UI / CLI subscribers.
    /// 状态机变更事件（供 ViewModel / UI / CLI 监听）。
    /// </summary>
    public event EventHandler<DownloadStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Periodic progress and speed update event aggregated by the backend to avoid UI flooding.
    /// 周期性进度与网速更新事件（由后端定期聚合上报，防止刷屏卡顿）。
    /// </summary>
    public event EventHandler<DownloadReport>? ProgressChanged;

    /// <summary>
    /// Work-stealing event forwarded from the scheduler for UI / CLI logging.
    /// 工作窃取事件转发（供 UI / CLI 记录窃取日志）。
    /// </summary>
    public event EventHandler<WorkStealEventArgs>? WorkStolen
    {
        add => _scheduler.WorkStolen += value;
        remove => _scheduler.WorkStolen -= value;
    }

    /// <summary>
    /// Hedged request win event forwarded from the scheduler for UI / CLI logging.
    /// 对冲备份竞速获胜事件转发（供 UI / CLI 记录对冲日志）。
    /// </summary>
    public event EventHandler<HedgedRequestEventArgs>? HedgedRequestWon
    {
        add => _scheduler.HedgedRequestWon += value;
        remove => _scheduler.HedgedRequestWon -= value;
    }

    public int TotalWorkers => _scheduler.TotalWorkers;
    public int ActiveWorkers => _scheduler.ActiveWorkers;

    /// <summary>
    /// Returns an immutable snapshot of network, retry, disk latency, and integrity telemetry.
    /// 返回网络、重试分类、磁盘写延迟与完整性校验遥测的不可变快照。
    /// </summary>
    public DownloadTelemetrySnapshot GetTelemetrySnapshot() => _diagnostics.GetTelemetrySnapshot();

    /// <summary>
    /// Returns an immutable snapshot of scheduler queue, buffer, worker throughput extremes, and adaptive scaling state.
    /// 返回调度器队列、缓冲区、Worker 极值速率与自适应扩容状态的不可变快照。
    /// </summary>
    public SchedulerTelemetrySnapshot GetSchedulerTelemetrySnapshot() => _scheduler.GetSchedulerTelemetrySnapshot();

    /// <summary>
    /// Returns a snapshot of per-worker download and work-stealing statistics for the current/last task.
    /// 返回当前或最近一次任务中所有 Worker 的下载与工作窃取统计快照。
    /// </summary>
    public IReadOnlyList<WorkerStatistics> GetWorkerStatistics()
    {
        long totalBytes = CurrentTask?.DownloadBytes > 0
            ? CurrentTask.DownloadBytes
            : (CurrentTask?.ContentLength ?? 0);
        return _scheduler.GetWorkerStatisticsSnapshot(totalBytes);
    }

    public DownloadEngine(
        WorkerPoolScheduler scheduler,
        ILogger<DownloadEngine>? logger = null,
        DownloadOption? option = null,
        DownloadDiagnostics? diagnostics = null)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _logger = logger ?? NullLogger<DownloadEngine>.Instance;
        _option = option ?? new DownloadOption();
        _diagnostics = diagnostics ?? new DownloadDiagnostics();
    }

    /// <summary>
    /// Starts or resumes the specified DownloadTask using *.superdownload.downloading and *.superdownload.downloading.json checkpoints.
    /// 启动或恢复指定的 DownloadTask，下载期间写入 *.superdownload.downloading 并维护 *.superdownload.downloading.json 断点文件。
    /// </summary>
    public async Task StartAsync(
        DownloadTask task,
        IProgress<DownloadReport>? progress = null,
        CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadEngine));

        // Prevent duplicate starts.
        // 避免重复启动。
        if (task.State == DownloadState.Downloading || task.State == DownloadState.Preparing)
        {
            return;
        }

        CurrentTask = task;
        Interlocked.Exchange(ref _stopIntent, (int)StopIntent.None);
        Volatile.Write(ref _stallTimeoutException, null);
        _deletePartialFilesOnCancel = true;

        // Only reset worker metrics when switching to a brand-new task (preserve metrics when resuming the same task in-session).
        // 仅在切换到新任务时重置 Worker 统计（同一会话内暂停后恢复时保留已累计指标）。
        if (!string.Equals(_lastMetricsTaskId, task.Id, StringComparison.Ordinal))
        {
            _scheduler.ResetWorkerMetrics();
            _diagnostics.Reset();
            Interlocked.Exchange(ref _htmlWarningReportedForTask, 0);
            ApplyInitialIntegrityBadge(task);
            if (!string.IsNullOrWhiteSpace(task.ServerLocation))
            {
                _diagnostics.ObserveServerLocation(task.ServerLocation);
            }
            _lastMetricsTaskId = task.Id;
        }

        if (task.IsHtmlContentDetected || HtmlContentDetector.IsHtmlMimeType(task.MimeType))
        {
            string mimeLabel = string.IsNullOrWhiteSpace(task.MimeType) ? "text/html" : task.MimeType;
            ReportHtmlContentWarningOnce(
                task,
                $"Server returned HTML Content-Type ({mimeLabel}); downloaded file may be an anti-crawl verification, login, or error page.");
        }

        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _cts.Token;
        var runCompletedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runCompletedTcs = runCompletedTcs;

        TransitionTo(DownloadState.Preparing);

        // Initialize the task-specific speed tracker (TaskSpeedTracker).
        // 初始化当前任务专属的速度追踪器 (TaskSpeedTracker)。
        task.SpeedTracker.Start(task.DownloadBytes);

        Task? progressLoopTask = null;
        var sessionStopwatch = new Stopwatch();
        _sessionTransferStopwatch = sessionStopwatch;
        long baseElapsedMs = task.AccumulatedElapsedMilliseconds;
        bool completedSuccessfully = false;
        bool cancelledByUser = false;
        bool pausedByUser = false;

        try
        {
            // 1. Preflight check: directory write permission and sufficient disk space.
            // 1. 前置环境检查：校验目标目录写入权限与磁盘剩余可用空间。
            string destinationDir = Path.GetDirectoryName(Path.GetFullPath(task.DestinationPath))
                ?? AppContext.BaseDirectory;
            FileHelper.VerifyDirectoryWritePermission(destinationDir);

            string tempFilePath = task.TemporaryFilePath;
            long existingTempLength = File.Exists(tempFilePath) ? new FileInfo(tempFilePath).Length : 0L;
            if (task.TotalBytes > 0)
            {
                FileHelper.VerifySufficientDiskSpace(tempFilePath, task.TotalBytes, existingTempLength);
            }

            // 2. Open asynchronous lock-free file handle on *.superdownload.downloading (Zero-Lock RandomAccess IO).
            // 2. 在 *.superdownload.downloading 临时文件上打开底层异步无锁写盘句柄。
            try
            {
                _fileHandle = File.OpenHandle(
                    tempFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.ReadWrite,
                    FileOptions.Asynchronous);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new PermissionDeniedException(
                    $"Cannot open temporary download file '{tempFilePath}' for writing: {ex.Message}",
                    ex);
            }

            // 3. Pre-allocate disk space when enabled and not already allocated.
            // 3. 若启用磁盘预分配且当前文件尚未分配到目标大小，则执行预分配，避免产生碎片。
            if (_option.EnablePreAllocation && task.TotalBytes > 0 && existingTempLength < task.TotalBytes)
            {
                RandomAccess.SetLength(_fileHandle, task.TotalBytes);
            }

            bool canUseChunkedDownload = task.SupportsRange &&
                                         task.ContentLength is > 0 &&
                                         task.Chunks is { Count: > 0 };

            task.UsedMultiThread = canUseChunkedDownload;

            // Reset any previously interrupted chunks to Pending (preserving DownloadedBytes) for clean resume.
            // 将未完成分块状态重置为 Pending（保留已下载字节），确保断点恢复调度干净一致。
            if (canUseChunkedDownload && task.Chunks != null)
            {
                foreach (var chunk in task.GetChunksSnapshot())
                {
                    chunk.ResetToPendingIfIncomplete();
                }

                TrySaveCheckpoint(task, baseElapsedMs);
            }

            // 4. Start periodic metrics sampling, 0 B/s stall watchdog (ReadIdleTimeout), & checkpoint persistence loop (every 500ms).
            // 4. 启动周期性指标采样、0 B/s 假死超时看门狗（ReadIdleTimeout）与断点定时落盘循环（每 500ms 触发一次）。
            sessionStopwatch.Start();
            progressLoopTask = StartProgressReportingLoopAsync(task, progress, sessionStopwatch, baseElapsedMs, _cts, ct);

            TransitionTo(DownloadState.Downloading);

            if (canUseChunkedDownload)
            {
                _logger.LogInformation(
                    "Starting chunked download for task {TaskId} ({FileName}, {ChunkCount} chunks, Resumed={IsResumed}).",
                    task.Id,
                    task.FileName,
                    task.Chunks?.Count ?? 0,
                    task.IsResumedTask);

                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var job = new DownloadJobTracker(task, _fileHandle, jobCts);
                _scheduler.RegisterJob(job);

                bool fallbackToSingleStream = false;
                try
                {
                    await EnqueueChunksAsync(task, _fileHandle, job, jobCts.Token).ConfigureAwait(false);

                    // Wait for all initial and dynamically stolen chunks to finish.
                    // 等待所有初始分块与动态窃取分块全部完成。
                    await job.CompletionTask.ConfigureAwait(false);
                }
                catch (RangeNotSupportedException ex)
                {
                    _diagnostics.Report(
                        DiagnosticSeverity.Warning,
                        DiagnosticKind.SingleStreamFallback,
                        ex.Message,
                        ex,
                        ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : null);
                    _logger.LogWarning(
                        ex,
                        "Chunked download aborted for task {TaskId} because server ignored Range (HTTP {StatusCode}); falling back to single-stream download.",
                        task.Id,
                        ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : 200);
                    fallbackToSingleStream = true;
                }
                finally
                {
                    _scheduler.UnregisterJob(job);
                }

                if (fallbackToSingleStream)
                {
                    task.UsedMultiThread = false;
                    task.ClearChunks();
                    DownloadCheckpointManager.DeleteCheckpointFiles(task, deleteTemporaryDataFile: false);
                    _scheduler.ResetWorkerMetrics();
                    await _scheduler.DownloadSingleStreamAsync(task, _fileHandle, ct).ConfigureAwait(false);
                }
            }
            else
            {
                task.UsedMultiThread = false;
                _logger.LogInformation(
                    "Starting single-stream download for task {TaskId} ({FileName}).",
                    task.Id,
                    task.FileName);

                await _scheduler.DownloadSingleStreamAsync(task, _fileHandle, ct).ConfigureAwait(false);
            }

            sessionStopwatch.Stop();
            task.AccumulatedElapsedMilliseconds = baseElapsedMs + sessionStopwatch.ElapsedMilliseconds;

            if (_option.FlushToDiskWhenCompleted && _fileHandle != null && !_fileHandle.IsClosed)
            {
                RandomAccess.FlushToDisk(_fileHandle);
            }

            completedSuccessfully = true;
        }
        catch (OperationCanceledException)
        {
            sessionStopwatch.Stop();
            task.AccumulatedElapsedMilliseconds = baseElapsedMs + sessionStopwatch.ElapsedMilliseconds;

            StopIntent intent = (StopIntent)Volatile.Read(ref _stopIntent);
            if (intent == StopIntent.StallTimeout)
            {
                DownloadException stallEx = Volatile.Read(ref _stallTimeoutException)
                    ?? new DownloadException(
                        DownloadErrorCategory.NetworkTransient,
                        $"Download stalled at 0 Byte/s for over {_option.ReadIdleTimeout.TotalSeconds:F0}s (ReadIdleTimeout exceeded).",
                        isRetryable: false);

                task.ErrorMessage = stallEx.Message;
                if (task.UsedMultiThread && task.DownloadBytes > 0)
                {
                    TrySaveCheckpoint(task, task.AccumulatedElapsedMilliseconds);
                }

                _diagnostics.Report(
                    DiagnosticSeverity.Error,
                    DiagnosticKind.StallTimeout,
                    stallEx.Message,
                    stallEx);
                _logger.LogError(stallEx, "Download task {TaskId} failed due to zero-speed stall timeout.", task.Id);
                TransitionTo(DownloadState.Failed, stallEx.Message);
                throw stallEx;
            }

            if (intent == StopIntent.Cancel)
            {
                cancelledByUser = true;
            }
            else
            {
                pausedByUser = true;
            }
        }
        catch (Exception ex)
        {
            sessionStopwatch.Stop();
            task.AccumulatedElapsedMilliseconds = baseElapsedMs + sessionStopwatch.ElapsedMilliseconds;
            task.ErrorMessage = ex.Message;

            // Preserve resumable checkpoint on unexpected transient failure when chunked progress exists.
            // 发生非预期故障时，若已有分块进度则保存断点以便后续恢复。
            if (task.UsedMultiThread && task.DownloadBytes > 0)
            {
                TrySaveCheckpoint(task, task.AccumulatedElapsedMilliseconds);
            }

            _diagnostics.Report(
                DiagnosticSeverity.Error,
                ClassifyEngineFailureKind(ex),
                ex.Message,
                ex,
                ex is DownloadException dex && dex.StatusCode.HasValue
                    ? (int)dex.StatusCode.Value
                    : (ex is HttpRequestException hre && hre.StatusCode.HasValue ? (int)hre.StatusCode.Value : null));
            _logger.LogError(ex, "Download task {TaskId} failed.", task.Id);
            TransitionTo(DownloadState.Failed, ex.Message);
            throw;
        }
        finally
        {
            sessionStopwatch.Stop();
            _sessionTransferStopwatch = null;

            StopProgressReporting();
            if (progressLoopTask != null)
            {
                await progressLoopTask.ConfigureAwait(false);
            }

            if (pausedByUser && _option.FlushToDiskWhenCompleted && _fileHandle != null && !_fileHandle.IsClosed)
            {
                try
                {
                    RandomAccess.FlushToDisk(_fileHandle);
                }
                catch
                {
                    // Ignore flush failure on pause shutdown.
                    // 暂停关闭阶段忽略刷盘非致命异常。
                }
            }

            _fileHandle?.Dispose();
            _fileHandle = null;
            task.SpeedTracker.Reset();

            if (completedSuccessfully)
            {
                // Atomically promote *.superdownload.downloading -> final file and remove *.superdownload.downloading.json.
                // 原子将 *.superdownload.downloading 重命名为最终文件，并清理 *.superdownload.downloading.json。
                if (File.Exists(task.TemporaryFilePath))
                {
                    File.Move(task.TemporaryFilePath, task.DestinationPath, overwrite: true);
                }

                DownloadCheckpointManager.DeleteCheckpointFiles(task, deleteTemporaryDataFile: false);

                if (!task.IsHtmlContentDetected && HtmlContentDetector.IsHtmlFile(task.DestinationPath))
                {
                    string mimeLabel = string.IsNullOrWhiteSpace(task.MimeType) ? "unknown" : task.MimeType;
                    ReportHtmlContentWarningOnce(
                        task,
                        $"Downloaded file content appears to be an HTML webpage (Content-Type: {mimeLabel}); possible anti-crawl verification, login, or error page.");
                }

                EmitProgressSnapshot(task, progress);
                TransitionTo(DownloadState.Completed);
            }
            else if (cancelledByUser)
            {
                DownloadCheckpointManager.DeleteCheckpointFiles(task, deleteTemporaryDataFile: _deletePartialFilesOnCancel);
                TransitionTo(DownloadState.Cancelled);
            }
            else if (pausedByUser)
            {
                if (task.UsedMultiThread && task.Chunks is { Count: > 0 })
                {
                    TrySaveCheckpoint(task, task.AccumulatedElapsedMilliseconds);
                }

                TransitionTo(DownloadState.Paused);
            }

            runCompletedTcs.TrySetResult();
            _runCompletedTcs = null;
        }
    }

    /// <summary>
    /// Gracefully pauses the current download task, flushes data, saves the *.superdownload.downloading.json checkpoint, and waits for workers to settle.
    /// 优雅暂停当前下载任务，刷盘并保存 *.superdownload.downloading.json 断点文件，等待所有在途 Worker 安全停止。
    /// </summary>
    public async Task PauseAsync()
    {
        if (CurrentTask == null ||
            (CurrentTask.State != DownloadState.Downloading && CurrentTask.State != DownloadState.Preparing))
        {
            return;
        }

        Interlocked.Exchange(ref _stopIntent, (int)StopIntent.Pause);
        TransitionTo(DownloadState.Pausing);

        if (_cts != null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        var runCompleted = _runCompletedTcs?.Task;
        if (runCompleted != null)
        {
            await runCompleted.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes the currently paused download task from its saved chunk progress.
    /// 从已暂停的状态与分块进度无缝继续当前下载任务。
    /// </summary>
    public Task ResumeAsync(
        IProgress<DownloadReport>? progress = null,
        CancellationToken externalCt = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadEngine));

        if (CurrentTask == null)
        {
            throw new InvalidOperationException("No active or paused download task is bound to the engine.");
        }

        if (CurrentTask.State == DownloadState.Downloading || CurrentTask.State == DownloadState.Preparing)
        {
            return Task.CompletedTask;
        }

        CurrentTask.IsResumedTask = true;
        return StartAsync(CurrentTask, progress, externalCt);
    }

    /// <summary>
    /// Cancels the current download task, stops all workers, and optionally deletes the temporary *.superdownload.downloading and checkpoint files.
    /// 取消当前下载任务，停止所有 Worker，并按需删除临时 *.superdownload.downloading 与断点 JSON 文件。
    /// </summary>
    public async Task CancelAsync(bool deletePartialFiles = true)
    {
        if (CurrentTask == null)
        {
            return;
        }

        _deletePartialFilesOnCancel = deletePartialFiles;
        Interlocked.Exchange(ref _stopIntent, (int)StopIntent.Cancel);

        if (CurrentTask.State == DownloadState.Downloading || CurrentTask.State == DownloadState.Preparing)
        {
            if (_cts != null)
            {
                await _cts.CancelAsync().ConfigureAwait(false);
            }

            var runCompleted = _runCompletedTcs?.Task;
            if (runCompleted != null)
            {
                await runCompleted.ConfigureAwait(false);
            }
        }
        else if (CurrentTask.State == DownloadState.Paused || CurrentTask.State == DownloadState.Idle || CurrentTask.State == DownloadState.Failed)
        {
            DownloadCheckpointManager.DeleteCheckpointFiles(CurrentTask, deleteTemporaryDataFile: deletePartialFiles);
            TransitionTo(DownloadState.Cancelled);
        }
    }

    /// <summary>
    /// Converts macro task chunks into self-contained worker items and enqueues them.
    /// 将宏观 Task 中的 Chunk 切片转换为携带执行上下文的微观工单并入队。
    /// </summary>
    private async Task EnqueueChunksAsync(DownloadTask task, SafeFileHandle fileHandle, DownloadJobTracker job, CancellationToken ct)
    {
        try
        {
            var initialChunks = task.GetChunksSnapshot();

            foreach (var chunk in initialChunks)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                // Resume support: skip already completed chunks.
                // 断点续传：跳过已经完成的分块。
                if (chunk.IsCompleted)
                {
                    continue;
                }

                job.TrackEnqueuedChunk();

                var chunkTask = new DownloadChunkTask(
                    Url: task.Url,
                    Chunk: chunk,
                    FileHandle: fileHandle,
                    CancellationToken: ct,
                    Completion: null,
                    JobTracker: job
                );

                await _scheduler.EnqueueChunkAsync(chunkTask, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            job.MarkEnqueueCompleted();
        }
    }

    /// <summary>
    /// Synchronizes state transitions and notifies subscribers.
    /// 状态平滑流转同步并通知订阅者。
    /// </summary>
    private void TransitionTo(DownloadState newState, string? errorMessage = null)
    {
        var previousState = CurrentTask?.State ?? DownloadState.Idle;
        string taskId = CurrentTask?.Id ?? string.Empty;

        if (CurrentTask != null)
        {
            CurrentTask.State = newState;
        }

        _logger.LogDebug(
            "Task {TaskId} state transitioned: {PreviousState} -> {NewState}.",
            taskId,
            previousState,
            newState);

        StateChanged?.Invoke(this, new DownloadStateChangedEventArgs(taskId, previousState, newState, errorMessage));
    }

    /// <summary>
    /// Periodic sampling loop computing speed (EMA smoothed or instantaneous), enforcing the global 0 B/s ReadIdleTimeout watchdog,
    /// and persisting checkpoints periodically according to <see cref="DownloadOption"/>.
    /// 周期性采样循环，按 <see cref="DownloadOption"/> 配置计算网速（EMA 平滑或瞬时）、执行全局 0 B/s 读空闲超时（ReadIdleTimeout）检测并定期保存断点快照。
    /// </summary>
    private async Task StartProgressReportingLoopAsync(
        DownloadTask task,
        IProgress<DownloadReport>? progress,
        Stopwatch sessionStopwatch,
        long baseElapsedMs,
        CancellationTokenSource runCts,
        CancellationToken ct)
    {
        int reportIntervalMs = Math.Clamp(_option.ProgressReportIntervalMs, 100, 5000);
        TimeSpan checkpointInterval = TimeSpan.FromSeconds(Math.Clamp(_option.CheckpointSaveIntervalSeconds, 1, 60));

        _metricsTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(reportIntervalMs));
        long lastObservedBytes = task.DownloadBytes;
        long lastProgressTimestamp = Stopwatch.GetTimestamp();
        long lastCheckpointTimestamp = Stopwatch.GetTimestamp();
        TimeSpan stallLimit = _option.ReadIdleTimeout > TimeSpan.Zero
            ? _option.ReadIdleTimeout
            : TimeSpan.FromSeconds(60);

        try
        {
            while (await _metricsTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                double sampledSpeed = EmitProgressSnapshot(task, progress);

                long currentBytes = task.DownloadBytes;
                if (task.State == DownloadState.Downloading && task.UsedMultiThread)
                {
                    long remainingBytes = task.TotalBytes > 0
                        ? Math.Max(0L, task.TotalBytes - currentBytes)
                        : 0L;
                    _scheduler.TickAdaptiveController(sampledSpeed, remainingBytes, currentBytes);
                }
                if (currentBytes > lastObservedBytes)
                {
                    lastObservedBytes = currentBytes;
                    lastProgressTimestamp = Stopwatch.GetTimestamp();
                }
                else if (task.State == DownloadState.Downloading)
                {
                    TimeSpan idleElapsed = Stopwatch.GetElapsedTime(lastProgressTimestamp);
                    if (idleElapsed >= stallLimit)
                    {
                        var stallEx = new DownloadException(
                            DownloadErrorCategory.NetworkTransient,
                            $"Download stalled at 0 Byte/s for {idleElapsed.TotalSeconds:F0}s (exceeded ReadIdleTimeout of {stallLimit.TotalSeconds:F0}s).",
                            isRetryable: false);

                        Volatile.Write(ref _stallTimeoutException, stallEx);
                        if (Interlocked.CompareExchange(ref _stopIntent, (int)StopIntent.StallTimeout, (int)StopIntent.None) == (int)StopIntent.None)
                        {
                            _logger.LogError(
                                "Task {TaskId} stalled at 0 Byte/s for {IdleSeconds:F1}s (ReadIdleTimeout={TimeoutSeconds:F1}s); aborting download.",
                                task.Id,
                                idleElapsed.TotalSeconds,
                                stallLimit.TotalSeconds);
                            await runCts.CancelAsync().ConfigureAwait(false);
                        }
                        break;
                    }
                }

                // Wake idle workers when an active slow tail straggler crosses HedgeTriggerDelay.
                // 当活跃慢速尾块超过对冲触发延迟且存在空闲 Worker 时，立即唤醒其发起对冲备份竞速。
                if (_option.EnableHedgedRequests &&
                    task.State == DownloadState.Downloading &&
                    ActiveWorkers < TotalWorkers &&
                    _scheduler.HasHedgeableStraggler())
                {
                    _scheduler.WakeIdleWorkers();
                }

                // Persist resumable checkpoint at the configured interval during active chunked downloads.
                // 在活跃分块下载期间按配置的间隔定期持久化断点续传文件，防止意外断电丢失进度。
                if (task.UsedMultiThread &&
                    task.Chunks is { Count: > 0 } &&
                    Stopwatch.GetElapsedTime(lastCheckpointTimestamp) >= checkpointInterval)
                {
                    lastCheckpointTimestamp = Stopwatch.GetTimestamp();
                    TrySaveCheckpoint(task, baseElapsedMs + sessionStopwatch.ElapsedMilliseconds);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore normal cancellation exit signal.
            // 忽略正常退出信号。
        }
    }

    private void TrySaveCheckpoint(DownloadTask task, long accumulatedElapsedMs)
    {
        try
        {
            DownloadCheckpointManager.Save(task, accumulatedElapsedMs);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist checkpoint for task {TaskId}.", task.Id);
        }
    }

    private double EmitProgressSnapshot(DownloadTask task, IProgress<DownloadReport>? progress)
    {
        long downloadedBytes = task.DownloadBytes;
        double sampledSpeed = task.SpeedTracker.SampleSpeed(
            downloadedBytes,
            _option.EnableSpeedSmoothing,
            _option.SpeedSmoothingAlpha);

        TimeSpan? eta = null;
        if (sampledSpeed > 1024 && task.TotalBytes > downloadedBytes)
        {
            double remainingSeconds = (double)(task.TotalBytes - downloadedBytes) / sampledSpeed;
            eta = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds));
        }

        var report = new DownloadReport
        {
            DownloadedBytes = downloadedBytes,
            TotalBytes = task.TotalBytes,
            BytesPerSecond = sampledSpeed,
            ProgressPercentage = task.ProgressPercentage,
            ActiveWorkers = ActiveWorkers,
            TotalWorkers = TotalWorkers,
            EstimatedRemainingTime = eta
        };

        ProgressChanged?.Invoke(this, report);
        progress?.Report(report);
        return sampledSpeed;
    }

    private void ReportHtmlContentWarningOnce(DownloadTask task, string message)
    {
        task.IsHtmlContentDetected = true;
        if (Interlocked.Exchange(ref _htmlWarningReportedForTask, 1) == 0)
        {
            _diagnostics.Report(
                DiagnosticSeverity.Warning,
                DiagnosticKind.HtmlContentDetected,
                message);
            _logger.LogWarning("{Message}", message);
        }
    }

    private void ApplyInitialIntegrityBadge(DownloadTask task)
    {
        if (task.IsResumedTask && task.ExpectedHash != null)
        {
            _diagnostics.ObserveIntegrityBadge($"HMAC: OK | {task.ExpectedHash.Algorithm}: Pending");
        }
        else if (task.IsResumedTask)
        {
            _diagnostics.ObserveIntegrityBadge("HMAC: OK");
        }
        else if (task.ExpectedHash != null)
        {
            _diagnostics.ObserveIntegrityBadge($"{task.ExpectedHash.Algorithm}: Pending");
        }
    }

    private static DiagnosticKind ClassifyEngineFailureKind(Exception ex)
    {
        if (ex is PermissionDeniedException or InsufficientDiskSpaceException or UnauthorizedAccessException)
        {
            return DiagnosticKind.DiskOrPermission;
        }

        if (ex is DownloadException { Category: DownloadErrorCategory.TlsCertificateError } ||
            RetryPolicyHelper.IsTlsCertificateError(ex))
        {
            return DiagnosticKind.TlsError;
        }

        if (ex is DownloadException
            {
                Category: DownloadErrorCategory.FatalClientError
                    or DownloadErrorCategory.ProtocolViolation
                    or DownloadErrorCategory.RedirectError
                    or DownloadErrorCategory.ResourceChanged
            } || ex is DownloadException { StatusCode: not null })
        {
            return DiagnosticKind.FatalHttp;
        }

        return DiagnosticKind.Other;
    }

    private void StopProgressReporting()
    {
        _metricsTimer?.Dispose();
        _metricsTimer = null;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _metricsTimer?.Dispose();
        _fileHandle?.Dispose();
        _isDisposed = true;

        GC.SuppressFinalize(this);
    }
}
