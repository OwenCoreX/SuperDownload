using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ChunkingTests
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * 1024 * 1024;

    #region Item 6: AdaptiveMicroChunkingStrategy Gradients & Contiguous Range Coverage

    [TestMethod]
    public void AdaptiveMicroChunkingStrategy_InvalidConstructorBounds_ThrowArgumentOutOfRangeException()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            new AdaptiveMicroChunkingStrategy(minChunkSize: 0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            new AdaptiveMicroChunkingStrategy(minChunkSize: -1));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            new AdaptiveMicroChunkingStrategy(minChunkSize: 4 * MiB, maxChunkSize: 2 * MiB));
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(0L)]
    [DataRow(-100L)]
    public void CreateChunksList_NullOrNonPositiveTotalSize_ReturnsEmptyList(long? totalSize)
    {
        var strategy = new AdaptiveMicroChunkingStrategy();

        List<Chunk> chunks = strategy.CreateChunksList(totalSize);

        Assert.AreEqual(0, chunks.Count);
    }

    [TestMethod]
    public void CreateChunksList_SingleByteFile_ProducesExactSingleChunk()
    {
        var strategy = new AdaptiveMicroChunkingStrategy(strategy: DownloadStrategy.Conservative);

        List<Chunk> chunks = strategy.CreateChunksList(1);

        Assert.AreEqual(1, chunks.Count);
        Assert.AreEqual(0, chunks[0].Index);
        Assert.AreEqual(0L, chunks[0].StartByte);
        Assert.AreEqual(0L, chunks[0].EndByte);
        Assert.AreEqual(1L, chunks[0].TotalBytes);
        Assert.AreEqual(1L, strategy.LastChunkSize);
    }

    [DataTestMethod]
    // UltraConservative: <=100M:10M, <=500M:16M, <=2G:32M, <=30G:64M, >30G:128M
    [DataRow(DownloadStrategy.UltraConservative, 100 * MiB, 10 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 100 * MiB + 1, 16 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 500 * MiB, 16 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 500 * MiB + 1, 32 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 2 * GiB, 32 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 2 * GiB + 1, 64 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 30 * GiB, 64 * MiB)]
    [DataRow(DownloadStrategy.UltraConservative, 30 * GiB + 1, 128 * MiB)]
    // Conservative: <=8M:1M, <=100M:4M, <=500M:8M, <=2G:16M, <=30G:32M, >30G:64M
    [DataRow(DownloadStrategy.Conservative, 8 * MiB, 1 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 8 * MiB + 1, 4 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 100 * MiB, 4 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 100 * MiB + 1, 8 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 500 * MiB, 8 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 500 * MiB + 1, 16 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 2 * GiB, 16 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 2 * GiB + 1, 32 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 30 * GiB, 32 * MiB)]
    [DataRow(DownloadStrategy.Conservative, 30 * GiB + 1, 64 * MiB)]
    // Aggressive (default branch): <=10M:1M, <=100M:2M, <=500M:4M, <=2G:8M, <=10G:16M, >10G:32M
    [DataRow(DownloadStrategy.Aggressive, 10 * MiB, 1 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 10 * MiB + 1, 2 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 100 * MiB, 2 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 100 * MiB + 1, 4 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 500 * MiB, 4 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 500 * MiB + 1, 8 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 2 * GiB, 8 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 2 * GiB + 1, 16 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 10 * GiB, 16 * MiB)]
    [DataRow(DownloadStrategy.Aggressive, 10 * GiB + 1, 32 * MiB)]
    // UltraAggressive: <=16M:1M, <=500M:2M, <=2G:4M, <=10G:8M, >10G:16M
    [DataRow(DownloadStrategy.UltraAggressive, 16 * MiB, 1 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 16 * MiB + 1, 2 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 500 * MiB, 2 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 500 * MiB + 1, 4 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 2 * GiB, 4 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 2 * GiB + 1, 8 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 10 * GiB, 8 * MiB)]
    [DataRow(DownloadStrategy.UltraAggressive, 10 * GiB + 1, 16 * MiB)]
    public void CreateChunksList_StrategySizeGradients_ProduceExactChunkSizeAndContiguousCoverage(
        DownloadStrategy tier,
        long totalSize,
        long expectedChunkSize)
    {
        var strategy = new AdaptiveMicroChunkingStrategy(strategy: tier);

        List<Chunk> chunks = strategy.CreateChunksList(totalSize);

        Assert.AreEqual(expectedChunkSize, strategy.ChunkSize);
        Assert.IsTrue(chunks.Count > 0);
        Assert.AreEqual(0L, chunks[0].StartByte);
        Assert.AreEqual(totalSize - 1, chunks[^1].EndByte);
        Assert.AreEqual(chunks[^1].TotalBytes, strategy.LastChunkSize);

        long expectedStart = 0;
        long totalCovered = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            Chunk chunk = chunks[i];
            Assert.AreEqual(i, chunk.Index);
            Assert.AreEqual(expectedStart, chunk.StartByte);
            Assert.IsTrue(chunk.EndByte >= chunk.StartByte);
            if (i < chunks.Count - 1)
            {
                Assert.AreEqual(expectedChunkSize, chunk.TotalBytes);
            }
            else
            {
                Assert.IsTrue(chunk.TotalBytes > 0 && chunk.TotalBytes <= expectedChunkSize);
            }

            expectedStart = chunk.EndByte + 1;
            totalCovered += chunk.TotalBytes;
        }

        Assert.AreEqual(totalSize, totalCovered);
    }

    #endregion

    #region Item 9: Chunk.TrySplit Seamlessness & Concurrency Safety

    [DataTestMethod]
    [DataRow(ChunkState.Pending)]
    [DataRow(ChunkState.Completed)]
    [DataRow(ChunkState.Failed)]
    public void TrySplit_WhenNotDownloading_ReturnsFalseWithoutMutatingRange(ChunkState state)
    {
        var chunk = new Chunk(0, 0, 10 * MiB - 1) { State = state };
        long originalEnd = chunk.EndByte;

        bool split = chunk.TrySplit(minRemainingPerChunk: 512 * 1024, newChunkIndex: 1, out Chunk? stolen);

        Assert.IsFalse(split);
        Assert.IsNull(stolen);
        Assert.AreEqual(originalEnd, chunk.EndByte);
    }

    [TestMethod]
    public void TrySplit_NonPositiveMinRemaining_ReturnsFalse()
    {
        var chunk = new Chunk(0, 0, 4 * MiB - 1);
        chunk.MarkDownloading();

        Assert.IsFalse(chunk.TrySplit(0, 1, out Chunk? stolenZero));
        Assert.IsNull(stolenZero);

        Assert.IsFalse(chunk.TrySplit(-1024, 1, out Chunk? stolenNeg));
        Assert.IsNull(stolenNeg);
    }

    [TestMethod]
    public void TrySplit_ExactThresholdBoundariesAndETagInheritance()
    {
        const long minRemaining = 1000;

        // Remaining = 2 * minRemaining - 1 -> rejected
        var tooSmall = new Chunk(0, 0, 2 * minRemaining - 2);
        tooSmall.MarkDownloading();
        Assert.IsFalse(tooSmall.TrySplit(minRemaining, 1, out Chunk? notStolen));
        Assert.IsNull(notStolen);

        // Remaining = 2 * minRemaining -> accepted, exact half split
        var exact = new Chunk(0, 100, 100 + 2 * minRemaining - 1) { ETag = "\"etag-v1\"" };
        exact.MarkDownloading();
        Assert.IsTrue(exact.TrySplit(minRemaining, 7, out Chunk? stolenExact));
        Assert.IsNotNull(stolenExact);
        Assert.AreEqual(7, stolenExact.Index);
        Assert.AreEqual("\"etag-v1\"", stolenExact.ETag);
        Assert.AreEqual(exact.EndByte + 1, stolenExact.StartByte);
        Assert.AreEqual(100 + 2 * minRemaining - 1, stolenExact.EndByte);
        Assert.AreEqual(minRemaining, exact.RemainingBytes);
        Assert.AreEqual(minRemaining, stolenExact.TotalBytes);

        // Odd remaining = 2 * minRemaining + 1 after partial progress -> seamless conservation
        var odd = new Chunk(0, 0, 2500);
        odd.MarkDownloading();
        odd.AdvanceProgress(500); // remaining = 2001
        long remainingBefore = odd.RemainingBytes;
        long originalEnd = odd.EndByte;

        Assert.IsTrue(odd.TrySplit(minRemaining, 8, out Chunk? stolenOdd));
        Assert.IsNotNull(stolenOdd);
        Assert.AreEqual(odd.EndByte + 1, stolenOdd.StartByte);
        Assert.AreEqual(originalEnd, stolenOdd.EndByte);
        Assert.AreEqual(remainingBefore, odd.RemainingBytes + stolenOdd.TotalBytes);
    }

    [TestMethod]
    public async Task TrySplit_ConcurrentWithAdvanceProgress_PreservesContiguousNonOverlappingRanges()
    {
        const long totalSize = 64 * MiB;
        const long minRemaining = 64 * 1024;
        var rootChunk = new Chunk(0, 0, totalSize - 1);
        rootChunk.MarkDownloading();

        var stolenChunks = new ConcurrentBag<Chunk>();
        int nextIndex = 0;

        Task writerTask = Task.Run(() =>
        {
            while (!rootChunk.IsCompleted)
            {
                rootChunk.AdvanceProgress(4096);
            }
        });

        Task[] thiefTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!rootChunk.IsCompleted)
            {
                if (rootChunk.TrySplit(minRemaining, Interlocked.Increment(ref nextIndex), out Chunk? stolen) &&
                    stolen != null)
                {
                    stolenChunks.Add(stolen);
                }
            }
        })).ToArray();

        await Task.WhenAll(thiefTasks.Append(writerTask));

        // Verify all resulting chunks (root + all stolen) tile [0, totalSize - 1] with zero gaps and zero overlaps.
        List<Chunk> allChunks = [rootChunk, .. stolenChunks];
        allChunks.Sort((a, b) => a.StartByte.CompareTo(b.StartByte));

        Assert.AreEqual(0L, allChunks[0].StartByte);
        Assert.AreEqual(totalSize - 1, allChunks[^1].EndByte);

        long expectedStart = 0;
        long totalCovered = 0;
        foreach (Chunk chunk in allChunks)
        {
            Assert.AreEqual(expectedStart, chunk.StartByte, $"Gap or overlap detected at chunk #{chunk.Index}.");
            Assert.IsTrue(chunk.EndByte >= chunk.StartByte);
            expectedStart = chunk.EndByte + 1;
            totalCovered += chunk.TotalBytes;
        }

        Assert.AreEqual(totalSize, totalCovered);
        Assert.AreEqual(rootChunk.TotalBytes, rootChunk.DownloadedBytes);
    }

    #endregion
}
