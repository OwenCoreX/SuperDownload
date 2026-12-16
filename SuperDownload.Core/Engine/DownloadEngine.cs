using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine;

/// <summary>
/// Core download engine driven by DownloadTask, orchestrating task lifecycle, lock-free disk IO, and metrics reporting.
/// 核心下载引擎：以 DownloadTask 为数据模板驱动，编排任务生命周期、无锁落盘与指标上报。
/// </summary>
public sealed class DownloadEngine : IDisposable
{
    private readonly WorkerPoolScheduler _scheduler;
    private readonly ILogger<DownloadEngine> _logger;

    private CancellationTokenSource? _cts;
    private PeriodicTimer? _metricsTimer;
    private SafeFileHandle? _fileHandle;
    private TaskCompletionSource? _runCompletedTcs;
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

    public int TotalWorkers => _scheduler.TotalWorkers;
    public int ActiveWorkers => _scheduler.ActiveWorkers;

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

    public DownloadEngine(WorkerPoolScheduler scheduler, ILogger<DownloadEngine>? logger = null)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _logger = logger ?? NullLogger<DownloadEngine>.Instance;
    }
    
    /// <summary>
    /// Starts or resumes the specified DownloadTask.
    /// 启动或恢复指定的 DownloadTask 任务。
    /// </summary>
    /// <param name="task">
    /// The download task entity driving execution.
    /// 作为驱动模板的下载任务实体。
    /// </param>
    /// <param name="progress">
    /// Optional progress sink (e.g., UI-thread marshaled <see cref="Progress{T}"/> for WinUI 3) notified alongside <see cref="ProgressChanged"/>.
    /// 可选的进度上报接收器（如 WinUI 3 中自动切换至 UI 线程的 <see cref="Progress{T}"/>），将与 <see cref="ProgressChanged"/> 同步触发。
    /// </param>
    /// <param name="externalCt">
    /// External cancellation token (e.g., for cascading app shutdown).
    /// 外部取消令牌（例如应用退出时的联动取消）。
    /// </param>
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
        _scheduler.ResetWorkerMetrics();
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

        try
        {
            // 1. Ensure destination directory exists.
            // 1. 确保目标目录存在。
            var directory = Path.GetDirectoryName(task.DestinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 2. Open asynchronous lock-free file handle (Zero-Lock RandomAccess IO).
            // 2. 打开底层异步无锁写盘句柄 (Zero-Lock RandomAccess IO)。
            _fileHandle = File.OpenHandle(
                task.DestinationPath,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.ReadWrite,
                FileOptions.Asynchronous);

            // 3. Pre-allocate disk space to avoid fragmentation during concurrent writes.
            // 3. 磁盘空间预分配 (Pre-allocation)，避免动态增长产生碎片。
            if (task.TotalBytes > 0)
            {
                RandomAccess.SetLength(_fileHandle, task.TotalBytes);
            }

            // 4. Start periodic metrics sampling loop (every 500ms via task.SpeedTracker).
            // 4. 启动周期性指标采样上报（每 500ms 触发一次，使用 task.SpeedTracker）。
            progressLoopTask = StartProgressReportingLoopAsync(task, progress, ct);

            TransitionTo(DownloadState.Downloading);

            bool canUseChunkedDownload = task.SupportsRange &&
                                         task.ContentLength is > 0 &&
                                         task.Chunks is { Count: > 0 };

            if (canUseChunkedDownload)
            {
                _logger.LogInformation(
                    "Starting chunked download for task {TaskId} ({FileName}, {ChunkCount} chunks).",
                    task.Id,
                    task.FileName,
                    task.Chunks?.Count ?? 0);

                // 5. Register job tracker with an isolated linked CTS so a 200 OK fallback can cancel chunk workers
                //    without cancelling the engine's outer token or progress reporting loop.
                // 5. 为任务追踪器使用独立的联动 CTS，确保触发 200 OK 单流降级时可立即停止并发分块 Worker，
                //    同时不中断外层引擎取消令牌与进度上报循环。
                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var job = new DownloadJobTracker(task, _fileHandle, jobCts);
                _scheduler.RegisterJob(job);

                bool fallbackToSingleStream = false;
                try
                {
                    await EnqueueChunksAsync(task, _fileHandle, job, jobCts.Token).ConfigureAwait(false);

                    // 6. Wait for all initial and dynamically stolen chunks to finish.
                    // 6. 等待所有初始分块与动态窃取分块全部完成。
                    await job.CompletionTask.ConfigureAwait(false);
                }
                catch (RangeNotSupportedException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Chunked download aborted for task {TaskId} because server ignored Range; falling back to single-stream download.",
                        task.Id);
                    fallbackToSingleStream = true;
                }
                finally
                {
                    _scheduler.UnregisterJob(job);
                }

                if (fallbackToSingleStream)
                {
                    task.ClearChunks();
                    _scheduler.ResetWorkerMetrics();
                    await _scheduler.DownloadSingleStreamAsync(task, _fileHandle, ct).ConfigureAwait(false);
                }
            }
            else
            {
                _logger.LogInformation(
                    "Starting single-stream fallback download for task {TaskId} ({FileName}).",
                    task.Id,
                    task.FileName);

                // Fallback path: use sequential single-stream download when Range is unsupported or size is unknown.
                // 降级路径：服务端不支持 Range 或文件大小未知时，使用单流顺序下载。
                await _scheduler.DownloadSingleStreamAsync(task, _fileHandle, ct).ConfigureAwait(false);
            }

            EmitProgressSnapshot(task, progress);
            TransitionTo(DownloadState.Completed);
        }
        catch (OperationCanceledException)
        {
            // Capture graceful pause cancellation.
            // 优雅暂停捕获。
            TransitionTo(DownloadState.Paused);
        }
        catch (Exception ex)
        {
            task.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Download task {TaskId} failed.", task.Id);
            TransitionTo(DownloadState.Failed, ex.Message);
            throw;
        }
        finally
        {
            StopProgressReporting();
            if (progressLoopTask != null)
            {
                await progressLoopTask.ConfigureAwait(false);
            }

            task.SpeedTracker.Reset();
            _fileHandle?.Dispose();
            _fileHandle = null;
            runCompletedTcs.TrySetResult();
            _runCompletedTcs = null;
        }
    }

    /// <summary>
    /// Gracefully pauses the current download task and waits for in-flight workers and file handles to settle.
    /// 优雅暂停当前下载任务，并等待在途 Worker 停止及句柄安全释放。
    /// </summary>
    public async Task PauseAsync()
    {
        if (CurrentTask == null || 
            (CurrentTask.State != DownloadState.Downloading && CurrentTask.State != DownloadState.Preparing))
        {
            return;
        }

        TransitionTo(DownloadState.Pausing);

        // Trigger task-level cancellation to stop active workers and skip queued chunks immediately.
        // 触发任务级取消令牌，通知所有关联 Worker 立即停止并跳过队列中未开始的分块。
        if (_cts != null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        // Wait for StartAsync to reclaim in-flight workers, close the file handle, and transition to Paused.
        // 等待 StartAsync 完成在途 Worker 回收、文件句柄释放及状态流转到 Paused。
        var runCompleted = _runCompletedTcs?.Task;
        if (runCompleted != null)
        {
            await runCompleted.ConfigureAwait(false);
        }

        // TODO: Persist metadata snapshot here (serialize CurrentTask to .superdownload).
        // TODO: 在此处触发元数据落盘（将 CurrentTask 序列化保存为 .superdownload）。
    }

    /// <summary>
    /// Converts macro task chunks into self-contained worker items and enqueues them.
    /// 将宏观 Task 中的 Chunk 切片转换为携带执行上下文的微观工单并入队。
    /// </summary>
    private async Task EnqueueChunksAsync(DownloadTask task, SafeFileHandle fileHandle, DownloadJobTracker job, CancellationToken ct)
    {
        try
        {
            if (task.Chunks == null) return;

            // Snapshot initial chunks before iterating so concurrent work stealing appending to task.Chunks cannot throw.
            // 先拷贝初始分块快照，防止入队期间已有 Worker 窃取并向 task.Chunks 追加新分块导致遍历异常。
            var initialChunks = task.Chunks.ToList();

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

                // Self-contained work item carrying task-level CancellationToken and JobTracker for pause, error propagation, and work stealing.
                // 自包含原子工单：携带任务级 CancellationToken 与 JobTracker，支持暂停联动、异常回传与工作窃取。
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
    /// Periodic sampling loop (every 500ms) computing EMA smoothed speed via TaskSpeedTracker.
    /// 周期性采样循环（500ms 触发一次，使用 TaskSpeedTracker 计算 EMA 平滑网速）。
    /// </summary>
    private async Task StartProgressReportingLoopAsync(
        DownloadTask task,
        IProgress<DownloadReport>? progress,
        CancellationToken ct)
    {
        _metricsTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await _metricsTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                EmitProgressSnapshot(task, progress);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore normal cancellation exit signal.
            // 忽略正常退出信号。
        }
    }

    private void EmitProgressSnapshot(DownloadTask task, IProgress<DownloadReport>? progress)
    {
        // Sample smoothed speed using the task's built-in TaskSpeedTracker.
        // 使用自带的 TaskSpeedTracker 进行采样。
        long downloadedBytes = task.DownloadBytes;
        double smoothedSpeed = task.SpeedTracker.SampleSpeed(downloadedBytes);

        TimeSpan? eta = null;
        if (smoothedSpeed > 1024 && task.TotalBytes > downloadedBytes)
        {
            double remainingSeconds = (double)(task.TotalBytes - downloadedBytes) / smoothedSpeed;
            eta = TimeSpan.FromSeconds(Math.Max(0, remainingSeconds));
        }

        var report = new DownloadReport
        {
            DownloadedBytes = downloadedBytes,
            TotalBytes = task.TotalBytes,
            BytesPerSecond = smoothedSpeed,
            ProgressPercentage = task.ProgressPercentage,
            ActiveWorkers = ActiveWorkers,
            TotalWorkers = TotalWorkers,
            EstimatedRemainingTime = eta
        };

        ProgressChanged?.Invoke(this, report);
        progress?.Report(report);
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