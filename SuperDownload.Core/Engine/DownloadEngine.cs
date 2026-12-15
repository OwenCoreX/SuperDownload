using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine;

/// <summary>
/// 核心下载引擎：以 DownloadTask 为数据模板驱动，编排任务生命周期、无锁落盘与指标上报
/// </summary>
public sealed class DownloadEngine : IDisposable
{
    private readonly WorkerPoolScheduler _scheduler;

    private CancellationTokenSource? _cts;
    private PeriodicTimer? _metricsTimer;
    private SafeFileHandle? _fileHandle;
    private TaskCompletionSource? _runCompletedTcs;
    private bool _isDisposed;

    /// <summary>
    /// 当前引擎绑定的下载任务数据模型 (Data-Driven Model)
    /// </summary>
    public DownloadTask? CurrentTask { get; private set; }

    /// <summary>
    /// 状态机变更事件 (供 ViewModel / UI / CLI 监听)
    /// </summary>
    public event EventHandler<DownloadState>? StateChanged;

    /// <summary>
    /// 周期性进度与网速更新事件 (由后端定期聚合上报，防止刷屏卡顿)
    /// </summary>
    public event EventHandler<DownloadReport>? ProgressChanged;

    /// <summary>
    /// 工作窃取事件转发（供 UI / CLI 记录窃取日志）
    /// </summary>
    public event EventHandler<WorkStealEventArgs>? WorkStolen
    {
        add => _scheduler.WorkStolen += value;
        remove => _scheduler.WorkStolen -= value;
    }

    public int TotalWorkers => _scheduler.TotalWorkers;
    public int ActiveWorkers => _scheduler.ActiveWorkers;

    public DownloadEngine(WorkerPoolScheduler scheduler)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
    }
    
    /// <summary>
    /// 启动或恢复指定的 DownloadTask 任务
    /// </summary>
    /// <param name="task">作为驱动模板的下载任务实体</param>
    /// <param name="externalCt">外部取消令牌 (例如应用退出时的联动取消)</param>
    public async Task StartAsync(DownloadTask task, CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ObjectDisposedException.ThrowIf(_isDisposed, nameof(DownloadEngine));

        // 避免重复启动
        if (task.State == DownloadState.Downloading || task.State == DownloadState.Preparing)
        {
            return;
        }

        CurrentTask = task;
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _cts.Token;
        var runCompletedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runCompletedTcs = runCompletedTcs;

        TransitionTo(DownloadState.Preparing);

        // 初始化当前任务专属的速度追踪器 (TaskSpeedTracker)
        task.SpeedTracker.Start(task.DownloadBytes);

        Task? progressLoopTask = null;

        try
        {
            // 1. 确保目标目录存在
            var directory = Path.GetDirectoryName(task.DestinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 2. 打开底层异步无锁写盘句柄 (Zero-Lock RandomAccess IO)
            _fileHandle = File.OpenHandle(
                task.DestinationPath,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.ReadWrite,
                FileOptions.Asynchronous);

            // 3. 磁盘空间预分配 (Pre-allocation)，避免动态增长产生碎片
            if (task.TotalBytes > 0)
            {
                RandomAccess.SetLength(_fileHandle, task.TotalBytes);
            }

            // 4. 启动周期性指标采样上报 (每 500ms 触发一次，使用 task.SpeedTracker)
            progressLoopTask = StartProgressReportingLoopAsync(task, ct);

            TransitionTo(DownloadState.Downloading);

            bool canUseChunkedDownload = task.SupportsRange &&
                                         task.ContentLength is > 0 &&
                                         task.Chunks is { Count: > 0 };

            if (canUseChunkedDownload)
            {
                // 5. 注册任务追踪器（支持空闲 Worker 动态窃取慢速分块）并分发初始工单
                var job = new DownloadJobTracker(task, _fileHandle, _cts);
                _scheduler.RegisterJob(job);

                try
                {
                    await EnqueueChunksAsync(task, _fileHandle, job, ct).ConfigureAwait(false);

                    // 6. 等待所有初始分块与动态窃取分块全部完成
                    await job.CompletionTask.ConfigureAwait(false);
                }
                finally
                {
                    _scheduler.UnregisterJob(job);
                }
            }
            else
            {
                // 降级路径：服务端不支持 Range 或文件大小未知时，使用单流顺序下载
                await _scheduler.DownloadSingleStreamAsync(task, _fileHandle, ct).ConfigureAwait(false);
            }

            TransitionTo(DownloadState.Completed);
        }
        catch (OperationCanceledException)
        {
            // 优雅暂停捕获
            TransitionTo(DownloadState.Paused);
        }
        catch (Exception ex)
        {
            task.ErrorMessage = ex.Message;
            TransitionTo(DownloadState.Failed);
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
    /// 优雅暂停当前下载任务，并等待在途 Worker 停止及句柄安全释放
    /// </summary>
    public async Task PauseAsync()
    {
        if (CurrentTask == null || 
            (CurrentTask.State != DownloadState.Downloading && CurrentTask.State != DownloadState.Preparing))
        {
            return;
        }

        TransitionTo(DownloadState.Pausing);

        // 触发任务级取消令牌，通知所有关联 Worker 立即停止并跳过队列中未开始的分块
        if (_cts != null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        // 等待 StartAsync 完成在途 Worker 回收、文件句柄释放及状态流转到 Paused
        var runCompleted = _runCompletedTcs?.Task;
        if (runCompleted != null)
        {
            await runCompleted.ConfigureAwait(false);
        }

        // TODO: 在此处触发元数据落盘 (将 CurrentTask 序列化保存为 .superdownload)
    }

    /// <summary>
    /// 将宏观 Task 中的 Chunk 切片转换为携带执行上下文的微观工单并入队
    /// </summary>
    private async Task EnqueueChunksAsync(DownloadTask task, SafeFileHandle fileHandle, DownloadJobTracker job, CancellationToken ct)
    {
        try
        {
            if (task.Chunks == null) return;

            // 先拷贝初始分块快照，防止入队期间已有 Worker 窃取并向 task.Chunks 追加新分块导致遍历异常
            var initialChunks = task.Chunks.ToList();

            foreach (var chunk in initialChunks)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                // 断点续传：跳过已经完成的分块
                if (chunk.IsCompleted)
                {
                    continue;
                }

                job.TrackEnqueuedChunk();

                // 自包含原子工单：携带任务级 CancellationToken 与 JobTracker，支持暂停联动、异常回传与工作窃取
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
    /// 状态平滑流转同步
    /// </summary>
    private void TransitionTo(DownloadState newState)
    {
        if (CurrentTask != null)
        {
            CurrentTask.State = newState;
        }
        StateChanged?.Invoke(this, newState);
    }

    /// <summary>
    /// 周期性采样循环 (500ms 触发一次，使用 TaskSpeedTracker 计算 EMA 平滑网速)
    /// </summary>
    private async Task StartProgressReportingLoopAsync(DownloadTask task, CancellationToken ct)
    {
        _metricsTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await _metricsTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // 使用自带的 TaskSpeedTracker 进行采样
                double smoothedSpeed = task.SpeedTracker.SampleSpeed(task.DownloadBytes);

                var report = new DownloadReport
                {
                    DownloadedBytes = task.DownloadBytes,
                    TotalBytes = task.TotalBytes,
                    BytesPerSecond = smoothedSpeed,
                    ProgressPercentage = task.ProgressPercentage
                };

                ProgressChanged?.Invoke(this, report);
            }
        }
        catch (OperationCanceledException)
        {
            // 忽略正常退出信号
        }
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