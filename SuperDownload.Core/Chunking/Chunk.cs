namespace SuperDownload.Core.Chunking
{
    public enum ChunkState
    {
        Pending, // 等待被下载
        Downloading,
        Completed,
        Failed
    }
    
    public class Chunk
    {
        public string Uuid = Guid.NewGuid().ToString();
        public int Index { get; set; }
        public ChunkState State { get; set; } = ChunkState.Pending;
        
        public long StartByte { get; set; }
        public long EndByte { get; set; }
        public long TotalBytes => EndByte - StartByte + 1;

        public long CurrentOffset => StartByte + DownloadedBytes;
        
        public long DownloadedBytes { get; set; }
        public long RemainingBytes => TotalBytes - DownloadedBytes;
        public bool IsCompleted => TotalBytes > 0 && DownloadedBytes >= TotalBytes;
        
        public int RetryCount { get; set; }
        public string? LastErrorMessage { get; set; }
        
        public string? ETag { get; set; }
        public string? Checksum { get; set; } // 该 Chunk 的哈希校验值 (如 MD5/SHA256，可选)
        
        private readonly object _syncRoot = new object();

        public Chunk(int index, long startByte, long endByte)
        {
            Index = index;
            StartByte = startByte;
            EndByte = endByte;
        }

        public void AdvanceProgress(long bytesRead)
        {
            if (bytesRead <= 0) return;

            lock (_syncRoot)
            {
                DownloadedBytes = Math.Min(DownloadedBytes + bytesRead, TotalBytes);

                State = IsCompleted
                    ? ChunkState.Completed
                    : ChunkState.Downloading;
            }
        }

        public void MarkCompleted()
        {
            lock (_syncRoot)
            {
                DownloadedBytes = TotalBytes;
                State = ChunkState.Completed;
            }
        }

        public void MarkFailed(string? errorMessage = null)
        {
            lock (_syncRoot)
            {
                LastErrorMessage = errorMessage;
                State = ChunkState.Failed;
            }
        }
    }
}