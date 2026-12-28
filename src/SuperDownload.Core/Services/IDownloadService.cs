using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Services
{
    /// <summary>
    /// Compatibility probe result for a candidate mirror URL against the primary download source.
    /// 候选镜像源相对于主下载源的兼容性探测结果。
    /// </summary>
    public sealed record MirrorProbeResult(
        string Url,
        bool IsCompatible,
        long? ContentLength,
        bool SupportsRange,
        string? Reason,
        double? LatencyMs = null);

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
        /// Thread-safe diagnostics collector capturing warnings, errors, HTTP status codes, and chunk responses.
        /// 线程安全诊断收集器，记录警告、错误、HTTP 状态码与分块响应信息。
        /// </summary>
        DownloadDiagnostics Diagnostics { get; }

        /// <summary>
        /// Current speed limit in bytes per second (0 indicates unlimited).
        /// 当前限速值（字节/秒，0 表示不限速）。
        /// </summary>
        long CurrentSpeedLimitBytesPerSecond { get; }

        /// <summary>
        /// Updates the download speed limit in bytes per second at runtime (0 or negative disables rate limiting).
        /// 运行时动态更新下载速率上限（字节/秒，0 或负数表示取消限速）。
        /// </summary>
        void SetSpeedLimit(long maxBytesPerSecond);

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
        /// Raised whenever a hedged backup worker finishes a slow tail chunk before the original worker.
        /// 当对冲备份 Worker 抢先完成慢速尾块下载时触发。
        /// </summary>
        event EventHandler<HedgedRequestEventArgs>? HedgedRequestWon;

        /// <summary>
        /// Probes remote file metadata via HTTP HEAD (with manual redirect tracing and GET Range fallback).
        /// 通过 HTTP HEAD 探测远端文件元数据（支持手动重定向追踪与 GET Range 降级）。
        /// </summary>
        Task<HttpHeadRequestItem> ProbeAsync(
            string url,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Probes candidate mirror URLs in parallel and validates Range support and Content-Length compatibility against the primary probe.
        /// 并行探测候选镜像源，校验其 Range 支持能力与主源 Content-Length 的一致性。
        /// </summary>
        Task<IReadOnlyList<MirrorProbeResult>> ProbeMirrorsAsync(
            IReadOnlyList<string> mirrorUrls,
            HttpHeadRequestItem primaryProbe,
            CancellationToken cancellationToken = default);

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
        /// Constructs a ready-to-run DownloadTask from a previously obtained probe result.
        /// 根据已获取的探测结果构建可直接启动的 DownloadTask。
        /// </summary>
        Task<DownloadTask> PrepareTaskAsync(
            HttpHeadRequestItem probe,
            string destinationDirectory,
            string? customFileName = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads and verifies a resumable DownloadTask from an existing *.superdownload.downloading.json checkpoint file.
        /// 从已有的 *.superdownload.downloading.json 断点文件加载并校验可恢复的 DownloadTask（若检测到篡改则抛出 CheckpointTamperedException）。
        /// </summary>
        Task<DownloadTask> PrepareResumeTaskAsync(
            string checkpointFilePath,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads and verifies a resumable DownloadTask from an existing checkpoint file and applies initial strategy selection using the optional live probe metadata.
        /// 从断点文件加载并校验可恢复的 DownloadTask，并结合可选的实时探测元数据应用初始下载策略（仅影响运行时并发/重试参数，不修改已有分块结构）。
        /// </summary>
        Task<DownloadTask> PrepareResumeTaskAsync(
            string checkpointFilePath,
            HttpHeadRequestItem? probe,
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
        /// Gracefully pauses the active download task, persists the checkpoint, and releases file handles safely.
        /// 优雅暂停当前下载任务、落盘断点续传文件并安全释放底层文件句柄。
        /// </summary>
        Task PauseAsync();

        /// <summary>
        /// Resumes the currently paused download task from its saved progress.
        /// 从已保存的分块进度继续执行当前已暂停的下载任务。
        /// </summary>
        Task ResumeAsync(
            IProgress<DownloadReport>? progress = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Cancels the active or paused download task and optionally deletes its temporary *.superdownload.downloading and checkpoint files.
        /// 取消当前正在下载或已暂停的任务，并按需清理临时 *.superdownload.downloading 与断点文件。
        /// </summary>
        Task CancelAsync(bool deletePartialFiles = true);

        /// <summary>
        /// Computes the SHA-256 checksum of a downloaded file asynchronously.
        /// 异步计算已下载文件的 SHA-256 校验和。
        /// </summary>
        Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Computes multiple checksums of a downloaded file in a single sequential pass.
        /// 在单次顺序读取中同时计算已下载文件的多种校验和。
        /// </summary>
        Task<IReadOnlyList<HashResult>> ComputeHashesAsync(
            string filePath,
            IReadOnlyList<string> algorithms,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Returns the number of completed chunks and total chunks for the current task.
        /// 返回当前任务的已完成分块数与总分块数。
        /// </summary>
        (int Completed, int Total) GetChunkProgress();

        /// <summary>
        /// Returns a snapshot of per-worker download, chunk completion, work-stealing, and active duration statistics.
        /// 返回每个 Worker 的下载量、分块完成数、工作窃取与有效工作时长的统计快照。
        /// </summary>
        IReadOnlyList<WorkerStatistics> GetWorkerStatistics();

        /// <summary>
        /// Returns an immutable snapshot of network, retry breakdown, disk write latency, and integrity telemetry.
        /// 返回网络延迟、重试分类、磁盘写入延迟与完整性校验遥测的不可变快照。
        /// </summary>
        DownloadTelemetrySnapshot GetTelemetrySnapshot();

        /// <summary>
        /// Returns an immutable snapshot of scheduler queue depth, active buffer usage, worker throughput extremes, and adaptive scaling state.
        /// 返回调度器队列深度、缓冲区占用、Worker 极值速率与自适应扩容状态的不可变快照。
        /// </summary>
        SchedulerTelemetrySnapshot GetSchedulerTelemetrySnapshot();

        /// <summary>
        /// Projects the current download progress across <paramref name="bucketCount"/> equal byte-range buckets for IDM-style worker-segmented progress bars.
        /// 将当前下载进度映射到 <paramref name="bucketCount"/> 个等宽字节桶中，供 IDM 风格多 Worker 分色进度条渲染。
        /// Each bucket value is: 0 = not downloaded, 1 = odd worker ID, 2 = even worker ID.
        /// 每个桶的值含义：0 = 未下载，1 = 奇数编号 Worker 下载，2 = 偶数编号 Worker 下载。
        /// </summary>
        byte[] GetProgressBuckets(int bucketCount);
    }
}
