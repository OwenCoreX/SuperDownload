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
        public string MineType { get; init; }

        public string? Etag { get; set; }
        public DateTime LastModified { get; set; }

        public long? ContentLength { get; set; }
        public bool SupportsRange { get; init; }

        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        public DownloadState State { get; set; } = DownloadState.Idle;
        public string? ErrorMessage { get; set; }

        public List<Chunk>? Chunks { get; set; } = [];

        public string FileSize => FileHelper.ToReadableFileSize(ContentLength);
    }
}