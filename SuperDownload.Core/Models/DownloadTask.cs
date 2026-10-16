using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;

namespace SuperDownload.Core.Models
{
    public class DownloadTask
    {
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public string Url { get; init; }

        public string DestinationPath { get; init; }
        
        public string FileName { get; set; }
        public string MimeType { get; init; }

        public string? Etag { get; set; }
        public DateTime LastModified { get; set; }

        public long? ContentLength { get; set; }
        public bool SupportsRange { get; init; }

        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        public DownloadState State { get; set; } = DownloadState.Idle;
        public string? ErrorMessage { get; set; }

        public List<Chunk>? Chunks { get; set; } = [];
        
        public long DownloadBytes => Chunks.Count > 0 ? Chunks.Sum(c => c.DownloadedBytes) : 0;

        public double ProgressPercentage => (ContentLength is > 0)
            ? Math.Clamp((double)DownloadBytes / ContentLength.Value * 100, 0.0, 100.0)
            : 0.0;

        public bool IsCompleted => ContentLength > 0 && Chunks.Count > 0 && Chunks.All(c => c.IsCompleted);

        public string FileSize => FileHelper.ToReadableFileSize(ContentLength);
    }
}