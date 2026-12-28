using System.Collections.Concurrent;
using SuperDownload.Core.Models;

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
        private readonly DownloadStrategy _strategy;

        private const long Megabyte = 1024L * 1024;
        private const long Gigabyte = 1024L * 1024 * 1024;

        public long ChunkSize { get; private set; }
        public long LastChunkSize { get; private set; }

        /// <param name="minChunkSize">
        /// Minimum chunk size in bytes (default: 512 KB).
        /// 最小分块大小，默认 512 KB。
        /// </param>
        /// <param name="maxChunkSize">
        /// Maximum chunk size in bytes (default: 128 MB).
        /// 最大分块大小，默认 128 MB。
        /// </param>
        public AdaptiveMicroChunkingStrategy(
            long minChunkSize = 512 * 1024,
            long maxChunkSize = 128 * Megabyte,
            DownloadStrategy strategy = DownloadStrategy.Conservative)
        {
            if (minChunkSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(minChunkSize));

            if (maxChunkSize < minChunkSize)
                throw new ArgumentOutOfRangeException(nameof(maxChunkSize));

            _minChunkSize = minChunkSize;
            _maxChunkSize = maxChunkSize;
            _strategy = strategy;
        }

        public List<Chunk> CreateChunksList(long? totalSize)
        {
            var chunks = new List<Chunk>();

            // Validation: return an empty list to trigger single-stream fallback when size is null or <= 0.
            // 校验：若大小为 null 或 <= 0，直接返回空列表触发降级。
            if (totalSize is null or <= 0)
            {
                return chunks;
            }

            // Unwrap the nullable value to avoid repeated .Value access in subsequent calculations.
            // 解包可空值，后续计算无需重复使用 .Value。
            long validTotalSize = totalSize.Value;

            long rawChunkSize = DetermineChunkSize(validTotalSize, _strategy);
            long targetChunkSize = Math.Clamp(rawChunkSize, _minChunkSize, _maxChunkSize);

            ChunkSize = targetChunkSize;

            // 2. Partition byte ranges and build the Chunk list.
            // 2. 切分区间并构建 Chunk 列表。
            long currentStart = 0;
            int index = 0;

            while (currentStart < validTotalSize)
            {
                // Inclusive range calculation: end is start + targetChunkSize - 1, capped at validTotalSize - 1.
                // 闭区间计算：终点为当前起点 + 目标块大小 - 1，且不能超过 validTotalSize - 1。
                long currentEnd = Math.Min(currentStart + targetChunkSize - 1, validTotalSize - 1);
                chunks.Add(new Chunk(index++, currentStart, currentEnd));

                currentStart = currentEnd + 1;
            }

            if (chunks.Count > 0)
            {
                LastChunkSize = chunks[^1].TotalBytes;
            }

            return chunks;
        }

        private static long DetermineChunkSize(long totalSize, DownloadStrategy strategy) => strategy switch
        {
            DownloadStrategy.UltraConservative => totalSize switch
            {
                <= 100 * Megabyte => 10 * Megabyte,
                <= 500 * Megabyte => 16 * Megabyte,
                <= 2 * Gigabyte => 32 * Megabyte,
                <= 30 * Gigabyte => 64 * Megabyte,
                _ => 128 * Megabyte
            },
            DownloadStrategy.Conservative => totalSize switch
            {
                <= 8 * Megabyte => 1 * Megabyte,
                <= 100 * Megabyte => 4 * Megabyte,
                <= 500 * Megabyte => 8 * Megabyte,
                <= 2 * Gigabyte => 16 * Megabyte,
                <= 30 * Gigabyte => 32 * Megabyte,
                _ => 64 * Megabyte
            },
            DownloadStrategy.UltraAggressive => totalSize switch
            {
                <= 16 * Megabyte => 1 * Megabyte,
                <= 500 * Megabyte => 2 * Megabyte,
                <= 2 * Gigabyte => 4 * Megabyte,
                <= 10 * Gigabyte => 8 * Megabyte,
                _ => 16 * Megabyte
            },
            _ => totalSize switch
            {
                <= 10 * Megabyte => 1 * Megabyte,
                <= 100 * Megabyte => 2 * Megabyte,
                <= 500 * Megabyte => 4 * Megabyte,
                <= 2 * Gigabyte => 8 * Megabyte,
                <= 10 * Gigabyte => 16 * Megabyte,
                _ => 32 * Megabyte
            }
        };
    }
}