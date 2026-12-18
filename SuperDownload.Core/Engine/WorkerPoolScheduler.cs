using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public enum AdaptiveScalingPhase
    {
        Disabled = 0,
        SlowStart = 1,
        Probing = 2,
        Locked = 3,
        Throttled = 4
    }

    public sealed record SchedulerTelemetrySnapshot(
        int QueuedChunkCount,
        long ActiveBufferBytes,
        int BufferSize,
        double FastestWorkerBps,
        double SlowestWorkerBps,
        int? SlowestActiveChunkIndex,
        long SlowestActiveChunkRemainingBytes,
        int ConfiguredWorkers,
        int EffectiveMaxWorkers,
        int MaxAdaptiveWorkers,
        AdaptiveScalingPhase AdaptivePhase);

    public class WorkerPoolScheduler : IAsyncDisposable
    {
        private static readonly TimeSpan SlowStartStepInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan AdaptiveProbeInterval = TimeSpan.FromSeconds(4.5);
        private const int WorkerStepSize = 4;
        private const double AdaptiveImprovementThreshold = 1.05;

        private readonly HttpClient _httpClient;
        private readonly int _configuredWorkers;
        private readonly int _maxAdaptiveWorkers;
        private readonly int _maxPoolCapacity;
        private readonly int _slowStartThreshold;
        private readonly int _bufferSize;
        private readonly object _workerPoolLock = new();
        private readonly List<Task> _workerTasks;
        private readonly WorkerMetricSlot[] _workerMetrics;
        private readonly Channel<DownloadChunkTask> _channel;
        private readonly CancellationTokenSource _cancellationTokenSource = new();
        private readonly DownloadOption _downloadOption;
        private readonly ILogger<WorkerPoolScheduler> _logger;
        private readonly DownloadDiagnostics _diagnostics;
        private readonly TokenBucketRateLimiter _rateLimiter;
        private readonly long _effectiveMinStealChunkSize;
        private readonly int _maxWorkStealConcurrency;

        private readonly ConcurrentDictionary<string, DownloadJobTracker> _activeJobs = new();
        private readonly ConcurrentDictionary<int, byte> _reportedFirstResponses = new();
        private readonly object _signalLock = new();
        private TaskCompletionSource _workSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _throttleLock = new();
        private TaskCompletionSource _slotSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _snapshotLock = new();
        private readonly Queue<long> _recentResetTimestamps = new();
        private long _lastBurstThrottleTimestamp;
        private long _lastThrottleEventTimestamp;
        private int _successesSinceThrottle;
        private int _effectiveMaxWorkers;
        private int _spawnedWorkerCount;
        private int _adaptivePhase;
        private long _lastAdaptiveEvalTimestamp;
        private bool _probeInFlight;
        private double _probeBaselineBps;
        private int _probePreviousWorkers;
        private int _activeTransfers;
        private long _rateLimitCooldownUntilTicks;
        private int _activeWorkers;
        private int _serverHintCaptured;
        private long _lastThroughputSampleTimestamp;
        private double _lastFastestWorkerBps;
        private double _lastSlowestWorkerBps;
        private int _disposed;

        /// <summary>
        /// Current effective worker pool size (reflects slow-start ramp-up and adaptive scaling).
        /// 调度器线程池当前的有效 Worker 数量（反映慢启动爬坡与自适应扩容状态）。
        /// </summary>
        public int TotalWorkers => EffectiveMaxWorkers;

        /// <summary>
        /// Configured baseline concurrency from <see cref="DownloadOption.MaxDegreeOfParallelism"/>.
        /// 配置的基础并发 Worker 数量。
        /// </summary>
        public int ConfiguredWorkers => _configuredWorkers;

        /// <summary>
        /// Upper bound for adaptive worker scaling.
        /// 自适应扩容允许达到的最大 Worker 上限。
        /// </summary>
        public int MaxAdaptiveWorkers => _maxAdaptiveWorkers;

        /// <summary>
        /// Current adaptive worker scaling phase.
        /// 当前自适应并发调度所处阶段。
        /// </summary>
        public AdaptiveScalingPhase AdaptivePhase => (AdaptiveScalingPhase)Volatile.Read(ref _adaptivePhase);

        /// <summary>
        /// Current effective concurrency ceiling (dynamically adjusted by slow-start, adaptive probing, and rate limiting).
        /// 当前生效的并发上限（受慢启动、自适应探测与频控限流动态调节）。
        /// </summary>
        public int EffectiveMaxWorkers => Volatile.Read(ref _effectiveMaxWorkers);

        /// <summary>
        /// Number of workers currently downloading a chunk or stream.
        /// 当前正在执行分块或单流下载的活跃 Worker 数量。
        /// </summary>
        public int ActiveWorkers => Volatile.Read(ref _activeWorkers);

        /// <summary>
        /// Current download speed limit in bytes per second (0 indicates unlimited).
        /// 当前限速值（字节/秒，0 表示不限速）。
        /// </summary>
        public long CurrentSpeedLimitBytesPerSecond => _rateLimiter.RateLimitBytesPerSecond;

        /// <summary>
        /// Hot-reloads the shared token bucket speed limit in bytes per second (0 or negative disables rate limiting).
        /// 运行时热更新共享令牌桶限速值（字节/秒，0 或负数表示取消限速）。
        /// </summary>
        public void SetSpeedLimit(long maxBytesPerSecond) => _rateLimiter.SetRateLimit(maxBytesPerSecond);

        /// <summary>
        /// Raised when an idle worker steals an unfinished byte range from another active worker.
        /// 当空闲 Worker 从其他活跃 Worker 窃取未完成的字节区间时触发。
        /// </summary>
        public event EventHandler<WorkStealEventArgs>? WorkStolen;

        /// <summary>
        /// Raised when a hedged backup worker finishes a slow tail chunk before the original worker.
        /// 当对冲备份 Worker 抢先完成慢速尾块下载时触发。
        /// </summary>
        public event EventHandler<HedgedRequestEventArgs>? HedgedRequestWon;

        public WorkerPoolScheduler(
            HttpClient? httpClient = null,
            DownloadOption? downloadOption = null,
            ILogger<WorkerPoolScheduler>? logger = null,
            DownloadDiagnostics? diagnostics = null)
        {
            _httpClient = httpClient ?? new HttpClient();
            _downloadOption = downloadOption ?? new DownloadOption();
            _logger = logger ?? NullLogger<WorkerPoolScheduler>.Instance;
            _diagnostics = diagnostics ?? new DownloadDiagnostics();
            _rateLimiter = new TokenBucketRateLimiter(_downloadOption.MaxBytesPerSecond);

            _configuredWorkers = Math.Max(1, _downloadOption.MaxDegreeOfParallelism);
            _maxAdaptiveWorkers = _downloadOption.EnableAdaptiveWorkers
                ? Math.Clamp(_downloadOption.MaxAdaptiveWorkers, 1, 256)
                : _configuredWorkers;
            _maxPoolCapacity = Math.Max(_configuredWorkers, _maxAdaptiveWorkers);
            _slowStartThreshold = Math.Clamp(_downloadOption.SlowStartWorkerThreshold, 1, 256);
            _bufferSize = Math.Max(4096, _downloadOption.BufferSize);

            // Ensure remaining bytes after stealing stay >= BufferSize so victim and thief write ranges never overlap.
            // 确保窃取后原分块剩余字节数始终 >= BufferSize，从数学上杜绝读写区间重叠。
            _effectiveMinStealChunkSize = Math.Max(_downloadOption.MinStealChunkSize, _bufferSize);
            _maxWorkStealConcurrency = _downloadOption.MaxWorkStealConcurrency > 0
                ? _downloadOption.MaxWorkStealConcurrency
                : _maxPoolCapacity;

            _channel = Channel.CreateUnbounded<DownloadChunkTask>(new UnboundedChannelOptions
            {
                SingleReader = false,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });

            _workerTasks = new List<Task>(_maxPoolCapacity);
            _workerMetrics = new WorkerMetricSlot[_maxPoolCapacity];
            for (int i = 0; i < _maxPoolCapacity; i++)
            {
                _workerMetrics[i] = new WorkerMetricSlot();
            }

            int initialWorkers;
            lock (_throttleLock)
            {
                initialWorkers = InitializeAdaptiveStateLocked();
            }

            EnsureWorkersSpawned(initialWorkers);
        }

        private int InitializeAdaptiveStateLocked()
        {
            _recentResetTimestamps.Clear();
            _lastBurstThrottleTimestamp = 0;
            _lastThrottleEventTimestamp = 0;
            _successesSinceThrottle = 0;
            _rateLimitCooldownUntilTicks = 0;
            _lastAdaptiveEvalTimestamp = 0;
            _probeInFlight = false;
            _probeBaselineBps = 0;

            if (_configuredWorkers >= _slowStartThreshold)
            {
                _effectiveMaxWorkers = Math.Max(1, (int)Math.Ceiling(_configuredWorkers * 0.75));
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.SlowStart);
            }
            else
            {
                _effectiveMaxWorkers = _configuredWorkers;
                AdaptiveScalingPhase initialPhase = (_downloadOption.EnableAdaptiveWorkers && _maxAdaptiveWorkers > _configuredWorkers)
                    ? AdaptiveScalingPhase.Probing
                    : AdaptiveScalingPhase.Disabled;
                Volatile.Write(ref _adaptivePhase, (int)initialPhase);
            }

            _probePreviousWorkers = _effectiveMaxWorkers;
            return _effectiveMaxWorkers;
        }

        private void EnsureWorkersSpawned(int targetCount)
        {
            int clampedTarget = Math.Clamp(targetCount, 1, _maxPoolCapacity);
            if (Volatile.Read(ref _spawnedWorkerCount) >= clampedTarget)
            {
                return;
            }

            lock (_workerPoolLock)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                while (_spawnedWorkerCount < clampedTarget)
                {
                    int workerId = _spawnedWorkerCount + 1;
                    _workerTasks.Add(Task.Run(() => WorkLoopAsync(workerId, _channel.Reader, _cancellationTokenSource.Token)));
                    Volatile.Write(ref _spawnedWorkerCount, workerId);
                }
            }
        }

        /// <summary>
        /// Evaluates 75% slow-start ramp-up and adaptive worker probing based on recent smoothed throughput and remaining work.
        /// 根据近期平滑吞吐量与剩余工作量评估 75% 慢启动爬坡与自适应 Worker 探测扩容。
        /// </summary>
        public void TickAdaptiveController(double currentSmoothedBytesPerSecond, long remainingBytes)
        {
            long now = Stopwatch.GetTimestamp();
            int newWorkerTarget = 0;
            TaskCompletionSource? slotToRelease = null;

            lock (_throttleLock)
            {
                AdaptiveScalingPhase phase = (AdaptiveScalingPhase)Volatile.Read(ref _adaptivePhase);
                if (phase is AdaptiveScalingPhase.Disabled or AdaptiveScalingPhase.Locked or AdaptiveScalingPhase.Throttled)
                {
                    return;
                }

                if (_lastAdaptiveEvalTimestamp == 0)
                {
                    _lastAdaptiveEvalTimestamp = now;
                    return;
                }

                // Respect active rate-limit cooldown.
                long cooldownUntil = Interlocked.Read(ref _rateLimitCooldownUntilTicks);
                if (cooldownUntil > 0 && DateTimeOffset.UtcNow.Ticks < cooldownUntil)
                {
                    return;
                }

                if (phase == AdaptiveScalingPhase.SlowStart)
                {
                    if (Stopwatch.GetElapsedTime(_lastAdaptiveEvalTimestamp, now) < SlowStartStepInterval)
                    {
                        return;
                    }

                    // Do not ramp up if a throttle event occurred during this interval.
                    if (_lastThrottleEventTimestamp > _lastAdaptiveEvalTimestamp)
                    {
                        _lastAdaptiveEvalTimestamp = now;
                        return;
                    }

                    int previous = _effectiveMaxWorkers;
                    int next = Math.Min(_configuredWorkers, previous + WorkerStepSize);
                    _effectiveMaxWorkers = next;
                    _probePreviousWorkers = next;
                    _lastAdaptiveEvalTimestamp = now;

                    if (next > previous)
                    {
                        newWorkerTarget = next;
                        slotToRelease = _slotSignal;
                        _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    if (_effectiveMaxWorkers >= _configuredWorkers)
                    {
                        AdaptiveScalingPhase nextPhase = (_downloadOption.EnableAdaptiveWorkers && _maxAdaptiveWorkers > _configuredWorkers)
                            ? AdaptiveScalingPhase.Probing
                            : AdaptiveScalingPhase.Disabled;
                        Volatile.Write(ref _adaptivePhase, (int)nextPhase);
                    }
                }
                else if (phase == AdaptiveScalingPhase.Probing)
                {
                    if (!_downloadOption.EnableAdaptiveWorkers || _maxAdaptiveWorkers <= _configuredWorkers)
                    {
                        Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Disabled);
                        _probeInFlight = false;
                        return;
                    }

                    // Pause adaptive probing while an explicit user speed limit is active.
                    if (CurrentSpeedLimitBytesPerSecond > 0)
                    {
                        _probeInFlight = false;
                        _lastAdaptiveEvalTimestamp = now;
                        return;
                    }

                    if (Stopwatch.GetElapsedTime(_lastAdaptiveEvalTimestamp, now) < AdaptiveProbeInterval)
                    {
                        return;
                    }

                    bool hasEnoughWork = _channel.Reader.Count > 0 || remainingBytes >= _effectiveMinStealChunkSize * 4;

                    if (!_probeInFlight)
                    {
                        if (_effectiveMaxWorkers >= _maxAdaptiveWorkers)
                        {
                            Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                            return;
                        }

                        if (!hasEnoughWork || !double.IsFinite(currentSmoothedBytesPerSecond) || currentSmoothedBytesPerSecond <= 0)
                        {
                            _lastAdaptiveEvalTimestamp = now;
                            return;
                        }

                        _probeBaselineBps = currentSmoothedBytesPerSecond;
                        _probePreviousWorkers = _effectiveMaxWorkers;
                        int next = Math.Min(_maxAdaptiveWorkers, _effectiveMaxWorkers + WorkerStepSize);
                        _effectiveMaxWorkers = next;
                        _probeInFlight = true;
                        _lastAdaptiveEvalTimestamp = now;

                        newWorkerTarget = next;
                        slotToRelease = _slotSignal;
                        _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                        _logger.LogDebug(
                            "Adaptive probing: scaling workers from {Previous} to {Next} (baseline {BaselineBps:F0} B/s).",
                            _probePreviousWorkers,
                            next,
                            _probeBaselineBps);
                    }
                    else
                    {
                        bool improved = _probeBaselineBps > 0 &&
                                        double.IsFinite(currentSmoothedBytesPerSecond) &&
                                        currentSmoothedBytesPerSecond >= _probeBaselineBps * AdaptiveImprovementThreshold;

                        if (improved)
                        {
                            _logger.LogDebug(
                                "Adaptive probe committed at {Workers} workers ({BaselineBps:F0} -> {CurrentBps:F0} B/s).",
                                _effectiveMaxWorkers,
                                _probeBaselineBps,
                                currentSmoothedBytesPerSecond);

                            if (_effectiveMaxWorkers >= _maxAdaptiveWorkers)
                            {
                                _probeInFlight = false;
                                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                                _lastAdaptiveEvalTimestamp = now;
                            }
                            else if (hasEnoughWork)
                            {
                                _probeBaselineBps = currentSmoothedBytesPerSecond;
                                _probePreviousWorkers = _effectiveMaxWorkers;
                                int next = Math.Min(_maxAdaptiveWorkers, _effectiveMaxWorkers + WorkerStepSize);
                                _effectiveMaxWorkers = next;
                                _probeInFlight = true;
                                _lastAdaptiveEvalTimestamp = now;

                                newWorkerTarget = next;
                                slotToRelease = _slotSignal;
                                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            }
                            else
                            {
                                _probeInFlight = false;
                                _lastAdaptiveEvalTimestamp = now;
                            }
                        }
                        else
                        {
                            int reverted = Math.Max(1, _probePreviousWorkers);
                            _logger.LogDebug(
                                "Adaptive probe plateaued ({BaselineBps:F0} -> {CurrentBps:F0} B/s); reverting from {CurrentWorkers} to {OptimalWorkers} and locking.",
                                _probeBaselineBps,
                                currentSmoothedBytesPerSecond,
                                _effectiveMaxWorkers,
                                reverted);

                            _effectiveMaxWorkers = reverted;
                            _probeInFlight = false;
                            Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                            _lastAdaptiveEvalTimestamp = now;
                        }
                    }
                }
            }

            if (newWorkerTarget > 0)
            {
                EnsureWorkersSpawned(newWorkerTarget);
                slotToRelease?.TrySetResult();
                NotifyWorkAvailable();
            }
        }

        /// <summary>
        /// Resets all per-worker statistics counters before starting a new download task.
        /// 在启动新下载任务前重置所有 Worker 的统计计数器。
        /// </summary>
        public void ResetWorkerMetrics()
        {
            _reportedFirstResponses.Clear();
            Interlocked.Exchange(ref _serverHintCaptured, 0);

            int initialWorkers;
            lock (_throttleLock)
            {
                initialWorkers = InitializeAdaptiveStateLocked();
            }

            EnsureWorkersSpawned(initialWorkers);

            lock (_snapshotLock)
            {
                _lastThroughputSampleTimestamp = 0;
                _lastFastestWorkerBps = 0;
                _lastSlowestWorkerBps = 0;
            }

            for (int i = 0; i < _workerMetrics.Length; i++)
            {
                _workerMetrics[i].Reset();
            }
        }

        /// <summary>
        /// Returns an immutable snapshot of scheduler queue, buffer, per-worker throughput extremes, straggler chunk, and adaptive scaling state.
        /// 返回调度器队列深度、缓冲区占用、最快/最慢 Worker 速率、最慢活跃分块及自适应扩容状态的不可变快照。
        /// </summary>
        public SchedulerTelemetrySnapshot GetSchedulerTelemetrySnapshot()
        {
            int spawnedCount = Volatile.Read(ref _spawnedWorkerCount);
            int activeWorkers = ActiveWorkers;

            double fastestBps = 0;
            double slowestBps = 0;

            lock (_snapshotLock)
            {
                long now = Stopwatch.GetTimestamp();
                if (_lastThroughputSampleTimestamp == 0)
                {
                    for (int i = 0; i < spawnedCount; i++)
                    {
                        _workerMetrics[i].LastSampledBytes = Interlocked.Read(ref _workerMetrics[i].DownloadedBytes);
                        _workerMetrics[i].RecentBps = 0;
                    }

                    _lastThroughputSampleTimestamp = now;
                    _lastFastestWorkerBps = 0;
                    _lastSlowestWorkerBps = 0;
                }
                else
                {
                    TimeSpan elapsed = Stopwatch.GetElapsedTime(_lastThroughputSampleTimestamp, now);
                    if (elapsed >= TimeSpan.FromMilliseconds(250))
                    {
                        double elapsedSec = elapsed.TotalSeconds;
                        double minBps = double.MaxValue;
                        double maxBps = 0;
                        bool anyActive = false;

                        for (int i = 0; i < spawnedCount; i++)
                        {
                            var slot = _workerMetrics[i];
                            long currentBytes = Interlocked.Read(ref slot.DownloadedBytes);
                            long delta = Math.Max(0L, currentBytes - slot.LastSampledBytes);
                            slot.LastSampledBytes = currentBytes;

                            double instantBps = delta / elapsedSec;
                            double smoothedBps = slot.RecentBps > 0
                                ? 0.5 * instantBps + 0.5 * slot.RecentBps
                                : instantBps;
                            slot.RecentBps = smoothedBps;

                            bool isWorking = Volatile.Read(ref slot.IsWorking) != 0;
                            if (isWorking || delta > 0)
                            {
                                anyActive = true;
                                if (smoothedBps > maxBps)
                                {
                                    maxBps = smoothedBps;
                                }

                                if (smoothedBps < minBps)
                                {
                                    minBps = smoothedBps;
                                }
                            }
                        }

                        _lastThroughputSampleTimestamp = now;
                        _lastFastestWorkerBps = anyActive ? maxBps : 0;
                        _lastSlowestWorkerBps = anyActive && minBps < double.MaxValue ? minBps : 0;
                    }

                    fastestBps = _lastFastestWorkerBps;
                    slowestBps = _lastSlowestWorkerBps;
                }
            }

            int? slowestChunkIndex = null;
            long slowestChunkRemaining = 0;
            foreach (var job in _activeJobs.Values)
            {
                var (chunkIdx, remaining) = job.GetSlowestActiveChunkSnapshot();
                if (chunkIdx.HasValue && remaining > slowestChunkRemaining)
                {
                    slowestChunkIndex = chunkIdx;
                    slowestChunkRemaining = remaining;
                }
            }

            return new SchedulerTelemetrySnapshot(
                QueuedChunkCount: _channel.Reader.Count,
                ActiveBufferBytes: (long)activeWorkers * _bufferSize,
                BufferSize: _bufferSize,
                FastestWorkerBps: fastestBps,
                SlowestWorkerBps: slowestBps,
                SlowestActiveChunkIndex: slowestChunkIndex,
                SlowestActiveChunkRemainingBytes: slowestChunkRemaining,
                ConfiguredWorkers: _configuredWorkers,
                EffectiveMaxWorkers: EffectiveMaxWorkers,
                MaxAdaptiveWorkers: _maxAdaptiveWorkers,
                AdaptivePhase: AdaptivePhase);
        }

        /// <summary>
        /// Returns an immutable snapshot of per-worker statistics for all spawned workers in the pool.
        /// 返回线程池中所有已启动 Worker 的统计信息快照。
        /// </summary>
        public IReadOnlyList<WorkerStatistics> GetWorkerStatisticsSnapshot(long totalDownloadedBytes = 0)
        {
            int count = Math.Clamp(Volatile.Read(ref _spawnedWorkerCount), 0, _workerMetrics.Length);
            long[] downloadedSnapshot = new long[count];
            long sumDownloaded = 0;

            for (int i = 0; i < count; i++)
            {
                long bytes = Interlocked.Read(ref _workerMetrics[i].DownloadedBytes);
                downloadedSnapshot[i] = bytes;
                sumDownloaded += bytes;
            }

            long denominator = totalDownloadedBytes > 0 ? totalDownloadedBytes : sumDownloaded;
            var results = new List<WorkerStatistics>(count);

            for (int i = 0; i < count; i++)
            {
                long bytes = downloadedSnapshot[i];
                double share = denominator > 0
                    ? Math.Clamp((double)bytes / denominator * 100.0, 0.0, 100.0)
                    : 0.0;

                long activeTicks = Interlocked.Read(ref _workerMetrics[i].ActiveStopwatchTicks);
                TimeSpan activeDuration = activeTicks > 0
                    ? Stopwatch.GetElapsedTime(0, activeTicks)
                    : TimeSpan.Zero;

                results.Add(new WorkerStatistics
                {
                    WorkerId = i + 1,
                    DownloadedBytes = bytes,
                    SharePercentage = share,
                    CompletedChunks = Volatile.Read(ref _workerMetrics[i].CompletedChunks),
                    StolenTaskCount = Volatile.Read(ref _workerMetrics[i].StolenTaskCount),
                    StolenBytes = Interlocked.Read(ref _workerMetrics[i].StolenBytes),
                    ActiveDuration = activeDuration
                });
            }

            return results;
        }

        public void RegisterJob(DownloadJobTracker job)
        {
            ArgumentNullException.ThrowIfNull(job);
            _activeJobs[job.Task.Id] = job;
        }

        public void UnregisterJob(DownloadJobTracker job)
        {
            ArgumentNullException.ThrowIfNull(job);
            _activeJobs.TryRemove(job.Task.Id, out _);
        }

        public async ValueTask EnqueueChunkAsync(DownloadChunkTask downloadChunkTask, CancellationToken cancellationToken = default)
        {
            await _channel.Writer.WriteAsync(downloadChunkTask, cancellationToken).ConfigureAwait(false);
            NotifyWorkAvailable();
        }

        private Task GetWorkSignalTask()
        {
            lock (_signalLock)
            {
                return _workSignal.Task;
            }
        }

        private void NotifyWorkAvailable()
        {
            TaskCompletionSource toRelease;
            lock (_signalLock)
            {
                toRelease = _workSignal;
                _workSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            toRelease.TrySetResult();
        }

        public void WakeIdleWorkers() => NotifyWorkAvailable();

        public bool HasHedgeableStraggler()
        {
            if (!_downloadOption.EnableHedgedRequests || _activeJobs.IsEmpty)
            {
                return false;
            }

            int maxCopies = Math.Clamp(_downloadOption.MaxHedgedCopiesPerChunk, 1, 4);
            TimeSpan triggerDelay = _downloadOption.HedgeTriggerDelay > TimeSpan.Zero
                ? _downloadOption.HedgeTriggerDelay
                : TimeSpan.FromSeconds(3);

            foreach (var job in _activeJobs.Values)
            {
                if (job.HasHedgeableStraggler(triggerDelay, maxCopies))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryStealChunk(int thiefWorkerId, out DownloadChunkTask? stolenTask, out WorkStealEventArgs? stealEvent)
        {
            stolenTask = null;
            stealEvent = null;

            int stealCap = Math.Min(EffectiveMaxWorkers, _maxWorkStealConcurrency);
            if (ActiveWorkers >= stealCap)
            {
                return false;
            }

            foreach (var job in _activeJobs.Values)
            {
                if (job.TryStealChunk(thiefWorkerId, _effectiveMinStealChunkSize, out stolenTask, out stealEvent))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryAcquireHedgedWork(int racerWorkerId, out HedgedChunkWork? hedgedWork)
        {
            hedgedWork = null;

            int maxCopies = Math.Clamp(_downloadOption.MaxHedgedCopiesPerChunk, 1, 4);
            TimeSpan triggerDelay = _downloadOption.HedgeTriggerDelay > TimeSpan.Zero
                ? _downloadOption.HedgeTriggerDelay
                : TimeSpan.FromSeconds(3);

            foreach (var job in _activeJobs.Values)
            {
                if (job.TryAcquireHedgedTask(racerWorkerId, triggerDelay, maxCopies, out hedgedWork) &&
                    hedgedWork != null)
                {
                    return true;
                }
            }

            return false;
        }

        private TimeSpan GetEffectiveChunkReadTimeout()
        {
            TimeSpan configured = _downloadOption.ChunkReadTimeout > TimeSpan.Zero
                ? _downloadOption.ChunkReadTimeout
                : TimeSpan.FromSeconds(8);
            TimeSpan minTimeout = TimeSpan.FromSeconds(2);
            TimeSpan maxTimeout = _downloadOption.ReadIdleTimeout > minTimeout
                ? _downloadOption.ReadIdleTimeout
                : minTimeout;

            if (configured < minTimeout)
            {
                return minTimeout;
            }

            return configured > maxTimeout ? maxTimeout : configured;
        }

        private void NotifyRateLimited(TimeSpan? retryAfter)
        {
            int previousLimit;
            int newLimit;
            int floor = Math.Min(4, _configuredWorkers);

            lock (_throttleLock)
            {
                previousLimit = _effectiveMaxWorkers;
                int rollbackTarget = _probeInFlight
                    ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit / 2)
                    : previousLimit / 2;
                newLimit = Math.Max(floor, rollbackTarget);
                _effectiveMaxWorkers = newLimit;
                _probeInFlight = false;
                _lastThrottleEventTimestamp = Stopwatch.GetTimestamp();
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Throttled);

                if (retryAfter is TimeSpan delay && delay > TimeSpan.Zero)
                {
                    long targetTicks = (DateTimeOffset.UtcNow + delay).Ticks;
                    if (targetTicks > _rateLimitCooldownUntilTicks)
                    {
                        _rateLimitCooldownUntilTicks = targetTicks;
                    }
                }
            }

            if (newLimit < previousLimit)
            {
                _logger.LogWarning(
                    "HTTP 429 rate limit triggered: throttling effective concurrency from {PreviousLimit} to {NewLimit} and locking adaptive scaling.",
                    previousLimit,
                    newLimit);
            }
        }

        private void NotifyServerOverloaded(TimeSpan? retryAfter)
        {
            int previousLimit;
            int newLimit;
            int floor = Math.Min(4, _configuredWorkers);

            lock (_throttleLock)
            {
                previousLimit = _effectiveMaxWorkers;
                int rollbackTarget = _probeInFlight
                    ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit - WorkerStepSize)
                    : Math.Max(floor, (int)(previousLimit * 0.75));
                newLimit = Math.Max(floor, rollbackTarget);
                _effectiveMaxWorkers = newLimit;
                _probeInFlight = false;
                _lastThrottleEventTimestamp = Stopwatch.GetTimestamp();
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Throttled);

                if (retryAfter is TimeSpan delay && delay > TimeSpan.Zero)
                {
                    long targetTicks = (DateTimeOffset.UtcNow + delay).Ticks;
                    if (targetTicks > _rateLimitCooldownUntilTicks)
                    {
                        _rateLimitCooldownUntilTicks = targetTicks;
                    }
                }
            }

            if (newLimit < previousLimit)
            {
                _logger.LogWarning(
                    "HTTP 503 service unavailable triggered: rolling back effective concurrency from {PreviousLimit} to {NewLimit} and locking adaptive scaling.",
                    previousLimit,
                    newLimit);
            }
        }

        private int RecordConnectionResetAndMaybeThrottle()
        {
            long now = Stopwatch.GetTimestamp();
            int burstCount;
            int previousLimit = 0;
            int newLimit = 0;
            bool throttled = false;

            lock (_throttleLock)
            {
                _recentResetTimestamps.Enqueue(now);
                while (_recentResetTimestamps.Count > 0 &&
                       Stopwatch.GetElapsedTime(_recentResetTimestamps.Peek(), now) > TimeSpan.FromSeconds(2))
                {
                    _recentResetTimestamps.Dequeue();
                }

                burstCount = _recentResetTimestamps.Count;
                _successesSinceThrottle = 0;

                if (burstCount >= 4 &&
                    (_lastBurstThrottleTimestamp == 0 ||
                     Stopwatch.GetElapsedTime(_lastBurstThrottleTimestamp, now) >= TimeSpan.FromSeconds(2)))
                {
                    int floor = Math.Min(16, _configuredWorkers);
                    previousLimit = _effectiveMaxWorkers;
                    int rollbackTarget = _probeInFlight
                        ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit / 2)
                        : previousLimit / 2;
                    newLimit = Math.Max(floor, rollbackTarget);
                    _probeInFlight = false;
                    _lastBurstThrottleTimestamp = now;
                    _lastThrottleEventTimestamp = now;
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Throttled);

                    if (newLimit < previousLimit)
                    {
                        _effectiveMaxWorkers = newLimit;
                        throttled = true;
                    }
                }
            }

            if (throttled)
            {
                _logger.LogWarning(
                    "Detected connection reset burst ({BurstCount} resets in 2s); rolling back effective concurrency from {PreviousLimit} to {NewLimit} and locking adaptive scaling.",
                    burstCount,
                    previousLimit,
                    newLimit);
            }

            return burstCount;
        }

        private void NotifyChunkSuccess()
        {
            // When SlowStart, Probing, Locked, or Throttled governs concurrency, do not override it here.
            if (AdaptivePhase != AdaptiveScalingPhase.Disabled)
            {
                return;
            }

            if (Volatile.Read(ref _effectiveMaxWorkers) >= _configuredWorkers)
            {
                return;
            }

            TaskCompletionSource? toRelease = null;
            int newLimit = 0;
            lock (_throttleLock)
            {
                if (AdaptivePhase != AdaptiveScalingPhase.Disabled || _effectiveMaxWorkers >= _configuredWorkers)
                {
                    return;
                }

                // Only recover concurrency after a quiet period with no resets.
                // 仅在无断连静默期后逐步恢复并发上限（AIMD 温和回升）。
                if (_lastBurstThrottleTimestamp != 0 &&
                    Stopwatch.GetElapsedTime(_lastBurstThrottleTimestamp) < TimeSpan.FromSeconds(3))
                {
                    return;
                }

                _successesSinceThrottle++;
                if (_successesSinceThrottle >= 8)
                {
                    _successesSinceThrottle = 0;
                    _effectiveMaxWorkers = Math.Min(_configuredWorkers, _effectiveMaxWorkers + WorkerStepSize);
                    newLimit = _effectiveMaxWorkers;
                    toRelease = _slotSignal;
                    _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            if (newLimit > 0)
            {
                EnsureWorkersSpawned(newLimit);
            }

            toRelease?.TrySetResult();
        }

        private async Task WaitForRateLimitCooldownAsync(CancellationToken cancellationToken)
        {
            long untilTicks = Interlocked.Read(ref _rateLimitCooldownUntilTicks);
            if (untilTicks <= 0)
            {
                return;
            }

            TimeSpan remaining = new DateTimeOffset(untilTicks, TimeSpan.Zero) - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task AcquireTransferSlotAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                Task waitTask;
                lock (_throttleLock)
                {
                    if (_activeTransfers < _effectiveMaxWorkers)
                    {
                        _activeTransfers++;
                        return;
                    }

                    waitTask = _slotSignal.Task;
                }

                await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private void ReleaseTransferSlot()
        {
            TaskCompletionSource toRelease;
            lock (_throttleLock)
            {
                if (_activeTransfers > 0)
                {
                    _activeTransfers--;
                }

                toRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            toRelease.TrySetResult();
        }

        private async Task<HttpResponseMessage> SendWithHeaderTimeoutAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCts.CancelAfter(_downloadOption.HeaderTimeout);

            _diagnostics.ObserveRequestDispatched();

            try
            {
                var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    headerCts.Token).ConfigureAwait(false);
                _diagnostics.ObserveResponse((int)response.StatusCode, response.Version);

                if (Volatile.Read(ref _serverHintCaptured) == 0)
                {
                    string? hint = ExtractServerOrCdnHint(response);
                    if (!string.IsNullOrWhiteSpace(hint) &&
                        Interlocked.CompareExchange(ref _serverHintCaptured, 1, 0) == 0)
                    {
                        _diagnostics.ObserveServerHint(hint);
                    }
                }

                return response;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && headerCts.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"HTTP response header timed out after {_downloadOption.HeaderTimeout.TotalSeconds:F1}s.");
            }
        }

        private static string? ExtractServerOrCdnHint(HttpResponseMessage response)
        {
            if (response.Headers.NonValidated.TryGetValues("CF-RAY", out var cfRayValues))
            {
                string? cfRay = cfRayValues.FirstOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(cfRay))
                {
                    int dashIdx = cfRay.LastIndexOf('-');
                    if (dashIdx >= 0 && dashIdx < cfRay.Length - 1)
                    {
                        string pop = cfRay[(dashIdx + 1)..].Trim();
                        if (pop.Length is >= 2 and <= 8)
                        {
                            return $"Cloudflare ({pop})";
                        }
                    }

                    return "Cloudflare";
                }
            }

            string? server = null;
            if (response.Headers.NonValidated.TryGetValues("Server", out var serverValues))
            {
                server = serverValues.FirstOrDefault()?.Trim();
            }

            string? xCache = null;
            if (response.Headers.NonValidated.TryGetValues("X-Cache", out var xCacheValues))
            {
                xCache = xCacheValues.FirstOrDefault()?.Trim();
            }

            if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(xCache))
            {
                string shortCache = xCache.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? xCache;
                string combined = $"{server} ({shortCache})";
                return combined.Length <= 40 ? combined : combined[..40];
            }

            if (!string.IsNullOrWhiteSpace(server))
            {
                return server.Length <= 40 ? server : server[..40];
            }

            if (!string.IsNullOrWhiteSpace(xCache))
            {
                return xCache.Length <= 40 ? xCache : xCache[..40];
            }

            return null;
        }

        private async Task<int> ReadWithIdleTimeoutAsync(
            Stream networkStream,
            Memory<byte> buffer,
            CancellationTokenSource readTimeoutCts,
            CancellationToken cancellationToken,
            TimeSpan? idleTimeoutOverride = null)
        {
            TimeSpan effectiveTimeout = idleTimeoutOverride ?? _downloadOption.ReadIdleTimeout;
            readTimeoutCts.CancelAfter(effectiveTimeout);
            try
            {
                int bytesRead = await networkStream.ReadAsync(buffer, readTimeoutCts.Token).ConfigureAwait(false);
                readTimeoutCts.CancelAfter(Timeout.InfiniteTimeSpan);
                return bytesRead;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && readTimeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Network stream read idle timeout ({effectiveTimeout.TotalSeconds:F1}s without data; zombie connection aborted).");
            }
        }

        /// <summary>
        /// Single-stream fallback download for servers that do not support Range requests or omit Content-Length.
        /// 单流降级下载：用于服务端不支持 Range 或无法确定 Content-Length 的场景。
        /// </summary>
        public async Task DownloadSingleStreamAsync(DownloadTask task, SafeFileHandle fileHandle, CancellationToken cancellationToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token, cancellationToken);
            var ct = linkedCts.Token;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
            Interlocked.Increment(ref _activeWorkers);
            if (_workerMetrics.Length > 0)
            {
                Volatile.Write(ref _workerMetrics[0].IsWorking, 1);
            }
            long workStartTimestamp = Stopwatch.GetTimestamp();
            bool forceHttp11 = false;
            try
            {
                for (int retryCount = 1; ; retryCount++)
                {
                    try
                    {
                        await WaitForRateLimitCooldownAsync(ct).ConfigureAwait(false);

                        task.ResetSingleStreamProgress();
                        if (_workerMetrics.Length > 0)
                        {
                            Interlocked.Exchange(ref _workerMetrics[0].DownloadedBytes, 0);
                        }
                        RandomAccess.SetLength(fileHandle, 0);

                        using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
                        request.Headers.AcceptEncoding.ParseAdd("identity");
                        if (forceHttp11)
                        {
                            request.Version = HttpVersion.Version11;
                            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                        }
                        else
                        {
                            request.Version = _httpClient.DefaultRequestVersion;
                            request.VersionPolicy = _httpClient.DefaultVersionPolicy;
                        }

                        using var response = await SendWithHeaderTimeoutAsync(request, ct).ConfigureAwait(false);
                        RetryPolicyHelper.ValidateSingleStreamResponse(response, task.MimeType);

                        if (task.ContentLength is not > 0 && response.Content.Headers.ContentLength is long contentLength and > 0)
                        {
                            task.ContentLength = contentLength;
                        }

                        await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

                        long offset = 0;
                        int bytesRead;
                        while ((bytesRead = await ReadWithIdleTimeoutAsync(
                                   networkStream,
                                   buffer.AsMemory(0, _bufferSize),
                                   readTimeoutCts,
                                   ct).ConfigureAwait(false)) > 0)
                        {
                            await _rateLimiter.ThrottleAsync(bytesRead, ct).ConfigureAwait(false);
                            long writeStart = Stopwatch.GetTimestamp();
                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), offset, ct).ConfigureAwait(false);
                            _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds);
                            offset += bytesRead;
                            task.ReportSingleStreamProgress(bytesRead);
                            if (_workerMetrics.Length > 0)
                            {
                                Interlocked.Add(ref _workerMetrics[0].DownloadedBytes, bytesRead);
                            }
                        }

                        if (task.ContentLength is long expectedLength and > 0 && offset < expectedLength)
                        {
                            throw new IOException($"Single-stream download ended prematurely: received {offset}/{expectedLength} bytes.");
                        }

                        if (task.ContentLength is not > 0)
                        {
                            task.ContentLength = offset;
                        }

                        if (_workerMetrics.Length > 0)
                        {
                            Interlocked.Increment(ref _workerMetrics[0].CompletedChunks);
                        }

                        return;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested &&
                                               retryCount <= _downloadOption.MaxConsecutiveRetries &&
                                               RetryPolicyHelper.ShouldRetryOnTransient(ex))
                    {
                        TimeSpan? retryAfter = RetryPolicyHelper.GetRetryAfterHint(ex);
                        int? statusCode = TryExtractStatusCode(ex);
                        bool isRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                        if (isRateLimited)
                        {
                            NotifyRateLimited(retryAfter);
                        }
                        else if (statusCode == 503)
                        {
                            NotifyServerOverloaded(retryAfter);
                        }

                        bool downgradedToHttp11 = false;
                        if (!forceHttp11 && RetryPolicyHelper.ShouldFallbackToHttp11(ex))
                        {
                            forceHttp11 = true;
                            downgradedToHttp11 = true;
                            _logger.LogWarning(
                                ex,
                                "Single-stream download for task {TaskId} encountered HTTP/2+ protocol error; downgrading retries to HTTP/1.1.",
                                task.Id);
                        }

                        TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption, retryAfter);
                        var retryKind = isRateLimited
                            ? DiagnosticKind.RateLimited
                            : (downgradedToHttp11 ? DiagnosticKind.Http11Fallback : DiagnosticKind.ChunkRetry);
                        _diagnostics.Report(
                            DiagnosticSeverity.Warning,
                            retryKind,
                            $"Single-stream retry {retryCount}/{_downloadOption.MaxConsecutiveRetries} in {delay.TotalSeconds:F1}s: {ex.Message}",
                            ex,
                            TryExtractStatusCode(ex));
                        _logger.LogWarning(
                            ex,
                            "Single-stream download failed for task {TaskId}, retrying in {DelaySeconds:F1}s (attempt {Attempt}/{MaxRetries}).",
                            task.Id,
                            delay.TotalSeconds,
                            retryCount,
                            _downloadOption.MaxConsecutiveRetries);
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                if (_workerMetrics.Length > 0)
                {
                    Volatile.Write(ref _workerMetrics[0].IsWorking, 0);
                    Interlocked.Add(ref _workerMetrics[0].ActiveStopwatchTicks, Stopwatch.GetTimestamp() - workStartTimestamp);
                }

                Interlocked.Decrement(ref _activeWorkers);
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task WorkLoopAsync(int workerId, ChannelReader<DownloadChunkTask> channelReader, CancellationToken schedulerToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

            try
            {
                while (!schedulerToken.IsCancellationRequested)
                {
                    // Capture the current signal version before checking predicates to prevent lost wakeups.
                    // 先捕获信号版本，避免检查队列/窃取与挂起等待之间出现 lost wakeup。
                    Task workSignal = GetWorkSignalTask();

                    // 1. Prioritize consuming queued work items from the Channel.
                    // 1. 优先消费 Channel 中待执行的工单。
                    if (channelReader.TryRead(out var task))
                    {
                        await ProcessChunkTaskAsync(workerId, task, buffer, schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    // 2. Never stay idle when the queue is empty: steal half of an active slow chunk.
                    // 2. 队列为空时绝不空转：主动从其他正在下载的慢速分块窃取一半剩余区间。
                    if (_downloadOption.EnableWorkStealing &&
                        TryStealChunk(workerId, out var stolenTask, out var stealEvent) &&
                        stolenTask != null)
                    {
                        if (stealEvent != null)
                        {
                            Interlocked.Increment(ref _workerMetrics[workerId - 1].StolenTaskCount);
                            Interlocked.Add(ref _workerMetrics[workerId - 1].StolenBytes, stealEvent.StolenBytes);

                            _logger.LogDebug(
                                "Worker #{ThiefWorkerId} stole {StolenBytes} bytes from Worker #{VictimWorkerId} (Chunk #{VictimChunkIndex} -> Chunk #{StolenChunkIndex}).",
                                stealEvent.ThiefWorkerId,
                                stealEvent.StolenBytes,
                                stealEvent.VictimWorkerId,
                                stealEvent.VictimChunkIndex,
                                stealEvent.StolenChunkIndex);
                            WorkStolen?.Invoke(this, stealEvent);
                        }

                        await ProcessChunkTaskAsync(workerId, stolenTask, buffer, schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    // 3. Endgame hedged backup requests: race slow tail straggler chunks on a fresh connection.
                    // 3. 收尾阶段对冲备份请求：在全新连接上竞速慢速尾块以消除长尾卡顿。
                    if (_downloadOption.EnableHedgedRequests &&
                        TryAcquireHedgedWork(workerId, out var hedgedWork) &&
                        hedgedWork != null)
                    {
                        await ExecuteHedgedRequestAsync(workerId, hedgedWork, buffer, schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    if (channelReader.Completion.IsCompleted)
                    {
                        break;
                    }

                    // 4. No queued work, no stealable chunks, and no hedgeable stragglers: suspend with zero CPU usage until signaled.
                    // 4. 暂时无待执行工单、无可窃取分块也无可对冲尾块，零开销挂起等待新信号。
                    await workSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (schedulerToken.IsCancellationRequested)
            {
                // Normal scheduler shutdown.
                // 调度器正常关闭。
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task ProcessChunkTaskAsync(int workerId, DownloadChunkTask task, byte[] buffer, CancellationToken schedulerToken)
        {
            if (schedulerToken.IsCancellationRequested)
            {
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(schedulerToken);
                return;
            }

            if (task.CancellationToken.IsCancellationRequested)
            {
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(task.CancellationToken);
                return;
            }

            if (task.Chunk.IsCompleted)
            {
                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
                return;
            }

            Interlocked.Increment(ref _activeWorkers);
            Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 1);
            long workStartTimestamp = Stopwatch.GetTimestamp();
            CancellationToken raceToken = task.JobTracker != null
                ? task.JobTracker.RegisterActiveChunk(task.Chunk, workerId)
                : CancellationToken.None;
            using var linkedCts = raceToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken, raceToken)
                : CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken);

            if (_downloadOption.EnableWorkStealing &&
                ActiveWorkers < Math.Min(EffectiveMaxWorkers, _maxWorkStealConcurrency) &&
                task.Chunk.GetRemainingBytesSnapshot() >= _effectiveMinStealChunkSize * 2)
            {
                // Wake sleeping idle workers so they can help split and download this large chunk.
                // 唤醒可能正在休眠的空闲 Worker 来协助分担大块。
                NotifyWorkAvailable();
            }

            try
            {
                await ExecuteDownloadAsync(workerId, task, buffer, linkedCts.Token).ConfigureAwait(false);
                bool originalWon = task.JobTracker?.TryClaimOriginalCompletion(task.Chunk) ?? true;
                if (originalWon)
                {
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].CompletedChunks);
                }

                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
            }
            catch (OperationCanceledException) when (task.Chunk.IsCompleted)
            {
                // A hedged backup racer already completed this chunk and cancelled RaceCts.
                // 对冲备份竞速 Worker 已抢先完成该分块并取消了 RaceCts，按正常完成收尾。
                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                var canceledToken = task.CancellationToken.IsCancellationRequested
                    ? task.CancellationToken
                    : schedulerToken;
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(canceledToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker #{WorkerId} failed on Chunk #{ChunkIndex}.", workerId, task.Chunk.Index);
                if (ex is not RangeNotSupportedException)
                {
                    _diagnostics.Report(
                        DiagnosticSeverity.Error,
                        ClassifyChunkFailureKind(ex),
                        $"Chunk #{task.Chunk.Index} failed: {ex.Message}",
                        ex,
                        TryExtractStatusCode(ex),
                        task.Chunk.Index);
                }
                if (task.JobTracker != null)
                {
                    task.JobTracker.FailChunk(task.Chunk, ex);
                }
                else
                {
                    task.Chunk.MarkFailed(ex.Message);
                }

                task.Completion?.TrySetException(ex);
            }
            finally
            {
                Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 0);
                Interlocked.Add(ref _workerMetrics[workerId - 1].ActiveStopwatchTicks, Stopwatch.GetTimestamp() - workStartTimestamp);
                Interlocked.Decrement(ref _activeWorkers);
            }
        }

        private async Task ExecuteDownloadAsync(int workerId, DownloadChunkTask task, byte[] buffer, CancellationToken cancellationToken)
        {
            bool forceHttp11 = false;
            string? excludeUrl = null;

            for (int retryCount = 1; ; retryCount++)
            {
                await WaitForRateLimitCooldownAsync(cancellationToken).ConfigureAwait(false);
                await AcquireTransferSlotAsync(cancellationToken).ConfigureAwait(false);
                bool slotHeld = true;
                string? lastAttemptUrl = null;

                try
                {
                    await ExecuteSingleAttemptAsync(
                        workerId,
                        task,
                        buffer,
                        forceHttp11,
                        excludeUrl,
                        url => lastAttemptUrl = url,
                        cancellationToken).ConfigureAwait(false);
                    NotifyChunkSuccess();
                    return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                           retryCount <= _downloadOption.MaxConsecutiveRetries &&
                                           RetryPolicyHelper.ShouldRetryOnTransient(ex))
                {
                    excludeUrl = lastAttemptUrl;
                    task.Chunk.RetryCount = retryCount;
                    task.Chunk.LastErrorMessage = ex.Message;

                    TimeSpan? retryAfter = RetryPolicyHelper.GetRetryAfterHint(ex);
                    int? statusCode = TryExtractStatusCode(ex);
                    bool isRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                    if (isRateLimited)
                    {
                        NotifyRateLimited(retryAfter);
                    }
                    else if (statusCode == 503)
                    {
                        NotifyServerOverloaded(retryAfter);
                    }

                    int burstCount = 0;
                    if (RetryPolicyHelper.IsConnectionResetOrAbort(ex))
                    {
                        burstCount = RecordConnectionResetAndMaybeThrottle();
                    }

                    bool downgradedToHttp11 = false;
                    bool shouldDowngradeOnBurst = !forceHttp11 &&
                                                  retryCount >= 2 &&
                                                  burstCount >= 4 &&
                                                  _diagnostics.LastHttpVersion is { Major: >= 2 };
                    if (!forceHttp11 && (RetryPolicyHelper.ShouldFallbackToHttp11(ex) || shouldDowngradeOnBurst))
                    {
                        forceHttp11 = true;
                        downgradedToHttp11 = true;
                        _logger.LogWarning(
                            ex,
                            "Chunk #{ChunkIndex} encountered HTTP/2+ protocol error or repeated connection resets; downgrading retries to HTTP/1.1.",
                            task.Chunk.Index);
                    }

                    TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption, retryAfter, burstCount);
                    var retryKind = isRateLimited
                        ? DiagnosticKind.RateLimited
                        : (downgradedToHttp11 ? DiagnosticKind.Http11Fallback : DiagnosticKind.ChunkRetry);
                    _diagnostics.Report(
                        DiagnosticSeverity.Warning,
                        retryKind,
                        $"Chunk #{task.Chunk.Index} retry {retryCount}/{_downloadOption.MaxConsecutiveRetries} in {delay.TotalSeconds:F1}s: {ex.Message}",
                        ex,
                        TryExtractStatusCode(ex),
                        task.Chunk.Index);
                    _logger.LogWarning(
                        ex,
                        "Chunk #{ChunkIndex} transient failure, retrying in {DelaySeconds:F1}s (attempt {Attempt}/{MaxRetries}).",
                        task.Chunk.Index,
                        delay.TotalSeconds,
                        retryCount,
                        _downloadOption.MaxConsecutiveRetries);

                    // Release concurrency slot before waiting so other workers are not blocked during backoff.
                    // 在退避等待前释放并发槽位，避免等待期间占用有效并发名额。
                    ReleaseTransferSlot();
                    slotHeld = false;

                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (slotHeld)
                    {
                        ReleaseTransferSlot();
                    }
                }
            }
        }

        private async Task ExecuteSingleAttemptAsync(
            int workerId,
            DownloadChunkTask task,
            byte[] buffer,
            bool forceHttp11,
            string? excludeUrl,
            Action<string>? onUrlSelected,
            CancellationToken cancellationToken)
        {
            if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
            {
                return;
            }

            var mirrorManager = task.JobTracker?.MirrorManager;
            string requestUrl = mirrorManager != null
                ? mirrorManager.AcquireUrl(excludeUrl)
                : task.Url;
            onUrlSelected?.Invoke(requestUrl);
            task.JobTracker?.SetActiveChunkUrl(task.Chunk, requestUrl);

            long attemptStartTimestamp = Stopwatch.GetTimestamp();
            long attemptBytesRead = 0;
            bool attemptSucceeded = false;
            bool attemptRateLimited = false;

            try
            {
                long requestedStart = task.Chunk.CurrentOffset;
                long requestedEnd = task.Chunk.EndByte;

                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(requestedStart, requestedEnd);
                if (forceHttp11)
                {
                    request.Version = HttpVersion.Version11;
                    request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                }
                else
                {
                    request.Version = _httpClient.DefaultRequestVersion;
                    request.VersionPolicy = _httpClient.DefaultVersionPolicy;
                }

                using var response = await SendWithHeaderTimeoutAsync(request, cancellationToken).ConfigureAwait(false);
                if (_reportedFirstResponses.TryAdd(task.Chunk.Index, 0))
                {
                    _diagnostics.ReportChunkFirstResponse(
                        task.Chunk.Index,
                        (int)response.StatusCode,
                        response.Content.Headers.ContentRange?.ToString(),
                        response.Version);
                }

                var parentTask = task.JobTracker?.Task;
                bool isPrimaryUrl = parentTask == null || string.Equals(requestUrl, parentTask.Url, StringComparison.Ordinal);
                RetryPolicyHelper.ValidateChunkResponse(
                    response,
                    task.Chunk.Index,
                    requestedStart,
                    expectedEtag: isPrimaryUrl ? parentTask?.Etag : null,
                    expectedMimeType: parentTask?.MimeType,
                    expectedTotalLength: parentTask?.ContentLength,
                    expectedLastModifiedUtc: isPrimaryUrl && parentTask is { LastModified: var lm } && lm != default ? lm : null);

                await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                TimeSpan chunkReadTimeout = GetEffectiveChunkReadTimeout();
                attemptStartTimestamp = Stopwatch.GetTimestamp();

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    long remaining = task.Chunk.GetRemainingBytesSnapshot();
                    if (remaining <= 0)
                    {
                        // Chunk completed (including when its trailing range was stolen and shrunk to the current offset).
                        // 当前分块已完成（含尾部被其他 Worker 窃取后提前收缩到当前位置的情况）。
                        break;
                    }

                    int toRead = (int)Math.Min(_bufferSize, remaining);
                    int bytesRead = await ReadWithIdleTimeoutAsync(
                        networkStream,
                        buffer.AsMemory(0, toRead),
                        readTimeoutCts,
                        cancellationToken,
                        chunkReadTimeout).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
                        {
                            break;
                        }

                        throw new EndOfStreamException(
                            $"Stream ended prematurely for chunk #{task.Chunk.Index}: downloaded {task.Chunk.DownloadedBytes}/{task.Chunk.TotalBytes} bytes.");
                    }

                    await _rateLimiter.ThrottleAsync(bytesRead, cancellationToken).ConfigureAwait(false);

                    // Clamp write length against live remaining bytes to guarantee we never overwrite a stolen range.
                    // 再次按实时剩余字节数钳制写入长度，确保绝不越界覆盖被窃取区间。
                    long remainingBeforeWrite = task.Chunk.GetRemainingBytesSnapshot();
                    int bytesToWrite = (int)Math.Min(bytesRead, remainingBeforeWrite);
                    if (bytesToWrite <= 0)
                    {
                        break;
                    }

                    long writeStart = Stopwatch.GetTimestamp();
                    await RandomAccess.WriteAsync(task.FileHandle, buffer.AsMemory(0, bytesToWrite), task.Chunk.CurrentOffset, cancellationToken).ConfigureAwait(false);
                    _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds);
                    task.Chunk.AdvanceProgress(bytesToWrite);
                    Interlocked.Add(ref _workerMetrics[workerId - 1].DownloadedBytes, bytesToWrite);
                    attemptBytesRead += bytesToWrite;

                    // Per-chunk sustained low-speed circuit breaker: abort slow/degraded TCP connections and retry on a fresh node.
                    // Skip when an explicit user speed limit is active so intentional throttling never triggers false disconnects.
                    // 单分块持续低速熔断器：当单块平均速率持续低于阈值时主动掐断慢连接并重连更优节点（用户主动限速时跳过）。
                    if (_downloadOption.MinChunkSpeedBytesPerSecond > 0 &&
                        _rateLimiter.RateLimitBytesPerSecond <= 0 &&
                        task.Chunk.GetRemainingBytesSnapshot() > 0)
                    {
                        TimeSpan attemptElapsed = Stopwatch.GetElapsedTime(attemptStartTimestamp);
                        if (attemptElapsed >= chunkReadTimeout)
                        {
                            double attemptAvgSpeed = attemptBytesRead / attemptElapsed.TotalSeconds;
                            if (attemptAvgSpeed < _downloadOption.MinChunkSpeedBytesPerSecond)
                            {
                                throw new TimeoutException(
                                    $"Chunk #{task.Chunk.Index} sustained low speed ({attemptAvgSpeed:F0} B/s < {_downloadOption.MinChunkSpeedBytesPerSecond} B/s); reconnecting.");
                            }
                        }
                    }
                }

                attemptSucceeded = true;
            }
            catch (Exception ex)
            {
                attemptRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                throw;
            }
            finally
            {
                if (mirrorManager != null)
                {
                    bool treatAsSuccess = attemptSucceeded || cancellationToken.IsCancellationRequested;
                    mirrorManager.ReleaseUrl(
                        requestUrl,
                        attemptBytesRead,
                        Stopwatch.GetElapsedTime(attemptStartTimestamp),
                        succeeded: treatAsSuccess,
                        isRateLimited: attemptRateLimited);
                }
            }
        }

        private async Task ExecuteHedgedRequestAsync(
            int workerId,
            HedgedChunkWork hedgedWork,
            byte[] buffer,
            CancellationToken schedulerToken)
        {
            CancellationToken raceToken = hedgedWork.Entry.RaceToken;
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, raceToken);
            var ct = linkedCts.Token;

            Interlocked.Increment(ref _activeWorkers);
            Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 1);
            long workStartTimestamp = Stopwatch.GetTimestamp();
            bool slotHeld = false;
            var mirrorManager = hedgedWork.JobTracker.MirrorManager;
            string? leasedUrl = null;
            long leaseStartTimestamp = 0;
            long hedgedBytesRead = 0;
            bool hedgedSucceeded = false;
            bool hedgedRateLimited = false;

            try
            {
                long expectedLength = hedgedWork.EndByte - hedgedWork.StartOffset + 1;
                if (expectedLength <= 0 || hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                await WaitForRateLimitCooldownAsync(ct).ConfigureAwait(false);
                await AcquireTransferSlotAsync(ct).ConfigureAwait(false);
                slotHeld = true;

                if (hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                string requestUrl;
                if (mirrorManager != null)
                {
                    string? excludePrimaryUrl = Volatile.Read(ref hedgedWork.Entry.CurrentUrl) ?? hedgedWork.Url;
                    requestUrl = mirrorManager.AcquireUrl(excludePrimaryUrl);
                    leasedUrl = requestUrl;
                    leaseStartTimestamp = Stopwatch.GetTimestamp();
                }
                else
                {
                    requestUrl = hedgedWork.Url;
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl)
                {
                    Version = _httpClient.DefaultRequestVersion,
                    VersionPolicy = _httpClient.DefaultVersionPolicy
                };
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(hedgedWork.StartOffset, hedgedWork.EndByte);

                using var response = await SendWithHeaderTimeoutAsync(request, ct).ConfigureAwait(false);

                var parentTask = hedgedWork.JobTracker.Task;
                bool isPrimaryUrl = string.Equals(requestUrl, parentTask.Url, StringComparison.Ordinal);
                RetryPolicyHelper.ValidateChunkResponse(
                    response,
                    hedgedWork.Chunk.Index,
                    hedgedWork.StartOffset,
                    expectedEtag: isPrimaryUrl ? parentTask.Etag : null,
                    expectedMimeType: parentTask.MimeType,
                    expectedTotalLength: parentTask.ContentLength,
                    expectedLastModifiedUtc: isPrimaryUrl && parentTask.LastModified != default ? parentTask.LastModified : null);

                await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                TimeSpan chunkReadTimeout = GetEffectiveChunkReadTimeout();

                using var memoryStream = new MemoryStream((int)Math.Min(expectedLength, int.MaxValue));
                while (memoryStream.Length < expectedLength)
                {
                    ct.ThrowIfCancellationRequested();
                    if (hedgedWork.Chunk.IsCompleted)
                    {
                        return;
                    }

                    int toRead = (int)Math.Min(buffer.Length, expectedLength - memoryStream.Length);
                    int bytesRead = await ReadWithIdleTimeoutAsync(
                        networkStream,
                        buffer.AsMemory(0, toRead),
                        readTimeoutCts,
                        ct,
                        chunkReadTimeout).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    hedgedBytesRead += bytesRead;
                    await _rateLimiter.ThrottleAsync(bytesRead, ct).ConfigureAwait(false);
                    memoryStream.Write(buffer, 0, bytesRead);
                }

                if (memoryStream.Length < expectedLength || hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                hedgedSucceeded = true;

                ReadOnlyMemory<byte> payload = memoryStream.TryGetBuffer(out ArraySegment<byte> segment)
                    ? segment.AsMemory(0, (int)expectedLength)
                    : memoryStream.ToArray().AsMemory(0, (int)expectedLength);

                long writeStart = Stopwatch.GetTimestamp();
                await RandomAccess.WriteAsync(hedgedWork.FileHandle, payload, hedgedWork.StartOffset, ct).ConfigureAwait(false);
                _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds);

                if (hedgedWork.JobTracker.TryCompleteByHedge(hedgedWork))
                {
                    TimeSpan elapsed = Stopwatch.GetElapsedTime(workStartTimestamp);
                    Interlocked.Add(ref _workerMetrics[workerId - 1].DownloadedBytes, expectedLength);
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].CompletedChunks);
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].StolenTaskCount);
                    Interlocked.Add(ref _workerMetrics[workerId - 1].StolenBytes, expectedLength);

                    _logger.LogInformation(
                        "Hedged request won: Worker #{WinnerWorkerId} beat Worker #{OriginalWorkerId} on Chunk #{ChunkIndex} ({BytesDownloaded} bytes in {ElapsedMs:F0} ms).",
                        workerId,
                        hedgedWork.OriginalWorkerId,
                        hedgedWork.Chunk.Index,
                        expectedLength,
                        elapsed.TotalMilliseconds);

                    _diagnostics.Report(
                        DiagnosticSeverity.Info,
                        DiagnosticKind.HedgedRaceWon,
                        $"Hedged request won: Worker #{workerId} beat Worker #{hedgedWork.OriginalWorkerId} on Chunk #{hedgedWork.Chunk.Index} ({expectedLength} bytes in {elapsed.TotalMilliseconds:F0} ms).",
                        chunkIndex: hedgedWork.Chunk.Index);

                    HedgedRequestWon?.Invoke(
                        this,
                        new HedgedRequestEventArgs(
                            WinnerWorkerId: workerId,
                            OriginalWorkerId: hedgedWork.OriginalWorkerId,
                            ChunkIndex: hedgedWork.Chunk.Index,
                            BytesDownloaded: expectedLength,
                            Elapsed: elapsed));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted)
            {
                // Original worker or another hedged racer already won, or the download was cancelled.
                // 原 Worker 或其他对冲竞速 Worker 已率先完成，或任务已取消，静默退出。
            }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted)
            {
                // File handle or CTS disposed after chunk/job already completed.
                // 分块或任务完成后句柄已释放，静默退出。
            }
            catch (Exception ex)
            {
                hedgedRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                // Hedged requests are speculative backups and must never fail the download task.
                // 对冲请求属于投机备份，失败时绝不导致主任务报错。
                _logger.LogDebug(
                    ex,
                    "Hedged request attempt by Worker #{WorkerId} on Chunk #{ChunkIndex} did not complete.",
                    workerId,
                    hedgedWork.Chunk.Index);
            }
            finally
            {
                if (leasedUrl != null && mirrorManager != null)
                {
                    mirrorManager.ReleaseUrl(
                        leasedUrl,
                        hedgedBytesRead,
                        Stopwatch.GetElapsedTime(leaseStartTimestamp),
                        succeeded: hedgedSucceeded || ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted,
                        isRateLimited: hedgedRateLimited);
                }

                if (slotHeld)
                {
                    ReleaseTransferSlot();
                }

                hedgedWork.JobTracker.ReleaseHedgeAttempt(hedgedWork);
                Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 0);
                Interlocked.Add(ref _workerMetrics[workerId - 1].ActiveStopwatchTicks, Stopwatch.GetTimestamp() - workStartTimestamp);
                Interlocked.Decrement(ref _activeWorkers);
            }
        }

        private static int? TryExtractStatusCode(Exception ex) => ex switch
        {
            DownloadException dex when dex.StatusCode.HasValue => (int)dex.StatusCode.Value,
            HttpRequestException hre when hre.StatusCode.HasValue => (int)hre.StatusCode.Value,
            _ => null
        };

        private static DiagnosticKind ClassifyChunkFailureKind(Exception ex)
        {
            if (ex is PermissionDeniedException or InsufficientDiskSpaceException or UnauthorizedAccessException)
            {
                return DiagnosticKind.DiskOrPermission;
            }

            if (ex is DownloadException { Category: DownloadErrorCategory.TlsCertificateError } ||
                RetryPolicyHelper.IsTlsCertificateError(ex))
            {
                return DiagnosticKind.TlsError;
            }

            if (ex is DownloadException
                {
                    Category: DownloadErrorCategory.FatalClientError
                        or DownloadErrorCategory.ProtocolViolation
                        or DownloadErrorCategory.RedirectError
                        or DownloadErrorCategory.ResourceChanged
                })
            {
                return DiagnosticKind.FatalHttp;
            }

            return DiagnosticKind.ChunkFailed;
        }

        private sealed class WorkerMetricSlot
        {
            public long DownloadedBytes;
            public int CompletedChunks;
            public int StolenTaskCount;
            public long StolenBytes;
            public long ActiveStopwatchTicks;
            public int IsWorking;
            public long LastSampledBytes;
            public double RecentBps;

            public void Reset()
            {
                Interlocked.Exchange(ref DownloadedBytes, 0);
                Interlocked.Exchange(ref CompletedChunks, 0);
                Interlocked.Exchange(ref StolenTaskCount, 0);
                Interlocked.Exchange(ref StolenBytes, 0);
                Interlocked.Exchange(ref ActiveStopwatchTicks, 0);
                Volatile.Write(ref IsWorking, 0);
                LastSampledBytes = 0;
                RecentBps = 0;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _channel.Writer.TryComplete();

            try
            {
                await _cancellationTokenSource.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Ignore if already disposed.
            }

            NotifyWorkAvailable();
            ReleaseTransferSlot();

            Task[] workersSnapshot;
            lock (_workerPoolLock)
            {
                workersSnapshot = _workerTasks.ToArray();
            }

            bool allWorkersExited = false;
            try
            {
                await Task.WhenAll(workersSnapshot).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                allWorkersExited = true;
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Timed out waiting for worker pool tasks to stop during scheduler disposal.");
            }
            catch
            {
                allWorkersExited = true;
            }

            while (_channel.Reader.TryRead(out var pending))
            {
                pending.JobTracker?.CancelChunk(pending.Chunk);
                pending.Completion?.TrySetCanceled(_cancellationTokenSource.Token);
            }

            if (allWorkersExited)
            {
                _cancellationTokenSource.Dispose();
            }
        }
    }
}