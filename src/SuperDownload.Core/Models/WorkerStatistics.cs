using System;
using SuperDownload.Core.Helpers;

namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Snapshot of per-worker download performance and work-stealing statistics for a download task.
    /// 单个 Worker 在下载任务中的工作量、分块完成数与工作窃取统计快照。
    /// </summary>
    public sealed record WorkerStatistics
    {
        /// <summary>
        /// 1-based worker identifier.
        /// 从 1 开始的 Worker 编号。
        /// </summary>
        public int WorkerId { get; init; }

        /// <summary>
        /// Total bytes downloaded and written by this worker.
        /// 该 Worker 累计下载并落盘的总字节数。
        /// </summary>
        public long DownloadedBytes { get; init; }

        /// <summary>
        /// Percentage share (0 to 100) of the total downloaded bytes contributed by this worker.
        /// 该 Worker 下载字节数占总下载量的百分比（0 ~ 100）。
        /// </summary>
        public double SharePercentage { get; init; }

        /// <summary>
        /// Total number of chunks (or single-stream transfer) completed by this worker.
        /// 该 Worker 完成的分块（或单流任务）总数。
        /// </summary>
        public int CompletedChunks { get; init; }

        /// <summary>
        /// Number of tasks stolen from other slower workers.
        /// 该 Worker 从其他慢速 Worker 窃取任务的次数。
        /// </summary>
        public int StolenTaskCount { get; init; }

        /// <summary>
        /// Total bytes claimed via work stealing.
        /// 该 Worker 通过工作窃取获得的总字节数。
        /// </summary>
        public long StolenBytes { get; init; }

        /// <summary>
        /// Total accumulated active working duration of this worker.
        /// 该 Worker 累计有效工作总时长。
        /// </summary>
        public TimeSpan ActiveDuration { get; init; }

        /// <summary>
        /// Indicates whether this worker performed any work during the download task.
        /// 指示该 Worker 在本次下载任务中是否参与了实际工作。
        /// </summary>
        public bool DidWork => DownloadedBytes > 0 || CompletedChunks > 0 || StolenTaskCount > 0 || ActiveDuration > TimeSpan.Zero;

        /// <summary>
        /// Human-readable downloaded byte size.
        /// 人类可读的已下载大小字符串。
        /// </summary>
        public string FormattedDownloadedSize => FileHelper.ToReadableFileSize(DownloadedBytes);

        /// <summary>
        /// Human-readable total stolen byte size.
        /// 人类可读的总窃取大小字符串。
        /// </summary>
        public string FormattedStolenSize => FileHelper.ToReadableFileSize(StolenBytes);
    }
}
