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
        AdaptiveScalingPhase AdaptivePhase,
        DownloadStrategy RequestedStrategy = DownloadStrategy.Auto,
        DownloadStrategy EffectiveStrategy = DownloadStrategy.Conservative,
        int HedgeStartedCount = 0,
        int HedgeWonCount = 0,
        double RateLimitCooldownRemainingSeconds = 0.0,
        int StrategyDowngradeCount = 0,
        int AvailableMirrors = 0,
        int TotalMirrors = 0,
        double StrategyElapsedSeconds = 0.0);

    public partial class WorkerPoolScheduler : IAsyncDisposable
    {
        private enum AdaptiveEvalWindowState
        {
            Warmup = 0,
            Sampling = 1
        }

        private static readonly TimeSpan AdaptiveWarmupCooldown = TimeSpan.FromSeconds(1.2);
        private static readonly TimeSpan AdaptiveSampleWindow = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan LockedMonitorWindow = TimeSpan.FromSeconds(3.0);
        private static readonly TimeSpan LockedProbeBwInterval = TimeSpan.FromSeconds(15.0);
        private static readonly TimeSpan ThrottleRecoveryCooldown = TimeSpan.FromSeconds(4.0);
        private const int SlowStartMaxStepSize = 24;
        private const int HighRttSlowStartStepSize = 8;
        private const int VeryHighRttSlowStartStepSize = 4;
        private const int WorkerStepSize = 8;
        private const int HighRttWorkerStepSize = 8;
        private const int VeryHighRttWorkerStepSize = 4;
        private const int ThrottleRecoveryStepSize = 4;
        private const int RetryBurstCongestionThreshold = 3;
        private const double HighRttThresholdMs = 300.0;
        private const double VeryHighRttThresholdMs = 800.0;
        private const double HyStartImprovementThreshold = 1.12;
        private const double HyStartRttHeadroomRatio = 1.30;
        private const int AdaptiveLargeBufferSize = 256 * 1024;
        private const long LargeChunkBufferThresholdBytes = 8L * 1024 * 1024;
        private const double HighSpeedBufferThresholdBps = 20.0 * 1024.0 * 1024.0;
        private const int StragglerMinSteadyWorkers = 6;
        private const double StragglerMinMedianBps = 128.0 * 1024.0;
        private const double StragglerMedianRatio = 0.25;
        private const long StragglerMinRemainingBytes = 1024L * 1024L;
        private const int StragglerConsecutiveTicksRequired = 2;
        private const int MaxStragglerEvictionsPerChunk = 2;
        private int _maxActiveHedgedRequests;
        private int _tailOnlyMaxActiveChunks;
        private double? _tailMinProgressRatio;
        private double _hedgeSlowSpeedRatio;
        private const double LowSpeedDynamicShareRatio = 0.20;
        private const double LowSpeedMinFloorBps = 1024.0;
        private const double LowSpeedColdStartCapBps = 4096.0;
        private const int MaxLowSpeedReconnectsPerChunk = 2;
        private const double AdaptiveImprovementThreshold = 1.03;
        private const double DegradationPullbackThreshold = 0.85;
        private const double PullbackFactor = 0.75;
        private const double SoftPullbackFactor = 0.85;
        private const int LowRttHealthyFloor = 4;
        private const int HighRttHealthyFloor = 6;
        private const int HardThrottleFloor = 4;
        private const int LockedDegradationsRequired = 3;
        private const int LockedCleanWindowsForRecovery = 3;
        private const double RttCongestionRatio = 1.75;
        private const double RttCongestionMinDeltaMs = 30.0;
        private const double RttCongestionMinAbsoluteMs = 100.0;
        private const double HeaderLatencyCongestionRatio = 2.0;
        private const double HeaderLatencyCongestionMinDeltaMs = 80.0;
        private const double HeaderLatencyCongestionMinAbsoluteMs = 250.0;

        private readonly HttpClient _httpClient;
        private int _configuredWorkers;
        private int _maxAdaptiveWorkers;
        private readonly int _globalConcurrencyLimit;
        private readonly int _userConcurrencyCap;
        private readonly int _maxPoolCapacity;
        private readonly int _slowStartThreshold;
        private int _slowStartInitialCap;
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
        private readonly TimeProvider _timeProvider;
        private readonly Action<string?, string?, double>? _onSlowConnectionEvicted;
        private long _effectiveMinStealChunkSize;
        private readonly int _maxWorkStealConcurrency;
        private readonly DownloadStrategy _requestedStrategy;
        private int _currentStrategy;
        private bool _runtimeEnableAdaptiveWorkers;
        private bool _runtimeEnableWorkStealing;
        private bool _runtimeEnableHedgedRequests;
        private TimeSpan _runtimeHedgeTriggerDelay;
        private int _runtimeMaxHedgedCopiesPerChunk;
        private long _runtimeMinChunkSpeedBps;
        private TimeSpan _runtimeChunkReadTimeout;
        private TimeSpan _runtimeReadIdleTimeout;
        private int _runtimeMaxConsecutiveRetries;
        private TimeSpan _runtimeMaxRetryDelay;
        private int _runtimeRateLimitOr6xxCount;
        private int _runtimeIdleTimeoutOrResetCount;
        private int _runtimeThrottleRollbackCount;
        private long _strategyLastEvalTimestamp;
        private long _strategyLastSwitchTimestamp;
        private long _strategyActiveSinceTimestamp;
        private int _strategyWindowStartRateLimitCount;
        private int _strategyWindowStartTimeoutResetCount;
        private int _strategyWindowStartTotalRetries;
        private int _strategyWindowStartThrottleRollbackCount;
        private long _strategyWindowStartBytes;
        private double _strategyPreviousWindowBps;
        private int _strategyDowngradeCount;
        private bool _hasRateLimitDowngradedFromAggressive;
        private int _aggressiveRecoveryCount;
        private double? _strategyInitialProbeLatencyMs;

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
        private int _adaptiveUpperBound;
        private int _spawnedWorkerCount;
        private int _adaptivePhase;
        private AdaptiveEvalWindowState _evalWindowState;
        private long _evalStateTimestamp;
        private long _sampleStartDownloadedBytes;
        private int _sampleStartRetryCount;
        private int _warmupStartRetryCount;
        private bool _probeInFlight;
        private double _probeBaselineBps;
        private int _probePreviousWorkers;
        private int _bestWorkers;
        private double _bestThroughputBps;
        private double _baselineRttMs;
        private double _baselineHeaderLatencyMs;
        private int _consecutiveDegradations;
        private int _consecutiveCleanLockedWindows;
        private long _lastLockedProbeTimestamp;
        private long _lastStragglerEvictionTimestamp;
        private double _lastObservedAggregateBps;
        private int _activeWorkerSlots;
        private int _activeTransfers;
        private long _rateLimitCooldownUntilTicks;
        private int _activeWorkers;
        private int _activeHedgeWorkers;
        private int _hedgeStartedCount;
        private int _hedgeWonCount;
        private int _serverHintCaptured;
        private long _lastThroughputSampleTimestamp;
        private long _lastStragglerEvalTimestamp;
        private double _lastFastestWorkerBps;
        private double _lastSlowestWorkerBps;
        private int _disposed;

        /// <summary>
        /// Global hard concurrency limit resolved from <see cref="DownloadOption.GlobalMaxConcurrencyLimit"/> (default: 64).
        /// 生效的全局硬性并发上限（默认 64）。
        /// </summary>
        public int GlobalConcurrencyLimit => _globalConcurrencyLimit;

        /// <summary>
        /// Effective concurrency ceiling combining <see cref="GlobalConcurrencyLimit"/> and <see cref="DownloadOption.AutoMaxConcurrencyCap"/>.
        /// 结合全局硬上限与用户可选并发天花板后的最终有效并发上限。
        /// </summary>
        public int EffectiveConcurrencyCeiling => _userConcurrencyCap;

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
            DownloadDiagnostics? diagnostics = null,
            Action<string?, string?, double>? onSlowConnectionEvicted = null,
            TimeProvider? timeProvider = null)
        {
            _httpClient = httpClient ?? new HttpClient();
            _downloadOption = downloadOption ?? new DownloadOption();
            _logger = logger ?? NullLogger<WorkerPoolScheduler>.Instance;
            _diagnostics = diagnostics ?? new DownloadDiagnostics();
            _onSlowConnectionEvicted = onSlowConnectionEvicted;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _rateLimiter = new TokenBucketRateLimiter(_downloadOption.MaxBytesPerSecond);

            _requestedStrategy = _downloadOption.Strategy;
            DownloadStrategy initialEffective = _requestedStrategy == DownloadStrategy.Auto
                ? DownloadStrategy.Conservative
                : _requestedStrategy;

            _globalConcurrencyLimit = _downloadOption.GetGlobalMaxConcurrencyLimit();
            _userConcurrencyCap = _downloadOption.GetEffectiveConcurrencyCeiling();

            _configuredWorkers = Math.Clamp(_downloadOption.MaxDegreeOfParallelism, 1, _userConcurrencyCap);
            _maxAdaptiveWorkers = _downloadOption.EnableAdaptiveWorkers
                ? Math.Clamp(_downloadOption.MaxAdaptiveWorkers, _configuredWorkers, _userConcurrencyCap)
                : _configuredWorkers;
            int minAutoPoolCapacity = _requestedStrategy == DownloadStrategy.Auto
                ? _userConcurrencyCap
                : 1;
            _maxPoolCapacity = Math.Clamp(
                Math.Max(minAutoPoolCapacity, Math.Max(_configuredWorkers, _maxAdaptiveWorkers)),
                1,
                _userConcurrencyCap);
            _slowStartThreshold = Math.Clamp(_downloadOption.SlowStartWorkerThreshold, 1, _globalConcurrencyLimit);
            _slowStartInitialCap = Math.Clamp(_downloadOption.SlowStartInitialWorkers, 1, _userConcurrencyCap);
            _bufferSize = Math.Max(4096, _downloadOption.BufferSize);

            _maxWorkStealConcurrency = _downloadOption.MaxWorkStealConcurrency > 0
                ? _downloadOption.MaxWorkStealConcurrency
                : _maxPoolCapacity;

            ApplyStrategyProfileLocked(initialEffective, resetPoolLimits: false);
            Volatile.Write(ref _strategyActiveSinceTimestamp, _timeProvider.GetTimestamp());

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
            Volatile.Write(ref _hedgeStartedCount, 0);
            Volatile.Write(ref _hedgeWonCount, 0);
            _evalWindowState = AdaptiveEvalWindowState.Warmup;
            _evalStateTimestamp = 0;
            _sampleStartDownloadedBytes = -1;
            _sampleStartRetryCount = 0;
            _warmupStartRetryCount = 0;
            _probeInFlight = false;
            _probeBaselineBps = 0;
            _bestThroughputBps = 0;
            _baselineRttMs = 0;
            _baselineHeaderLatencyMs = 0;
            _consecutiveDegradations = 0;
            _consecutiveCleanLockedWindows = 0;
            _lastLockedProbeTimestamp = 0;
            Interlocked.Exchange(ref _lastStragglerEvictionTimestamp, 0);
            Volatile.Write(ref _lastObservedAggregateBps, 0);
            _adaptiveUpperBound = _runtimeEnableAdaptiveWorkers ? _maxAdaptiveWorkers : _configuredWorkers;

            if (_configuredWorkers >= _slowStartThreshold)
            {
                // Start at SlowStartInitialWorkers (default 8) and ramp up only if throughput scales cleanly.
                // 从 SlowStartInitialWorkers（默认 8）起步慢启动爬坡，避免高延迟弱网开局即打满并发连接。
                _effectiveMaxWorkers = Math.Max(1, Math.Min(_slowStartInitialCap, _configuredWorkers));
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.SlowStart);
            }
            else
            {
                _effectiveMaxWorkers = _configuredWorkers;
                AdaptiveScalingPhase initialPhase =
                    (_runtimeEnableAdaptiveWorkers && _maxAdaptiveWorkers > _configuredWorkers)
                        ? AdaptiveScalingPhase.Probing
                        : AdaptiveScalingPhase.Disabled;
                Volatile.Write(ref _adaptivePhase, (int)initialPhase);
            }

            _probePreviousWorkers = _effectiveMaxWorkers;
            _bestWorkers = _effectiveMaxWorkers;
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
                    _workerTasks.Add(Task.Run(() =>
                        WorkLoopAsync(workerId, _channel.Reader, _cancellationTokenSource.Token)));
                    Volatile.Write(ref _spawnedWorkerCount, workerId);
                }
            }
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

        public async ValueTask EnqueueChunkAsync(DownloadChunkTask downloadChunkTask,
            CancellationToken cancellationToken = default)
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