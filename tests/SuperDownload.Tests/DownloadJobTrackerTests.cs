using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DownloadJobTrackerTests
{
    private const long MiB = 1024L * 1024;

    private static (DownloadJobTracker Tracker, DownloadTask Task, SafeFileHandle Handle, CancellationTokenSource Cts, string TempFile)
        CreateTracker(long totalSize = 64 * MiB, params Chunk[] initialChunks)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"SuperDownload_JobTracker_{Guid.NewGuid():N}.tmp");
        SafeFileHandle handle = File.OpenHandle(tempFile, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.DeleteOnClose);
        var cts = new CancellationTokenSource();
        var task = new DownloadTask
        {
            Url = "https://cdn.example.com/file.bin",
            DestinationPath = tempFile,
            ContentLength = totalSize,
            SupportsRange = true,
            Chunks = [.. initialChunks]
        };
        var tracker = new DownloadJobTracker(task, handle, cts);
        return (tracker, task, handle, cts, tempFile);
    }

    #region Item 10: Work Stealing Candidate Selection & Anti-Storm Guard

    [TestMethod]
    public void TryStealChunk_SkipsFreshZeroByteChunkToPreventRecursiveSplitStorm()
    {
        var freshChunk = new Chunk(0, 0, 16 * MiB - 1);
        var (tracker, _, handle, cts, _) = CreateTracker(16 * MiB, freshChunk);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            tracker.RegisterActiveChunk(freshChunk, ownerWorkerId: 1);

            // DownloadedBytes == 0 and elapsed < MinVictimAgeBeforeSteal (2s) -> must NOT steal
            bool stolen = tracker.TryStealChunk(thiefWorkerId: 2, minRemainingPerChunk: 512 * 1024, out var stolenTask, out var stealEvent);

            Assert.IsFalse(stolen);
            Assert.IsNull(stolenTask);
            Assert.IsNull(stealEvent);
            Assert.AreEqual(0, tracker.StolenChunkCount);
        }
    }

    [TestMethod]
    public void TryStealChunk_PicksChunkWithLargestRemainingBytesAndUpdatesTracker()
    {
        var smaller = new Chunk(0, 0, 4 * MiB - 1);
        var larger = new Chunk(1, 4 * MiB, 20 * MiB - 1);
        var (tracker, task, handle, cts, _) = CreateTracker(20 * MiB, smaller, larger);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            tracker.TrackEnqueuedChunk();
            tracker.RegisterActiveChunk(smaller, ownerWorkerId: 1);
            tracker.RegisterActiveChunk(larger, ownerWorkerId: 2);
            smaller.AdvanceProgress(4096);
            larger.AdvanceProgress(4096);

            bool stolen = tracker.TryStealChunk(thiefWorkerId: 3, minRemainingPerChunk: 512 * 1024, out var stolenTask, out var stealEvent);

            Assert.IsTrue(stolen);
            Assert.IsNotNull(stolenTask);
            Assert.IsNotNull(stealEvent);
            Assert.AreEqual(1, stealEvent.VictimChunkIndex);
            Assert.AreEqual(2, stealEvent.VictimWorkerId);
            Assert.AreEqual(3, stealEvent.ThiefWorkerId);
            Assert.AreEqual(2, stealEvent.StolenChunkIndex);
            Assert.AreEqual(1, tracker.StolenChunkCount);
            Assert.AreEqual(3, task.GetChunksSnapshot().Count);
            Assert.AreEqual(larger.EndByte + 1, stolenTask.Chunk.StartByte);
            Assert.AreEqual(20 * MiB - 1, stolenTask.Chunk.EndByte);
        }
    }

    [TestMethod]
    public void TryStealChunk_SkipsChunkWithActiveHedgeOrCanceledTask()
    {
        var hedgedChunk = new Chunk(0, 0, 3 * MiB - 1);
        var (tracker, _, handle, cts, _) = CreateTracker(3 * MiB, hedgedChunk);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            tracker.RegisterActiveChunk(hedgedChunk, ownerWorkerId: 1);
            hedgedChunk.AdvanceProgress(1024);

            // Acquire a hedged race on this chunk -> EndByte must stay frozen so work stealing skips it
            Assert.IsTrue(tracker.TryAcquireHedgedTask(
                racerWorkerId: 2,
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 2,
                out var hedgedWork,
                poolPerChunkAvgBps: 100 * MiB,
                maxActiveChunksForTail: 4,
                slowSpeedRatio: 0.25));
            Assert.IsNotNull(hedgedWork);

            bool stolenWhileHedged = tracker.TryStealChunk(thiefWorkerId: 3, minRemainingPerChunk: 512 * 1024, out _, out _);
            Assert.IsFalse(stolenWhileHedged);

            tracker.ReleaseHedgeAttempt(hedgedWork);

            // When TaskCts is canceled, stealing must also be rejected
            cts.Cancel();
            bool stolenAfterCancel = tracker.TryStealChunk(thiefWorkerId: 3, minRemainingPerChunk: 512 * 1024, out _, out _);
            Assert.IsFalse(stolenAfterCancel);
        }
    }

    #endregion

    #region Item 11: Endgame Hedged Race Eligibility & Copy Cap

    [TestMethod]
    public void TryAcquireHedgedTask_EnforcesTailConditionProgressOverrideSizeCapAndOwnerExclusion()
    {
        var chunks = Enumerable.Range(0, 5)
            .Select(i => new Chunk(i, i * 2 * MiB, (i + 1) * 2 * MiB - 1))
            .ToArray();
        var (tracker, _, handle, cts, _) = CreateTracker(10 * MiB, chunks);
        using (handle)
        using (cts)
        {
            for (int i = 0; i < chunks.Length; i++)
            {
                tracker.TrackEnqueuedChunk();
                tracker.RegisterActiveChunk(chunks[i], ownerWorkerId: i + 1);
            }

            // 5 active chunks > maxActiveChunksForTail (3) and no minProgressForTail -> NOT in endgame
            Assert.IsFalse(tracker.HasHedgeableStraggler(
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 2,
                poolPerChunkAvgBps: 0,
                maxActiveChunksForTail: 3,
                slowSpeedRatio: 0.25,
                minProgressForTail: null));

            // Advance 4 chunks to 100% downloaded (80%) + 5th chunk to 25% (total 85%) -> meets minProgressForTail = 0.85
            for (int i = 0; i < 4; i++)
            {
                chunks[i].AdvanceProgress(2 * MiB);
            }

            chunks[4].AdvanceProgress(512 * 1024);

            Assert.IsTrue(tracker.HasHedgeableStraggler(
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 2,
                poolPerChunkAvgBps: 100 * MiB,
                maxActiveChunksForTail: 3,
                slowSpeedRatio: 0.25,
                minProgressForTail: 0.85));

            // Owner worker (5) cannot hedge its own chunk
            Assert.IsFalse(tracker.TryAcquireHedgedTask(
                racerWorkerId: 5,
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 1,
                out var selfWork,
                poolPerChunkAvgBps: 100 * MiB,
                maxActiveChunksForTail: 3,
                slowSpeedRatio: 0.25,
                minProgressForTail: 0.85));
            Assert.IsNull(selfWork);

            // Non-owner worker (6) succeeds up to maxHedgedCopies = 1, then worker (7) is blocked
            Assert.IsTrue(tracker.TryAcquireHedgedTask(
                racerWorkerId: 6,
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 1,
                out var work1,
                poolPerChunkAvgBps: 100 * MiB,
                maxActiveChunksForTail: 3,
                slowSpeedRatio: 0.25,
                minProgressForTail: 0.85));
            Assert.IsNotNull(work1);
            Assert.AreEqual(4, work1.Chunk.Index);

            Assert.IsFalse(tracker.TryAcquireHedgedTask(
                racerWorkerId: 7,
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 1,
                out var work2,
                poolPerChunkAvgBps: 100 * MiB,
                maxActiveChunksForTail: 3,
                slowSpeedRatio: 0.25,
                minProgressForTail: 0.85));
            Assert.IsNull(work2);

            tracker.ReleaseHedgeAttempt(work1);
        }
    }

    [TestMethod]
    public void HasHedgeableStraggler_RejectsChunksLargerThan4MiBOrUnderTriggerDelay()
    {
        var oversized = new Chunk(0, 0, 4 * MiB); // 4 MiB + 1 byte
        var (tracker, _, handle, cts, _) = CreateTracker(4 * MiB + 1, oversized);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            tracker.RegisterActiveChunk(oversized, ownerWorkerId: 1);

            Assert.IsFalse(tracker.HasHedgeableStraggler(
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 2));

            // Advance 1 byte -> remaining is now exactly 4 MiB (eligible), but large triggerDelay still blocks it
            oversized.AdvanceProgress(1);
            Assert.IsFalse(tracker.HasHedgeableStraggler(
                triggerDelay: TimeSpan.FromMinutes(1),
                maxHedgedCopies: 2));

            Assert.IsTrue(tracker.HasHedgeableStraggler(
                triggerDelay: TimeSpan.Zero,
                maxHedgedCopies: 2));
        }
    }

    #endregion

    #region Item 12: Winner Uniqueness & Safe RaceCts Disposal

    [TestMethod]
    public void TryCompleteByHedge_WinsExclusivelyCancelsRaceTokenAndBlocksOriginalClaim()
    {
        var chunk = new Chunk(0, 0, 2 * MiB - 1);
        var (tracker, _, handle, cts, _) = CreateTracker(2 * MiB, chunk);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            CancellationToken raceToken = tracker.RegisterActiveChunk(chunk, ownerWorkerId: 1);

            Assert.IsTrue(tracker.TryAcquireHedgedTask(2, TimeSpan.Zero, maxHedgedCopies: 2, out var hedge1));
            Assert.IsTrue(tracker.TryAcquireHedgedTask(3, TimeSpan.Zero, maxHedgedCopies: 2, out var hedge2));
            Assert.IsNotNull(hedge1);
            Assert.IsNotNull(hedge2);
            Assert.IsFalse(raceToken.IsCancellationRequested);

            // First hedged racer claims win
            Assert.IsTrue(tracker.TryCompleteByHedge(hedge1));
            Assert.IsTrue(chunk.IsCompleted);
            Assert.IsTrue(raceToken.IsCancellationRequested);

            // Second hedged racer and original worker must both lose
            Assert.IsFalse(tracker.TryCompleteByHedge(hedge2));
            Assert.IsFalse(tracker.TryClaimOriginalCompletion(chunk));

            // Unregister BEFORE releasing hedges must not cause ObjectDisposedException
            tracker.CompleteChunk(chunk);
            tracker.ReleaseHedgeAttempt(hedge1);
            tracker.ReleaseHedgeAttempt(hedge2);
        }
    }

    [TestMethod]
    public void TryClaimOriginalCompletion_WinsExclusivelyAndSafeDisposalInReverseOrder()
    {
        var chunk = new Chunk(0, 0, 2 * MiB - 1);
        var (tracker, _, handle, cts, _) = CreateTracker(2 * MiB, chunk);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            CancellationToken raceToken = tracker.RegisterActiveChunk(chunk, ownerWorkerId: 1);

            Assert.IsTrue(tracker.TryAcquireHedgedTask(2, TimeSpan.Zero, maxHedgedCopies: 2, out var hedge));
            Assert.IsNotNull(hedge);

            // Original worker claims win first
            Assert.IsTrue(tracker.TryClaimOriginalCompletion(chunk));
            Assert.IsTrue(raceToken.IsCancellationRequested);
            Assert.IsFalse(tracker.TryCompleteByHedge(hedge));

            // Release hedge BEFORE unregistering chunk must also dispose cleanly without exceptions
            tracker.ReleaseHedgeAttempt(hedge);
            tracker.CompleteChunk(chunk);
        }
    }

    [TestMethod]
    public async Task WinnerClaim_ConcurrentOriginalAndHedgedRacers_ExactlyOneWins()
    {
        var chunk = new Chunk(0, 0, 2 * MiB - 1);
        var (tracker, _, handle, cts, _) = CreateTracker(2 * MiB, chunk);
        using (handle)
        using (cts)
        {
            tracker.TrackEnqueuedChunk();
            tracker.RegisterActiveChunk(chunk, ownerWorkerId: 1);

            var hedges = new List<HedgedChunkWork>();
            for (int r = 2; r <= 5; r++)
            {
                Assert.IsTrue(tracker.TryAcquireHedgedTask(r, TimeSpan.Zero, maxHedgedCopies: 4, out var work));
                hedges.Add(work!);
            }

            using var gate = new ManualResetEventSlim(false);
            int winners = 0;

            var tasks = new List<Task>
            {
                Task.Run(() =>
                {
                    gate.Wait();
                    if (tracker.TryClaimOriginalCompletion(chunk))
                    {
                        Interlocked.Increment(ref winners);
                    }
                })
            };

            foreach (var h in hedges)
            {
                HedgedChunkWork local = h;
                tasks.Add(Task.Run(() =>
                {
                    gate.Wait();
                    if (tracker.TryCompleteByHedge(local))
                    {
                        Interlocked.Increment(ref winners);
                    }
                }));
            }

            gate.Set();
            await Task.WhenAll(tasks);

            Assert.AreEqual(1, winners);

            foreach (var h in hedges)
            {
                tracker.ReleaseHedgeAttempt(h);
            }

            tracker.CompleteChunk(chunk);
        }
    }

    #endregion
}
