namespace SuperDownload.Core.Models
{
    public sealed class DownloadReport
    {
        public long DownloadedBytes { get; init; }
        public long TotalBytes { get; init; }
        public double BytesPerSecond { get; init; }
        public double ProgressPercentage { get; init; }
    }
}