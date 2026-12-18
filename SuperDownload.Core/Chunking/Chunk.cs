namespace SuperDownload.Core.Chunking
{
    public enum ChunkState
    {
        // Waiting to be downloaded.
        // 等待被下载。
        Pending,
        Downloading,
        Completed,
        Failed
    }
    
    public class Chunk
    {
        public string Uuid = Guid.NewGuid().ToString();
        public int Index { get; set; }
        /// <summary>
        /// 1-based ID of the worker currently or most recently assigned to download this chunk (0 if unassigned).
        /// 当前或最近负责下载该分块的 Worker 编号（从 1 开始，未分配时为 0）。
        /// </summary>
        public int AssignedWorkerId { get; set; }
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
        // Optional hash checksum for this chunk (e.g., MD5/SHA256).
        // 该 Chunk 的哈希校验值（如 MD5/SHA256，可选）。
        public string? Checksum { get; set; }
        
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

        public void MarkDownloading()
        {
            lock (_syncRoot)
            {
                if (!IsCompleted)
                {
                    State = ChunkState.Downloading;
                }
            }
        }

        public long GetRemainingBytesSnapshot()
        {
            lock (_syncRoot)
            {
                return Math.Max(0L, EndByte - (StartByte + DownloadedBytes) + 1);
            }
        }

        /// <summary>
        /// Atomically snapshots the current write offset and upper byte bound under the chunk lock.
        /// 在分块锁保护下原子快照当前的写入偏移量与右边界字节位置。
        /// </summary>
        public void GetRangeSnapshot(out long currentOffset, out long endByte)
        {
            lock (_syncRoot)
            {
                currentOffset = StartByte + DownloadedBytes;
                endByte = EndByte;
            }
        }

        /// <summary>
        /// Attempts to steal half of the remaining byte range from this actively downloading chunk and split it into a new Chunk.
        /// 尝试从当前正在下载的分块尾部窃取一半剩余区间，拆分为一个新的 Chunk。
        /// Thread-safe: synchronized via _syncRoot with AdvanceProgress so ranges remain contiguous with zero overlap.
        /// 线程安全：通过 _syncRoot 与 AdvanceProgress 互斥，保证原分块与新分块区间严密无缝且无重叠。
        /// </summary>
        public bool TrySplit(long minRemainingPerChunk, int newChunkIndex, out Chunk? stolenChunk)
        {
            stolenChunk = null;
            if (minRemainingPerChunk <= 0) return false;

            lock (_syncRoot)
            {
                if (State != ChunkState.Downloading)
                {
                    return false;
                }

                long remaining = EndByte - (StartByte + DownloadedBytes) + 1;
                if (remaining < minRemainingPerChunk * 2)
                {
                    return false;
                }

                long stealBytes = remaining / 2;
                long oldEndByte = EndByte;
                long newEndByte = oldEndByte - stealBytes;

                // Shrink this chunk's upper bound and hand the second half [newEndByte + 1, oldEndByte] to the thief.
                // 收缩当前分块右边界，后半段 [newEndByte + 1, oldEndByte] 交给窃取者。
                EndByte = newEndByte;
                stolenChunk = new Chunk(newChunkIndex, newEndByte + 1, oldEndByte)
                {
                    ETag = ETag
                };
                return true;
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

        /// <summary>
        /// Resets an incomplete chunk back to Pending state for clean pause/resume scheduling while keeping DownloadedBytes intact.
        /// 将未完成的分块状态重置为 Pending（保留已下载字节数），以便暂停后干净地恢复调度。
        /// </summary>
        public void ResetToPendingIfIncomplete()
        {
            lock (_syncRoot)
            {
                if (IsCompleted)
                {
                    State = ChunkState.Completed;
                }
                else
                {
                    State = ChunkState.Pending;
                }
            }
        }
    }
}