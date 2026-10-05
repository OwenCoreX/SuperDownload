using System.Collections.Concurrent;

namespace SuperDownload.Core.Chunking
{
    public interface IDynamicChunkingStrategy
    {
        List<Chunk> CreateChunksList(long totalSize);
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

        public List<Chunk> CreateChunksList(long totalSize)
        {
            var chunks = new List<Chunk>();
            // 校验：如果总大小未知或无效，返回空列表，触发上层单线程降级逻辑
            if (totalSize <= 0) return chunks;

            // 1. 动态计算目标 Chunk 大小（平滑缩放）
            long calculatedSize = totalSize / 100;
            long targetChunkSize = Math.Clamp(calculatedSize, _minChunkSize, _maxChunkSize);

            // 2. 切分区间并构建 Chunk 列表
            long currentStart = 0;
            int index = 0;

            while (currentStart < totalSize)
            {
                // 修复语法 BUG：正确的终点计算为 totalSize - 1
                long currentEnd = Math.Min(currentStart + targetChunkSize - 1, totalSize - 1);
                chunks.Add(new Chunk(index++, currentStart, currentEnd));
                
                currentStart = currentEnd + 1;
            }

            return chunks;
        }
    }
}