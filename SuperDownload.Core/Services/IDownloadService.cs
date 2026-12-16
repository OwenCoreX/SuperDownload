using SuperDownload.Core.Models;

namespace SuperDownload.Core.Services
{
    /// <summary>
    /// High-level UI-agnostic download service facade for CLI, WinUI 3, or other presentation hosts.
    /// 面向 CLI、WinUI 3 或其他前端宿主的高层下载服务门面，与具体 UI 框架完全解耦。
    /// </summary>
    public interface IDownloadService : IAsyncDisposable
    {
        /// <summary>
        /// Currently bound download task, if any.
        /// 当前绑定的下载任务（如有）。
        /// </summary>
        DownloadTask? CurrentTask { get; }

        /// <summary>
        /// Current lifecycle state of the active download task.
        /// 当前活跃下载任务的生命周期状态。
        /// </summary>
        DownloadState State { get; }

        /// <summary>
        /// Total worker count configured in the underlying scheduler pool.
        /// 底层调度器池中配置的总 Worker 数量。
        /// </summary>
        int TotalWorkers { get; }

        /// <summary>
        /// Number of workers currently transferring data.
        /// 当前正在传输数据的活跃 Worker 数量。
        /// </summary>
        int ActiveWorkers { get; }

        /// <summary>
        /// Raised whenever the download task transitions between lifecycle states.
        /// 当下载任务在不同生命周期状态之间切换时触发。
        /// </summary>
        event EventHandler<DownloadStateChangedEventArgs>? StateChanged;

        /// <summary>
        /// Raised periodically with aggregated progress, throughput, and worker metrics.
        /// 周期性触发，提供聚合后的进度、网速与 Worker 指标。
        /// </summary>
        event EventHandler<DownloadReport>? ProgressChanged;

        /// <summary>
        /// Raised whenever an idle worker steals an unfinished byte range from another active worker.
        /// 当空闲 Worker 从其他活跃 Worker 窃取未完成字节区间时触发。
        /// </summary>
        event EventHandler<WorkStealEventArgs>? WorkStolen;

        /// <summary>
        /// Probes remote file metadata via HTTP HEAD and constructs a ready-to-run DownloadTask.
        /// 通过 HTTP HEAD 探测远端文件元数据，并构建可直接启动的 DownloadTask。
        /// </summary>
        Task<DownloadTask> PrepareTaskAsync(
            string url,
            string destinationDirectory,
            string? customFileName = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Starts or resumes execution of the specified download task.
        /// 启动或恢复指定下载任务的执行。
        /// </summary>
        Task StartAsync(
            DownloadTask task,
            IProgress<DownloadReport>? progress = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Gracefully pauses the active download task and releases file handles safely.
        /// 优雅暂停当前下载任务并安全释放底层文件句柄。
        /// </summary>
        Task PauseAsync();

        /// <summary>
        /// Computes the SHA-256 checksum of a downloaded file asynchronously.
        /// 异步计算已下载文件的 SHA-256 校验和。
        /// </summary>
        Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Returns a snapshot of per-worker download, chunk completion, work-stealing, and active duration statistics.
        /// 返回每个 Worker 的下载量、分块完成数、工作窃取与有效工作时长的统计快照。
        /// </summary>
        IReadOnlyList<WorkerStatistics> GetWorkerStatistics();
    }
}
