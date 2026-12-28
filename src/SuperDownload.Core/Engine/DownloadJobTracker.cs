using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    /// <summary>
    /// Work item representing a hedged backup request racing an active slow tail chunk.
    /// 表示针对活跃慢速尾块发起的对冲备份竞速工单。
    /// </summary>
    public sealed record HedgedChunkWork(
        string Url,
        Chunk Chunk,
        long StartOffset,
        long EndByte,
        SafeFileHandle FileHandle,
        DownloadJobTracker.ActiveChunkEntry Entry,
        int OriginalWorkerId,
        DownloadJobTracker JobTracker);

    /// <summary>
    /// Per-task execution tracker, work-stealing coordinator, and hedged-race coordinator that monitors active chunks,
    /// splits slow chunks for idle workers, coordinates endgame hedged backup races, and signals completion once all chunks finish.
    /// 单任务执行追踪器、工作窃取与对冲竞速协调器：负责追踪当前任务正在下载的活跃分块、支持空闲 Worker 从慢速分块窃取剩余区间、
    /// 协调收尾阶段的对冲备份竞速，并在所有初始分块与动态窃取分块全部落盘或退出后发出任务完成信号。
    /// </summary>
    public sealed class DownloadJobTracker
    {
        private const long MaxHedgeChunkBytes = 4L * 1024 * 1024;
        private const int TailOnlyMaxActiveChunks = 4;
        private const double HedgeSlowSpeedRatio = 0.25;
        private static readonly TimeSpan MinVictimAgeBeforeSteal = TimeSpan.FromSeconds(2);

        private readonly ConcurrentDictionary<string, ActiveChunkEntry> _activeChunks = new();
        private readonly TaskCompletionSource _completionTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public sealed class ActiveChunkEntry
        {
            private int _unregistered;
            private int _raceCtsDisposed;

            public Chunk Chunk { get; }
            public int OwnerWorkerId { get; }
            public long StartedTimestamp { get; }
            public CancellationTokenSource RaceCts { get; }
            public CancellationToken RaceToken { get; }
            public object SyncRoot { get; } = new();
            public int ActiveHedgeCount;
            public int WinnerClaimed;
            public string? CurrentUrl;

            public ActiveChunkEntry(Chunk chunk, int ownerWorkerId, CancellationToken taskToken)
            {
                Chunk = chunk;
                OwnerWorkerId = ownerWorkerId;
                StartedTimestamp = Stopwatch.GetTimestamp();
                RaceCts = CancellationTokenSource.CreateLinkedTokenSource(taskToken);
                RaceToken = RaceCts.Token;
            }

            public bool IsUnregistered => Volatile.Read(ref _unregistered) != 0;

            public void CancelRace()
            {
                try
                {
                    RaceCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore already-disposed CancellationTokenSource.
                    // 忽略已释放的 CTS。
                }
            }

            public void MarkUnregistered()
            {
                Interlocked.Exchange(ref _unregistered, 1);
                CancelRace();
                TryDisposeRaceCts();
            }

            public void TryDisposeRaceCts()
            {
                if (Volatile.Read(ref _unregistered) != 0 &&
                    Volatile.Read(ref ActiveHedgeCount) == 0 &&
                    Interlocked.CompareExchange(ref _raceCtsDisposed, 1, 0) == 0)
                {
                    try
                    {
                        RaceCts.Dispose();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Ignore already-disposed CancellationTokenSource.
                        // 忽略已释放的 CTS。
                    }
                }
            }
        }

        // Initialized to 1 representing the enqueue phase; decremented by MarkEnqueueCompleted() so fast chunks cannot complete the job prematurely.
        // 初始值为 1，代表“入队阶段”本身；入队结束后调用 MarkEnqueueCompleted() 减 1，避免首批分块极快完成时计数器提前归零。
        private int _pendingChunks = 1;
        private int _nextChunkIndex;
        private int _stolenChunkCount;
        private Exception? _firstFailure;

        public DownloadTask Task { get; }
        public SafeFileHandle FileHandle { get; }
        public CancellationTokenSource TaskCts { get; }
        public MirrorSourceManager? MirrorManager { get; }

        /// <summary>
        /// Number of chunks dynamically created via work stealing during this download.
        /// 本次下载中通过工作窃取动态拆分出的分块数量。
        /// </summary>
        public int StolenChunkCount => Volatile.Read(ref _stolenChunkCount);

        public Task CompletionTask => _completionTcs.Task;

        public DownloadJobTracker(DownloadTask task, SafeFileHandle fileHandle, CancellationTokenSource taskCts)
        {
            Task = task ?? throw new ArgumentNullException(nameof(task));
            FileHandle = fileHandle ?? throw new ArgumentNullException(nameof(fileHandle));
            TaskCts = taskCts ?? throw new ArgumentNullException(nameof(taskCts));
            _nextChunkIndex = (task.Chunks?.Count ?? 0) - 1;

            if (task.MirrorUrls is { Count: > 0 } && !string.IsNullOrWhiteSpace(task.Url))
            {
                var manager = new MirrorSourceManager(task.Url, task.MirrorUrls);
                if (manager.HasMirrors)
                {
                    MirrorManager = manager;
                }
            }
        }

        public void TrackEnqueuedChunk()
        {
            Interlocked.Increment(ref _pendingChunks);
        }

        public void MarkEnqueueCompleted()
        {
            DecrementPending();
        }

        public CancellationToken RegisterActiveChunk(Chunk chunk, int ownerWorkerId)
        {
            chunk.AssignedWorkerId = ownerWorkerId;
            chunk.MarkDownloading();
            var entry = new ActiveChunkEntry(chunk, ownerWorkerId, TaskCts.Token);
            if (_activeChunks.TryGetValue(chunk.Uuid, out var previous))
            {
                previous.MarkUnregistered();
            }

            _activeChunks[chunk.Uuid] = entry;
            return entry.RaceToken;
        }

        public void SetActiveChunkUrl(Chunk chunk, string url)
        {
            if (_activeChunks.TryGetValue(chunk.Uuid, out var entry))
            {
                Volatile.Write(ref entry.CurrentUrl, url);
            }
        }

        public void UnregisterActiveChunk(Chunk chunk)
        {
            if (_activeChunks.TryRemove(chunk.Uuid, out var entry))
            {
                entry.MarkUnregistered();
            }
        }

        public void CompleteChunk(Chunk chunk)
        {
            UnregisterActiveChunk(chunk);
            DecrementPending();
        }

        public void CancelChunk(Chunk chunk)
        {
            UnregisterActiveChunk(chunk);
            DecrementPending();
        }

        public void FailChunk(Chunk chunk, Exception exception)
        {
            chunk.MarkFailed(exception.Message);
            UnregisterActiveChunk(chunk);

            if (Interlocked.CompareExchange(ref _firstFailure, exception, null) == null)
            {
                try
                {
                    TaskCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore already-disposed CancellationTokenSource.
                    // 忽略已释放的 CTS。
                }
            }

            DecrementPending();
        }

        /// <summary>
        /// Finds the active chunk with the most remaining bytes and atomically steals its trailing half.
        /// 从当前任务的活跃分块中寻找剩余字节最多的分块，尝试原子窃取其后半段未下载区间。
        /// </summary>
        public bool TryStealChunk(
            int thiefWorkerId,
            long minRemainingPerChunk,
            out DownloadChunkTask? stolenTask,
            out WorkStealEventArgs? stealEvent)
        {
            stolenTask = null;
            stealEvent = null;

            if (TaskCts.IsCancellationRequested || _activeChunks.IsEmpty)
            {
                return false;
            }

            long minThreshold = minRemainingPerChunk * 2;

            // Sort candidate victim chunks by remaining bytes descending to prioritize helping the slowest/largest chunk.
            // Skip chunks currently participating in a hedged race so EndByte never mutates mid-race,
            // and skip freshly registered chunks with 0 downloaded bytes (under grace period) to prevent recursive split storms.
            // 按剩余字节数从大到小筛选候选受害分块，优先帮最慢 / 剩余最多的分块分担；跳过正在进行对冲竞速的分块以确保右边界稳定，
            // 并跳过刚启动且尚未收到首字节的新分块，避免空闲线程在同一毫秒内连续递归切片引发请求风暴。
            var candidates = _activeChunks.Values
                .Where(entry =>
                    !entry.IsUnregistered &&
                    Volatile.Read(ref entry.ActiveHedgeCount) == 0 &&
                    Volatile.Read(ref entry.WinnerClaimed) == 0 &&
                    (entry.Chunk.DownloadedBytes > 0 || Stopwatch.GetElapsedTime(entry.StartedTimestamp) >= MinVictimAgeBeforeSteal))
                .Select(entry => (Entry: entry, Remaining: entry.Chunk.GetRemainingBytesSnapshot()))
                .Where(x => x.Remaining >= minThreshold)
                .OrderByDescending(x => x.Remaining);

            foreach (var (entry, _) in candidates)
            {
                if (TaskCts.IsCancellationRequested)
                {
                    return false;
                }

                Chunk? stolenChunk = null;
                lock (entry.SyncRoot)
                {
                    if (entry.IsUnregistered ||
                        Volatile.Read(ref entry.ActiveHedgeCount) > 0 ||
                        Volatile.Read(ref entry.WinnerClaimed) != 0)
                    {
                        continue;
                    }

                    if (!entry.Chunk.TrySplit(minRemainingPerChunk, 0, out stolenChunk) || stolenChunk == null)
                    {
                        continue;
                    }
                }

                stolenChunk.Index = Interlocked.Increment(ref _nextChunkIndex);

                // Increment pending count while victim is still active (_pendingChunks >= 1) so the counter cannot prematurely reach 0.
                // 必须在 victim 仍在执行中（_pendingChunks >= 1）时先递增计数，确保计数器不会提前归零。
                Interlocked.Increment(ref _pendingChunks);
                Interlocked.Increment(ref _stolenChunkCount);
                Task.AddChunk(stolenChunk);

                stolenTask = new DownloadChunkTask(
                    Url: Task.Url,
                    Chunk: stolenChunk,
                    FileHandle: FileHandle,
                    CancellationToken: TaskCts.Token,
                    Completion: null,
                    JobTracker: this);

                stealEvent = new WorkStealEventArgs(
                    ThiefWorkerId: thiefWorkerId,
                    VictimWorkerId: entry.OwnerWorkerId,
                    VictimChunkIndex: entry.Chunk.Index,
                    StolenChunkIndex: stolenChunk.Index,
                    StolenBytes: stolenChunk.TotalBytes,
                    StartByte: stolenChunk.StartByte,
                    EndByte: stolenChunk.EndByte);

                return true;
            }

            return false;
        }

        /// <summary>
        /// Checks whether any active chunk qualifies as a slow tail straggler eligible for a hedged backup request.
        /// 检查当前是否存在符合对冲备份竞速条件的慢速尾块（仅在收尾阶段活跃分块较少且明显落后于均速时触发）。
        /// </summary>
        public bool HasHedgeableStraggler(
            TimeSpan triggerDelay,
            int maxHedgedCopies,
            double poolPerChunkAvgBps = 0,
            int maxActiveChunksForTail = TailOnlyMaxActiveChunks,
            double slowSpeedRatio = HedgeSlowSpeedRatio,
            double? minProgressForTail = null)
        {
            if (TaskCts.IsCancellationRequested ||
                _activeChunks.IsEmpty ||
                maxHedgedCopies <= 0 ||
                !IsInHedgeEndgame(maxActiveChunksForTail, minProgressForTail))
            {
                return false;
            }

            foreach (var entry in _activeChunks.Values)
            {
                if (IsChunkHedgeEligible(entry, triggerDelay, maxHedgedCopies, poolPerChunkAvgBps, slowSpeedRatio))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Attempts to acquire a hedged backup race assignment for a slow tail straggler chunk.
        /// 尝试为慢速尾块获取一份对冲备份竞速任务。
        /// </summary>
        public bool TryAcquireHedgedTask(
            int racerWorkerId,
            TimeSpan triggerDelay,
            int maxHedgedCopies,
            out HedgedChunkWork? work,
            double poolPerChunkAvgBps = 0,
            int maxActiveChunksForTail = TailOnlyMaxActiveChunks,
            double slowSpeedRatio = HedgeSlowSpeedRatio,
            double? minProgressForTail = null)
        {
            work = null;

            if (TaskCts.IsCancellationRequested ||
                _activeChunks.IsEmpty ||
                maxHedgedCopies <= 0 ||
                !IsInHedgeEndgame(maxActiveChunksForTail, minProgressForTail))
            {
                return false;
            }

            var candidates = _activeChunks.Values
                .Where(entry =>
                    entry.OwnerWorkerId != racerWorkerId &&
                    IsChunkHedgeEligible(entry, triggerDelay, maxHedgedCopies, poolPerChunkAvgBps, slowSpeedRatio))
                .OrderBy(entry => entry.StartedTimestamp);

            foreach (var entry in candidates)
            {
                if (TaskCts.IsCancellationRequested)
                {
                    return false;
                }

                lock (entry.SyncRoot)
                {
                    int newCount = Interlocked.Increment(ref entry.ActiveHedgeCount);
                    if (entry.IsUnregistered ||
                        Volatile.Read(ref entry.WinnerClaimed) != 0 ||
                        newCount > maxHedgedCopies)
                    {
                        Interlocked.Decrement(ref entry.ActiveHedgeCount);
                        entry.TryDisposeRaceCts();
                        continue;
                    }

                    entry.Chunk.GetRangeSnapshot(out long startOffset, out long endByte);
                    long remaining = endByte - startOffset + 1;
                    if (remaining <= 0 || remaining > MaxHedgeChunkBytes || entry.Chunk.IsCompleted)
                    {
                        Interlocked.Decrement(ref entry.ActiveHedgeCount);
                        entry.TryDisposeRaceCts();
                        continue;
                    }

                    work = new HedgedChunkWork(
                        Url: Task.Url,
                        Chunk: entry.Chunk,
                        StartOffset: startOffset,
                        EndByte: endByte,
                        FileHandle: FileHandle,
                        Entry: entry,
                        OriginalWorkerId: entry.OwnerWorkerId,
                        JobTracker: this);
                    return true;
                }
            }

            return false;
        }

        private bool IsInHedgeEndgame(int maxActiveChunksForTail, double? minProgressForTail)
        {
            if (_activeChunks.Count <= maxActiveChunksForTail)
            {
                return true;
            }

            if (minProgressForTail is double threshold and > 0 and <= 1.0 &&
                Task.TotalBytes > 0)
            {
                double progress = (double)Task.DownloadBytes / Task.TotalBytes;
                return progress >= threshold;
            }

            return false;
        }

        private static bool IsChunkHedgeEligible(
            ActiveChunkEntry entry,
            TimeSpan triggerDelay,
            int maxHedgedCopies,
            double poolPerChunkAvgBps,
            double slowSpeedRatio)
        {
            if (entry.IsUnregistered ||
                Volatile.Read(ref entry.WinnerClaimed) != 0 ||
                Volatile.Read(ref entry.ActiveHedgeCount) >= maxHedgedCopies)
            {
                return false;
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(entry.StartedTimestamp);
            if (elapsed < triggerDelay)
            {
                return false;
            }

            long remaining = entry.Chunk.GetRemainingBytesSnapshot();
            if (remaining <= 0 || remaining > MaxHedgeChunkBytes)
            {
                return false;
            }

            // Always allow hedging if the chunk hasn't received any bytes yet after triggerDelay;
            // otherwise require it to be significantly slower than the pool's per-chunk average speed.
            long downloaded = entry.Chunk.DownloadedBytes;
            if (downloaded <= 0)
            {
                return true;
            }

            if (poolPerChunkAvgBps > 0 && elapsed.TotalSeconds > 0.1)
            {
                double chunkAvgBps = downloaded / elapsed.TotalSeconds;
                return chunkAvgBps < poolPerChunkAvgBps * slowSpeedRatio;
            }

            return true;
        }

        /// <summary>
        /// Atomically claims completion of a chunk on behalf of a winning hedged racer and cancels the slow original worker.
        /// 由获胜的对冲竞速 Worker 原子认领分块完成权，并立即取消慢速原 Worker。
        /// </summary>
        public bool TryCompleteByHedge(HedgedChunkWork work)
        {
            ArgumentNullException.ThrowIfNull(work);

            if (Interlocked.CompareExchange(ref work.Entry.WinnerClaimed, 1, 0) != 0)
            {
                return false;
            }

            work.Chunk.MarkCompleted();
            work.Entry.CancelRace();
            return true;
        }

        /// <summary>
        /// Atomically claims completion of a chunk on behalf of the original worker and cancels any in-flight hedged racers.
        /// 由原 Worker 原子认领分块完成权，并立即取消所有在途的对冲竞速 Worker。
        /// </summary>
        public bool TryClaimOriginalCompletion(Chunk chunk)
        {
            ArgumentNullException.ThrowIfNull(chunk);

            if (!_activeChunks.TryGetValue(chunk.Uuid, out var entry))
            {
                return true;
            }

            if (Interlocked.CompareExchange(ref entry.WinnerClaimed, 1, 0) != 0)
            {
                return false;
            }

            entry.CancelRace();
            return true;
        }

        /// <summary>
        /// Finds the active chunk with the largest remaining byte count (tail straggler) for scheduler telemetry.
        /// 查找当前活跃分块中剩余字节最多的慢速尾块，用于调度器遥测展示。
        /// </summary>
        public (int? ChunkIndex, long RemainingBytes) GetSlowestActiveChunkSnapshot()
        {
            if (_activeChunks.IsEmpty)
            {
                return (null, 0L);
            }

            int? slowestIndex = null;
            long maxRemaining = -1;
            long oldestStart = long.MaxValue;

            foreach (var entry in _activeChunks.Values)
            {
                if (entry.IsUnregistered)
                {
                    continue;
                }

                long remaining = entry.Chunk.GetRemainingBytesSnapshot();
                if (remaining <= 0)
                {
                    continue;
                }

                if (remaining > maxRemaining || (remaining == maxRemaining && entry.StartedTimestamp < oldestStart))
                {
                    maxRemaining = remaining;
                    oldestStart = entry.StartedTimestamp;
                    slowestIndex = entry.Chunk.Index;
                }
            }

            return slowestIndex.HasValue ? (slowestIndex, maxRemaining) : (null, 0L);
        }

        /// <summary>
        /// Releases an active hedged attempt count and disposes the race CTS if the chunk has already unregistered.
        /// 释放对冲竞速计数，并在原分块已注销时安全释放竞速 CTS。
        /// </summary>
        public void ReleaseHedgeAttempt(HedgedChunkWork work)
        {
            ArgumentNullException.ThrowIfNull(work);

            Interlocked.Decrement(ref work.Entry.ActiveHedgeCount);
            work.Entry.TryDisposeRaceCts();
        }

        private void DecrementPending()
        {
            if (Interlocked.Decrement(ref _pendingChunks) != 0)
            {
                return;
            }

            if (_firstFailure != null)
            {
                _completionTcs.TrySetException(_firstFailure);
            }
            else if (TaskCts.IsCancellationRequested)
            {
                _completionTcs.TrySetCanceled(TaskCts.Token);
            }
            else
            {
                _completionTcs.TrySetResult();
            }
        }
    }
}
