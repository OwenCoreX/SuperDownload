using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    /// <summary>
    /// Per-task execution tracker and work-stealing coordinator that monitors active chunks,
    /// splits slow chunks for idle workers, and signals completion once all initial and stolen chunks finish.
    /// 单任务执行追踪器与工作窃取协调器：负责追踪当前任务正在下载的活跃分块、支持空闲 Worker 从慢速分块窃取剩余区间，
    /// 并在所有初始分块与动态窃取分块全部落盘或退出后发出任务完成信号。
    /// </summary>
    public sealed class DownloadJobTracker
    {
        private readonly ConcurrentDictionary<string, ActiveChunkEntry> _activeChunks = new();
        private readonly TaskCompletionSource _completionTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private sealed record ActiveChunkEntry(Chunk Chunk, int OwnerWorkerId);

        // Initialized to 1 representing the enqueue phase; decremented by MarkEnqueueCompleted() so fast chunks cannot complete the job prematurely.
        // 初始值为 1，代表“入队阶段”本身；入队结束后调用 MarkEnqueueCompleted() 减 1，避免首批分块极快完成时计数器提前归零。
        private int _pendingChunks = 1;
        private int _nextChunkIndex;
        private int _stolenChunkCount;
        private Exception? _firstFailure;

        public DownloadTask Task { get; }
        public SafeFileHandle FileHandle { get; }
        public CancellationTokenSource TaskCts { get; }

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
        }

        public void TrackEnqueuedChunk()
        {
            Interlocked.Increment(ref _pendingChunks);
        }

        public void MarkEnqueueCompleted()
        {
            DecrementPending();
        }

        public void RegisterActiveChunk(Chunk chunk, int ownerWorkerId)
        {
            chunk.AssignedWorkerId = ownerWorkerId;
            chunk.MarkDownloading();
            _activeChunks[chunk.Uuid] = new ActiveChunkEntry(chunk, ownerWorkerId);
        }

        public void UnregisterActiveChunk(Chunk chunk)
        {
            _activeChunks.TryRemove(chunk.Uuid, out _);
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
            // 按剩余字节数从大到小筛选候选受害分块，优先帮最慢 / 剩余最多的分块分担。
            var candidates = _activeChunks.Values
                .Select(entry => (entry.Chunk, entry.OwnerWorkerId, Remaining: entry.Chunk.GetRemainingBytesSnapshot()))
                .Where(x => x.Remaining >= minThreshold)
                .OrderByDescending(x => x.Remaining);

            foreach (var (victim, victimWorkerId, _) in candidates)
            {
                if (TaskCts.IsCancellationRequested)
                {
                    return false;
                }

                if (victim.TrySplit(minRemainingPerChunk, 0, out var stolenChunk) && stolenChunk != null)
                {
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
                        VictimWorkerId: victimWorkerId,
                        VictimChunkIndex: victim.Index,
                        StolenChunkIndex: stolenChunk.Index,
                        StolenBytes: stolenChunk.TotalBytes,
                        StartByte: stolenChunk.StartByte,
                        EndByte: stolenChunk.EndByte);

                    return true;
                }
            }

            return false;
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
