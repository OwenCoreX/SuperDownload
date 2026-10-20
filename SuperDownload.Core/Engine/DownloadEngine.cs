using System;
using System.IO;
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
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _cts.Token;

        TransitionTo(DownloadState.Preparing);

        // 初始化当前任务专属的速度追踪器 (TaskSpeedTracker)
        task.SpeedTracker.Start(task.DownloadBytes);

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
            _ = StartProgressReportingLoopAsync(task, ct);

            TransitionTo(DownloadState.Downloading);

            // 5. 核心工单分发：将 task.Chunks 转换为自包含工单逐个推入调度器传送带
            await EnqueueChunksAsync(task, _fileHandle, ct).ConfigureAwait(false);

            // 6. 等待当前任务下的所有分块全部下载落盘
            await WaitForTaskCompletionAsync(task, ct).ConfigureAwait(false);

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
            task.SpeedTracker.Reset();
            _fileHandle?.Dispose();
            _fileHandle = null;
        }
    }

    /// <summary>
    /// 优雅暂停当前下载任务
    /// </summary>
    public async Task PauseAsync()
    {
        if (CurrentTask == null || 
            (CurrentTask.State != DownloadState.Downloading && CurrentTask.State != DownloadState.Preparing))
        {
            return;
        }

        TransitionTo(DownloadState.Pausing);

        // 触发取消令牌，秒级通知所有关联 Worker 优雅收工
        _cts?.Cancel();

        // TODO: 在此处触发元数据落盘 (将 CurrentTask 序列化保存为 .superdownload)

        TransitionTo(DownloadState.Paused);
        await Task.CompletedTask;
    }

    /// <summary>
    /// 将宏观 Task 中的 Chunk 切片转换为携带执行上下文的微观工单并入队
    /// </summary>
    private async Task EnqueueChunksAsync(DownloadTask task, SafeFileHandle fileHandle, CancellationToken ct)
    {
        if (task.Chunks == null) return;

        foreach (var chunk in task.Chunks)
        {
            // 断点续传：跳过已经完成的分块
            if (chunk.IsCompleted)
            {
                continue;
            }

            // 自包含原子工单：仅保留 URL、Chunk 与 SafeFileHandle
            var chunkTask = new DownloadChunkTask(
                Url: task.Url,
                Chunk: chunk,
                FileHandle: fileHandle
            );

            await _scheduler.EnqueueChunkAsync(chunkTask, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 轮询监测当前 Task 的全部分块是否全部被 Worker 标记完成
    /// </summary>
    private static async Task WaitForTaskCompletionAsync(DownloadTask task, CancellationToken ct)
    {
        while (!task.IsCompleted)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(200, ct).ConfigureAwait(false);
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