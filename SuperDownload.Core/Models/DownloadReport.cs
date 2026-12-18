namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Periodic progress and throughput snapshot for UI / CLI subscribers.
    /// 供 UI / CLI 订阅者消费的周期性进度与吞吐量快照。
    /// </summary>
    public sealed class DownloadReport
    {
        public long DownloadedBytes { get; init; }
        public long TotalBytes { get; init; }
        public double BytesPerSecond { get; init; }
        public double ProgressPercentage { get; init; }
        public int ActiveWorkers { get; init; }
        public int TotalWorkers { get; init; }
        public TimeSpan? EstimatedRemainingTime { get; init; }
    }
}