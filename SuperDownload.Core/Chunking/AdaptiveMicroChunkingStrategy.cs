using System.Collections.Concurrent;

namespace SuperDownload.Core.Chunking
{
    public interface IDynamicChunkingStrategy
    {
        ConcurrentQueue<Chunk> CreateChunkQueue(long totalSize);
    }

    public class AdaptiveMicroChunkingStrategy : IDynamicChunkingStrategy
    {
        private readonly long _minChunkSize;
        private readonly long _maxChunkSize;

        /// <param name="minChunkSize">最小分块大小，默认 512 KB</param>
        /// <param name="maxChunkSize">最大分块大小，默认 16 MB</param>
        public AdaptiveMicroChunkingStrategy(long minChunkSize = 512 * 1024, long maxChunkSize = 1024 * 1024 * 16)
        {
            _minChunkSize = minChunkSize;
            _maxChunkSize = maxChunkSize;
        }

        public ConcurrentQueue<Chunk> CreateChunkQueue(long totalSize)
        {
            var queue = new ConcurrentQueue<Chunk>();
            if (totalSize <= 0) return queue;
            
            // 1. 根据文件总大小，动态计算最优的 Chunk 大小
            // 文件越大，块越大；文件越小，块越小，平滑过渡
            long calculatedSize = totalSize / 100;
            long targetChunkSize = Math.Clamp(calculatedSize, _minChunkSize, _maxChunkSize);

            long currentStart = 0;
            int index = 0;

            while (currentStart < totalSize)
            {
                long currentEnd = Math.Min(currentStart + targetChunkSize - 1, totalSize - 1);
                queue.Enqueue(new Chunk(index++, currentStart, currentEnd));
                currentStart = currentEnd + 1;
            }
            
            return queue;
        }
    }
}