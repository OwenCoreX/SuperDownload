using System.Collections.Concurrent;

namespace SuperDownload.Core.Chunking
{
    public interface IDynamicChunkingStrategy
    {
        List<Chunk> CreateChunksList(long? totalSize);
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

        public List<Chunk> CreateChunksList(long? totalSize)
        {
            var chunks = new List<Chunk>();

            // 校验：若大小为 null 或 <= 0，直接返回空列表触发降级
            if (totalSize is not > 0)
            {
                return chunks;
            }

            // 解包可空值，后续计算无需重复使用 .Value
            long validTotalSize = totalSize.Value;

            // 1. 动态计算目标 Chunk 大小（平滑缩放）
            long calculatedSize = validTotalSize / 100;
            long targetChunkSize = Math.Clamp(calculatedSize, _minChunkSize, _maxChunkSize);

            // 2. 切分区间并构建 Chunk 列表
            long currentStart = 0;
            int index = 0;

            while (currentStart < validTotalSize)
            {
                // 闭区间计算：终点为当前起点 + 目标块大小 - 1，且不能超过 validTotalSize - 1
                long currentEnd = Math.Min(currentStart + targetChunkSize - 1, validTotalSize - 1);
                chunks.Add(new Chunk(index++, currentStart, currentEnd));
        
                currentStart = currentEnd + 1;
            }

            return chunks;
        }
    }
}