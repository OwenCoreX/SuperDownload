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
        private const int AggressiveMinInitialWorkers = 16;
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
        private const double AdaptiveImprovementThreshold = 1.03;
        private const double DegradationPullbackThreshold = 0.85;
        private const double PullbackFactor = 0.75;
        private const double SoftPullbackFactor = 0.85;
        private const int LowRttHealthyFloor = 8;
        private const int HighRttHealthyFloor = 16;
        private const int HardThrottleFloor = 6;
        private const int LockedDegradationsRequired = 3;
        private const int LockedCleanWindowsForRecovery = 3;
        private const double RttCongestionRatio = 1.75;
        private const double RttCongestionMinDeltaMs = 30.0;
        private const double HeaderLatencyCongestionRatio = 2.0;
        private const double HeaderLatencyCongestionMinDeltaMs = 80.0;

        private readonly HttpClient _httpClient;
        private readonly int _configuredWorkers;
        private readonly int _maxAdaptiveWorkers;
        private readonly int _maxPoolCapacity;
        private readonly int _slowStartThreshold;
        private readonly int _slowStartInitialCap;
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
        private readonly Action<string?, string?, double>? _onSlowConnectionEvicted;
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
        private int _serverHintCaptured;
        private long _lastThroughputSampleTimestamp;
        private long _lastStragglerEvalTimestamp;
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
            DownloadDiagnostics? diagnostics = null,
            Action<string?, string?, double>? onSlowConnectionEvicted = null)
        {
            _httpClient = httpClient ?? new HttpClient();
            _downloadOption = downloadOption ?? new DownloadOption();
            _logger = logger ?? NullLogger<WorkerPoolScheduler>.Instance;
            _diagnostics = diagnostics ?? new DownloadDiagnostics();
            _onSlowConnectionEvicted = onSlowConnectionEvicted;
            _rateLimiter = new TokenBucketRateLimiter(_downloadOption.MaxBytesPerSecond);

            _configuredWorkers = Math.Max(1, _downloadOption.MaxDegreeOfParallelism);
            _maxAdaptiveWorkers = _downloadOption.EnableAdaptiveWorkers
                ? Math.Clamp(_downloadOption.MaxAdaptiveWorkers, 1, 256)
                : _configuredWorkers;
            _maxPoolCapacity = Math.Max(_configuredWorkers, _maxAdaptiveWorkers);
            _slowStartThreshold = Math.Clamp(_downloadOption.SlowStartWorkerThreshold, 1, 256);
            _slowStartInitialCap = Math.Clamp(_downloadOption.SlowStartInitialWorkers, 1, 64);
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
            _adaptiveUpperBound = _downloadOption.EnableAdaptiveWorkers ? _maxAdaptiveWorkers : _configuredWorkers;

            if (_configuredWorkers >= _slowStartThreshold)
            {
                // Aggressive racing mode: start at a bold baseline (at least 16 when configured >= 16)
                // so large downloads saturate high-BDP pipes quickly without sluggish initial ramp-up.
                int initialCap = Math.Max(_slowStartInitialCap, AggressiveMinInitialWorkers);
                _effectiveMaxWorkers = Math.Max(1, Math.Min(initialCap, _configuredWorkers));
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
                    _workerTasks.Add(Task.Run(() => WorkLoopAsync(workerId, _channel.Reader, _cancellationTokenSource.Token)));
                    Volatile.Write(ref _spawnedWorkerCount, workerId);
                }
            }
        }

        /// <summary>
        /// Evaluates slow-start ramp-up, adaptive concurrency probing, and AIMD pullback using throughput, RTT, and retry telemetry
        /// after a post-change handshake warmup cooldown and steady-state sampling window.
        /// 在并发调整后的握手冷静期与稳态采样窗口之后，综合吞吐量、RTT 延迟与重试计数执行慢启动爬坡、自适应探测及 AIMD 主动回退。
        /// </summary>
        public void TickAdaptiveController(double currentSmoothedBytesPerSecond, long remainingBytes, long totalDownloadedBytes = -1)
        {
            long now = Stopwatch.GetTimestamp();
            if (double.IsFinite(currentSmoothedBytesPerSecond) && currentSmoothedBytesPerSecond >= 0)
            {
                Volatile.Write(ref _lastObservedAggregateBps, currentSmoothedBytesPerSecond);
            }
            int newWorkerTarget = 0;
            TaskCompletionSource? slotToRelease = null;
            DownloadTelemetrySnapshot telemetry = _diagnostics.GetTelemetrySnapshot();
            double headerLatencyMs = _diagnostics.ReusedHeaderLatencyMs;

            lock (_throttleLock)
            {
                AdaptiveScalingPhase phase = (AdaptiveScalingPhase)Volatile.Read(ref _adaptivePhase);
                if (phase == AdaptiveScalingPhase.Disabled)
                {
                    return;
                }

                if (_evalStateTimestamp == 0)
                {
                    ResetEvalWindowLocked(now, telemetry.TotalRetryCount, totalDownloadedBytes);
                    return;
                }

                // Respect active HTTP 429/503 Retry-After cooldown.
                long cooldownUntil = Interlocked.Read(ref _rateLimitCooldownUntilTicks);
                if (cooldownUntil > 0 && DateTimeOffset.UtcNow.Ticks < cooldownUntil)
                {
                    return;
                }

                // Pause adaptive scaling while an explicit user speed limit is active.
                if (CurrentSpeedLimitBytesPerSecond > 0)
                {
                    _probeInFlight = false;
                    ResetEvalWindowLocked(now, telemetry.TotalRetryCount, totalDownloadedBytes);
                    return;
                }

                bool hasEnoughWork = _channel.Reader.Count > 0 || remainingBytes >= _effectiveMinStealChunkSize * 4;
                double effectiveRttMs = GetEffectiveRttMs(telemetry, headerLatencyMs);
                int healthyFloor = ComputeHealthyFloor(effectiveRttMs);
                int hardFloor = Math.Min(HardThrottleFloor, _configuredWorkers);

                // Stage 1: Handshake Warmup Cooldown (lets new TCP/TLS/HTTP 206 connections reach steady state).
                // Emergency abort if retries or severe RTT spike appear during warmup.
                if (_evalWindowState == AdaptiveEvalWindowState.Warmup)
                {
                    int warmupRetries = Math.Max(0, telemetry.TotalRetryCount - _warmupStartRetryCount);
                    bool warmupHardThrottle = _lastThrottleEventTimestamp > _evalStateTimestamp ||
                                              warmupRetries >= RetryBurstCongestionThreshold;
                    long lastEvictionTs = Interlocked.Read(ref _lastStragglerEvictionTimestamp);
                    bool recentStragglerEviction = lastEvictionTs >= _evalStateTimestamp;
                    bool severeRttSpike = !recentStragglerEviction &&
                                          IsLatencyCongestedLocked(telemetry.RttMs, headerLatencyMs, severityMultiplier: 1.35);

                    if ((warmupHardThrottle || severeRttSpike) && phase is AdaptiveScalingPhase.SlowStart or AdaptiveScalingPhase.Probing)
                    {
                        int activeFloor = warmupHardThrottle ? hardFloor : healthyFloor;
                        int pullbackTarget = _probeInFlight
                            ? Math.Max(activeFloor, Math.Min(_probePreviousWorkers, ComputePullbackTargetLocked(activeFloor, _effectiveMaxWorkers)))
                            : ComputePullbackTargetLocked(activeFloor, _effectiveMaxWorkers);
                        _logger.LogDebug(
                            "Adaptive warmup aborted early due to congestion (retries={Retries}, hardThrottle={HardThrottle}, rtt={RttMs:F0}ms); pulling back {Previous} -> {Target} workers.",
                            warmupRetries,
                            warmupHardThrottle,
                            telemetry.RttMs,
                            _effectiveMaxWorkers,
                            pullbackTarget);
                        _probeInFlight = false;
                        _consecutiveDegradations = 0;
                        _consecutiveCleanLockedWindows = 0;
                        Volatile.Write(ref _adaptivePhase, (int)(warmupHardThrottle ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                        ApplyWorkerLimitChangeLocked(pullbackTarget, now, telemetry.TotalRetryCount, totalDownloadedBytes, out newWorkerTarget, out slotToRelease);
                        goto ReleaseAndExit;
                    }

                    TimeSpan requiredWarmup = phase == AdaptiveScalingPhase.Throttled
                        ? ThrottleRecoveryCooldown
                        : GetEffectiveWarmupCooldown(effectiveRttMs);
                    if (Stopwatch.GetElapsedTime(_evalStateTimestamp, now) < requiredWarmup)
                    {
                        return;
                    }

                    // Enter steady-state measurement window.
                    _evalWindowState = AdaptiveEvalWindowState.Sampling;
                    _evalStateTimestamp = now;
                    _sampleStartDownloadedBytes = totalDownloadedBytes;
                    _sampleStartRetryCount = telemetry.TotalRetryCount;
                    return;
                }

                // Stage 2: Steady-State Sampling Window.
                TimeSpan requiredSampleWindow = phase == AdaptiveScalingPhase.Locked
                    ? TimeSpan.FromSeconds(Math.Max(LockedMonitorWindow.TotalSeconds, GetEffectiveSampleWindow(effectiveRttMs).TotalSeconds))
                    : GetEffectiveSampleWindow(effectiveRttMs);
                TimeSpan sampleElapsed = Stopwatch.GetElapsedTime(_evalStateTimestamp, now);
                if (sampleElapsed < requiredSampleWindow)
                {
                    return;
                }

                double measuredBps = ComputeMeasuredWindowSpeed(
                    currentSmoothedBytesPerSecond,
                    totalDownloadedBytes,
                    _sampleStartDownloadedBytes,
                    sampleElapsed.TotalSeconds);
                int retryDelta = Math.Max(0, telemetry.TotalRetryCount - _sampleStartRetryCount);
                bool hasThrottleEvent = _lastThrottleEventTimestamp > _evalStateTimestamp;
                // Aggressive racing policy: an isolated single chunk timeout only reconnects that chunk
                // and NEVER slashes pool concurrency; only real 429/503/reset-burst throttles or >= 3 retries in one window count as congestion.
                bool hasNewRetries = hasThrottleEvent || retryDelta >= RetryBurstCongestionThreshold;
                long lastEvictionInSample = Interlocked.Read(ref _lastStragglerEvictionTimestamp);
                bool recentEviction = lastEvictionInSample > 0 &&
                                      (lastEvictionInSample >= _evalStateTimestamp ||
                                       Stopwatch.GetElapsedTime(lastEvictionInSample, now) < GetEffectiveWarmupCooldown(effectiveRttMs));
                bool latencyCongested = !recentEviction && IsLatencyCongestedLocked(telemetry.RttMs, headerLatencyMs);
                bool anyCongestion = hasNewRetries || latencyCongested;
                int floor = hasNewRetries ? hardFloor : healthyFloor;

                if (!anyCongestion && measuredBps > 0)
                {
                    UpdateHealthyBaselinesLocked(telemetry.RttMs, headerLatencyMs);
                }

                if (phase == AdaptiveScalingPhase.SlowStart)
                {
                    EvaluateSlowStartLocked(
                        now,
                        measuredBps,
                        hasEnoughWork,
                        anyCongestion,
                        hasNewRetries,
                        floor,
                        effectiveRttMs,
                        telemetry.TotalRetryCount,
                        totalDownloadedBytes,
                        out newWorkerTarget,
                        out slotToRelease);
                }
                else if (phase == AdaptiveScalingPhase.Probing)
                {
                    EvaluateProbingLocked(
                        now,
                        measuredBps,
                        hasEnoughWork,
                        anyCongestion,
                        hasNewRetries,
                        floor,
                        effectiveRttMs,
                        telemetry.TotalRetryCount,
                        totalDownloadedBytes,
                        out newWorkerTarget,
                        out slotToRelease);
                }
                else if (phase == AdaptiveScalingPhase.Locked)
                {
                    EvaluateLockedMonitorLocked(
                        now,
                        measuredBps,
                        hasEnoughWork,
                        hasNewRetries,
                        latencyCongested,
                        recentEviction,
                        floor,
                        effectiveRttMs,
                        telemetry.TotalRetryCount,
                        totalDownloadedBytes,
                        out newWorkerTarget,
                        out slotToRelease);
                }
                else if (phase == AdaptiveScalingPhase.Throttled)
                {
                    EvaluateThrottledRecoveryLocked(
                        now,
                        measuredBps,
                        hasEnoughWork,
                        anyCongestion,
                        telemetry.TotalRetryCount,
                        totalDownloadedBytes,
                        out newWorkerTarget,
                        out slotToRelease);
                }
            }

        ReleaseAndExit:
            if (newWorkerTarget > 0)
            {
                EnsureWorkersSpawned(newWorkerTarget);
            }

            if (slotToRelease != null)
            {
                slotToRelease.TrySetResult();
                NotifyWorkAvailable();
            }

            EvaluateRelativeStragglers(now);
        }

        /// <summary>
        /// IDM-style relative straggler eviction: compares every steady-state active worker against the pool median
        /// speed and softly cancels/reconnects persistent bottom outliers (&lt; 25% of median for 2 consecutive checks)
        /// without penalizing adaptive concurrency or depleting hard retry budgets.
        /// 相对慢速淘汰算法：对比所有已过慢启动期的活跃 Worker 速率与全局中位数速度，
        /// 当某条连接连续两次低于中位数的 25% 且仍有足够剩余字节时，温和断开重连至更优节点/边缘 IP，
        /// 且不计入错误重试、不触发自适应降并发。
        /// </summary>
        private void EvaluateRelativeStragglers(long now)
        {
            if (CurrentSpeedLimitBytesPerSecond > 0)
            {
                Interlocked.Exchange(ref _lastStragglerEvalTimestamp, now);
                return;
            }

            double effectiveRttMs = GetLiveEffectiveRttMs();
            TimeSpan evalInterval = TimeSpan.FromSeconds(Math.Clamp(Math.Max(1.5, effectiveRttMs / 1000.0 * 3.0), 1.5, 6.0));
            long lastEval = Interlocked.Read(ref _lastStragglerEvalTimestamp);
            if (lastEval != 0 && Stopwatch.GetElapsedTime(lastEval, now) < evalInterval)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _lastStragglerEvalTimestamp, now, lastEval) != lastEval)
            {
                return;
            }

            int spawned = Math.Clamp(Volatile.Read(ref _spawnedWorkerCount), 0, _workerMetrics.Length);
            if (spawned < StragglerMinSteadyWorkers)
            {
                return;
            }

            TimeSpan graceWindow = GetEffectiveLowSpeedGraceWindow(GetEffectiveChunkReadTimeout());
            var eligible = new List<(int WorkerIndex, WorkerMetricSlot Slot, double SpeedBps, int ChunkIndex)>(spawned);

            for (int i = 0; i < spawned; i++)
            {
                WorkerMetricSlot slot = _workerMetrics[i];
                if (Volatile.Read(ref slot.IsWorking) == 0)
                {
                    Volatile.Write(ref slot.ConsecutiveSlowTicks, 0);
                    continue;
                }

                long attemptStart = Interlocked.Read(ref slot.ActiveAttemptStartTimestamp);
                if (attemptStart <= 0 || Stopwatch.GetElapsedTime(attemptStart, now) < graceWindow)
                {
                    Volatile.Write(ref slot.ConsecutiveSlowTicks, 0);
                    continue;
                }

                long remaining = Interlocked.Read(ref slot.ActiveChunkRemainingBytes);
                if (remaining < StragglerMinRemainingBytes)
                {
                    Volatile.Write(ref slot.ConsecutiveSlowTicks, 0);
                    continue;
                }

                if (Volatile.Read(ref slot.ActiveAttemptChunkIndex) < 0)
                {
                    continue;
                }

                double elapsedSec = Stopwatch.GetElapsedTime(attemptStart, now).TotalSeconds;
                long attemptBytes = Interlocked.Read(ref slot.ActiveAttemptBytes);
                double avgBps = elapsedSec > 0.1 ? attemptBytes / elapsedSec : 0;
                double liveBps = slot.RecentBps > 0 ? Math.Min(avgBps, slot.RecentBps) : avgBps;
                if (!double.IsFinite(liveBps) || liveBps < 0)
                {
                    continue;
                }

                eligible.Add((i, slot, liveBps, Volatile.Read(ref slot.ActiveAttemptChunkIndex)));
            }

            if (eligible.Count < StragglerMinSteadyWorkers)
            {
                for (int i = 0; i < eligible.Count; i++)
                {
                    Volatile.Write(ref eligible[i].Slot.ConsecutiveSlowTicks, 0);
                }

                return;
            }

            double[] speeds = new double[eligible.Count];
            for (int i = 0; i < eligible.Count; i++)
            {
                speeds[i] = eligible[i].SpeedBps;
            }

            Array.Sort(speeds);
            int mid = speeds.Length / 2;
            double medianBps = speeds.Length % 2 == 0
                ? (speeds[mid - 1] + speeds[mid]) * 0.5
                : speeds[mid];

            if (medianBps < StragglerMinMedianBps)
            {
                for (int i = 0; i < eligible.Count; i++)
                {
                    Volatile.Write(ref eligible[i].Slot.ConsecutiveSlowTicks, 0);
                }

                return;
            }

            double slowThresholdBps = medianBps * StragglerMedianRatio;
            for (int i = 0; i < eligible.Count; i++)
            {
                var item = eligible[i];
                if (item.SpeedBps < slowThresholdBps)
                {
                    int slowTicks = Interlocked.Increment(ref item.Slot.ConsecutiveSlowTicks);
                    if (slowTicks >= StragglerConsecutiveTicksRequired)
                    {
                        if (item.Slot.TryRequestEviction(out int chunkIdx))
                        {
                            Interlocked.Exchange(ref _lastStragglerEvictionTimestamp, now);
                            Volatile.Write(ref item.Slot.ConsecutiveSlowTicks, 0);
                            string? slowHost = Volatile.Read(ref item.Slot.ActiveHost);
                            string? remoteIp = _diagnostics.GetTelemetrySnapshot().RemoteIp;
                            _onSlowConnectionEvicted?.Invoke(slowHost, remoteIp, item.SpeedBps);
                            _diagnostics.Report(
                                DiagnosticSeverity.Info,
                                DiagnosticKind.StragglerEvicted,
                                $"Chunk #{chunkIdx} evicted slow connection ({item.SpeedBps / 1024.0:F0} KB/s < 25% of median {medianBps / 1024.0:F0} KB/s); reconnecting on fresh socket/IP.",
                                chunkIndex: chunkIdx);
                        }
                    }
                }
                else
                {
                    Volatile.Write(ref item.Slot.ConsecutiveSlowTicks, 0);
                }
            }
        }

        private void EvaluateSlowStartLocked(
            long now,
            double measuredBps,
            bool hasEnoughWork,
            bool anyCongestion,
            bool hasNewRetries,
            int floor,
            double effectiveRttMs,
            int currentRetries,
            long currentDownloadedBytes,
            out int newWorkerTarget,
            out TaskCompletionSource? slotToRelease)
        {
            newWorkerTarget = 0;
            slotToRelease = null;

            int upperCap = Math.Min(_configuredWorkers, _adaptiveUpperBound);

            // First valid steady-state sample establishes baseline at initial low concurrency.
            if (!_probeInFlight)
            {
                if (measuredBps <= 0)
                {
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                    return;
                }

                if (anyCongestion)
                {
                    int target = ComputePullbackTargetLocked(floor, _effectiveMaxWorkers);
                    _bestWorkers = target;
                    _bestThroughputBps = measuredBps;
                    Volatile.Write(ref _adaptivePhase, (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                    return;
                }

                _bestWorkers = _effectiveMaxWorkers;
                _bestThroughputBps = measuredBps;
                _probeBaselineBps = measuredBps;
                _probePreviousWorkers = _effectiveMaxWorkers;

                if (_effectiveMaxWorkers >= upperCap)
                {
                    FinishSlowStartToNextPhaseLocked(now, currentRetries, currentDownloadedBytes);
                    return;
                }

                if (hasEnoughWork)
                {
                    int step = GetSlowStartStepSize(effectiveRttMs, _effectiveMaxWorkers);
                    int next = Math.Min(upperCap, _effectiveMaxWorkers + step);
                    _probeInFlight = true;
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                }
                else
                {
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                }

                return;
            }

            // Evaluate the in-flight slow-start step.
            if (anyCongestion || measuredBps < _probeBaselineBps)
            {
                int rollbackTarget = anyCongestion
                    ? Math.Max(floor, Math.Min(_bestWorkers, ComputePullbackTargetLocked(floor, _effectiveMaxWorkers)))
                    : Math.Max(floor, _bestWorkers);

                _logger.LogDebug(
                    "Slow-start pullback ({BaselineBps:F0} -> {CurrentBps:F0} B/s, congestion={Congestion}); reverting {Current} -> {Optimal} workers.",
                    _probeBaselineBps,
                    measuredBps,
                    anyCongestion,
                    _effectiveMaxWorkers,
                    rollbackTarget);

                _probeInFlight = false;
                _consecutiveDegradations = 0;
                Volatile.Write(ref _adaptivePhase, (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(rollbackTarget, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                return;
            }

            bool improved = _probeBaselineBps > 0 && measuredBps >= _probeBaselineBps * AdaptiveImprovementThreshold;
            if (!improved)
            {
                int optimal = Math.Max(floor, _bestWorkers);
                _logger.LogDebug(
                    "Slow-start diminishing returns ({BaselineBps:F0} -> {CurrentBps:F0} B/s); locking at {Optimal} workers.",
                    _probeBaselineBps,
                    measuredBps,
                    optimal);

                _probeInFlight = false;
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                ApplyWorkerLimitChangeLocked(optimal, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                return;
            }

            // Slow-start step succeeded cleanly!
            _bestWorkers = _effectiveMaxWorkers;
            _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
            _probeBaselineBps = measuredBps;
            _probePreviousWorkers = _effectiveMaxWorkers;

            if (_effectiveMaxWorkers >= upperCap)
            {
                _probeInFlight = false;
                FinishSlowStartToNextPhaseLocked(now, currentRetries, currentDownloadedBytes);
            }
            else if (hasEnoughWork)
            {
                // HyStart multiplicative fast ramp-up (+50% capped at +16) while Retry == 0,
                // RTT stays within 1.25x baseline, and throughput scales strongly (>= +15%).
                bool strongGrowth = _probeBaselineBps > 0 && measuredBps >= _probeBaselineBps * HyStartImprovementThreshold;
                bool rttStable = _baselineRttMs <= 0 || effectiveRttMs <= _baselineRttMs * HyStartRttHeadroomRatio;
                int step = (!hasNewRetries && strongGrowth && rttStable)
                    ? Math.Clamp((int)Math.Ceiling(_effectiveMaxWorkers * 0.5), WorkerStepSize, SlowStartMaxStepSize)
                    : GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                int next = Math.Min(upperCap, _effectiveMaxWorkers + step);
                _probeInFlight = true;
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
            }
            else
            {
                _probeInFlight = false;
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
        }

        private void FinishSlowStartToNextPhaseLocked(long now, int currentRetries, long currentDownloadedBytes)
        {
            _probeInFlight = false;
            if (_downloadOption.EnableAdaptiveWorkers && _adaptiveUpperBound > _effectiveMaxWorkers)
            {
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Probing);
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
            else if (_downloadOption.EnableAdaptiveWorkers)
            {
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
            else
            {
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Disabled);
            }
        }

        private void EvaluateProbingLocked(
            long now,
            double measuredBps,
            bool hasEnoughWork,
            bool anyCongestion,
            bool hasNewRetries,
            int floor,
            double effectiveRttMs,
            int currentRetries,
            long currentDownloadedBytes,
            out int newWorkerTarget,
            out TaskCompletionSource? slotToRelease)
        {
            newWorkerTarget = 0;
            slotToRelease = null;

            int upperCap = Math.Min(_maxAdaptiveWorkers, _adaptiveUpperBound);
            if (!_downloadOption.EnableAdaptiveWorkers || upperCap <= _configuredWorkers)
            {
                _probeInFlight = false;
                Volatile.Write(ref _adaptivePhase, (int)(_downloadOption.EnableAdaptiveWorkers ? AdaptiveScalingPhase.Locked : AdaptiveScalingPhase.Disabled));
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                return;
            }

            if (!_probeInFlight)
            {
                if (anyCongestion)
                {
                    int target = ComputePullbackTargetLocked(floor, _effectiveMaxWorkers);
                    _consecutiveDegradations = 0;
                    Volatile.Write(ref _adaptivePhase, (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                    return;
                }

                if (_effectiveMaxWorkers >= upperCap)
                {
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                    return;
                }

                if (!hasEnoughWork || measuredBps <= 0)
                {
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                    return;
                }

                _bestWorkers = _effectiveMaxWorkers;
                _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                _probeBaselineBps = measuredBps;
                _probePreviousWorkers = _effectiveMaxWorkers;
                int probeStep = GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                int next = Math.Min(upperCap, _effectiveMaxWorkers + probeStep);
                _probeInFlight = true;

                _logger.LogDebug(
                    "Adaptive probing: scaling workers from {Previous} to {Next} (baseline {BaselineBps:F0} B/s).",
                    _probePreviousWorkers,
                    next,
                    _probeBaselineBps);

                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                return;
            }

            // Evaluate an active probe step.
            if (anyCongestion)
            {
                int target = Math.Max(floor, Math.Min(_probePreviousWorkers, ComputePullbackTargetLocked(floor, _effectiveMaxWorkers)));
                _logger.LogDebug(
                    "Adaptive probe hit congestion ({BaselineBps:F0} -> {CurrentBps:F0} B/s, retries={HasRetries}); pulling back {Current} -> {Target} workers.",
                    _probeBaselineBps,
                    measuredBps,
                    hasNewRetries,
                    _effectiveMaxWorkers,
                    target);

                _probeInFlight = false;
                _consecutiveDegradations = 0;
                Volatile.Write(ref _adaptivePhase, (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                return;
            }

            bool improved = _probeBaselineBps > 0 && measuredBps >= _probeBaselineBps * AdaptiveImprovementThreshold;
            if (improved)
            {
                _bestWorkers = _effectiveMaxWorkers;
                _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                _logger.LogDebug(
                    "Adaptive probe committed at {Workers} workers ({BaselineBps:F0} -> {CurrentBps:F0} B/s).",
                    _effectiveMaxWorkers,
                    _probeBaselineBps,
                    measuredBps);

                if (_effectiveMaxWorkers >= upperCap)
                {
                    _probeInFlight = false;
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                }
                else if (hasEnoughWork)
                {
                    _probeBaselineBps = measuredBps;
                    _probePreviousWorkers = _effectiveMaxWorkers;
                    int probeStep = GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                    int next = Math.Min(upperCap, _effectiveMaxWorkers + probeStep);
                    _probeInFlight = true;
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                }
                else
                {
                    _probeInFlight = false;
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                }
            }
            else
            {
                int reverted = Math.Max(floor, _probePreviousWorkers);
                _logger.LogDebug(
                    "Adaptive probe plateaued ({BaselineBps:F0} -> {CurrentBps:F0} B/s); reverting from {CurrentWorkers} to {OptimalWorkers} and locking.",
                    _probeBaselineBps,
                    measuredBps,
                    _effectiveMaxWorkers,
                    reverted);

                _probeInFlight = false;
                _consecutiveDegradations = 0;
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                ApplyWorkerLimitChangeLocked(reverted, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
            }
        }

        private void EvaluateLockedMonitorLocked(
            long now,
            double measuredBps,
            bool hasEnoughWork,
            bool hasNewRetries,
            bool latencyCongested,
            bool recentEviction,
            int floor,
            double effectiveRttMs,
            int currentRetries,
            long currentDownloadedBytes,
            out int newWorkerTarget,
            out TaskCompletionSource? slotToRelease)
        {
            newWorkerTarget = 0;
            slotToRelease = null;

            // Ignore temporary throughput dips caused by soft straggler eviction reconnects.
            if (recentEviction && !hasNewRetries)
            {
                _consecutiveDegradations = 0;
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                return;
            }

            bool speedDegraded = hasEnoughWork &&
                                 ActiveWorkers >= Math.Max(2, _effectiveMaxWorkers / 2) &&
                                 _bestThroughputBps > 0 &&
                                 measuredBps > 0 &&
                                 measuredBps < _bestThroughputBps * DegradationPullbackThreshold;

            // Only count throughput degradation toward pullback when accompanied by real latency congestion
            // or retries; when Retry == 0 and RTT is healthy, cutting workers only worsens per-connection-capped speeds.
            if (speedDegraded && (hasNewRetries || latencyCongested))
            {
                _consecutiveDegradations++;
                _consecutiveCleanLockedWindows = 0;
            }
            else if (hasNewRetries || latencyCongested)
            {
                _consecutiveCleanLockedWindows = 0;
            }
            else
            {
                _consecutiveDegradations = 0;
                if (measuredBps > _bestThroughputBps)
                {
                    _bestThroughputBps = measuredBps;
                }

                if (hasEnoughWork && measuredBps > 0)
                {
                    _consecutiveCleanLockedWindows++;
                }
            }

            if (hasNewRetries || (latencyCongested && _consecutiveDegradations >= LockedDegradationsRequired))
            {
                if (_effectiveMaxWorkers > floor)
                {
                    double factor = hasNewRetries ? PullbackFactor : SoftPullbackFactor;
                    int target = ComputePullbackTargetLocked(floor, _effectiveMaxWorkers, factor);
                    _logger.LogDebug(
                        "Adaptive steady-state AIMD pullback: reducing workers {Previous} -> {Target} (bps={Bps:F0}, best={BestBps:F0}, retries={Retries}, latencyCongested={LatencyCongested}).",
                        _effectiveMaxWorkers,
                        target,
                        measuredBps,
                        _bestThroughputBps,
                        hasNewRetries,
                        latencyCongested);

                    _consecutiveDegradations = 0;
                    _consecutiveCleanLockedWindows = 0;
                    _bestWorkers = target;
                    // Reset baseline after pullback so the lower worker count establishes a fresh baseline
                    // instead of comparing against the higher-concurrency peak and spiraling downward.
                    _bestThroughputBps = 0;

                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                    return;
                }
            }

            if (_lastLockedProbeTimestamp == 0)
            {
                _lastLockedProbeTimestamp = now;
            }

            // If we were previously pulled back below configured concurrency and the link is now completely clean,
            // cautiously step back up so a transient dip never permanently traps the download at low concurrency.
            int recoveryCap = Math.Min(_configuredWorkers, _adaptiveUpperBound);
            if (!hasNewRetries &&
                !latencyCongested &&
                hasEnoughWork &&
                _effectiveMaxWorkers < recoveryCap &&
                _consecutiveCleanLockedWindows >= LockedCleanWindowsForRecovery)
            {
                int step = GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                int next = Math.Min(recoveryCap, _effectiveMaxWorkers + step);
                _consecutiveCleanLockedWindows = 0;
                _lastLockedProbeTimestamp = now;
                _probePreviousWorkers = _effectiveMaxWorkers;
                _probeBaselineBps = measuredBps;
                _probeInFlight = true;
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Probing);
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                return;
            }

            // BBR-style periodic ProbeBW: after 25s of clean Retry==0 steady state below MaxAdaptiveWorkers,
            // launch a proportional upward probe to harvest any newly available bandwidth.
            int probeBwCap = Math.Min(_maxAdaptiveWorkers, _adaptiveUpperBound);
            if (_downloadOption.EnableAdaptiveWorkers &&
                !hasNewRetries &&
                !latencyCongested &&
                hasEnoughWork &&
                measuredBps > 0 &&
                _effectiveMaxWorkers < probeBwCap &&
                Stopwatch.GetElapsedTime(_lastLockedProbeTimestamp, now) >= LockedProbeBwInterval)
            {
                int step = GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                int next = Math.Min(probeBwCap, _effectiveMaxWorkers + step);
                if (next > _effectiveMaxWorkers)
                {
                    _lastLockedProbeTimestamp = now;
                    _consecutiveCleanLockedWindows = 0;
                    _probePreviousWorkers = _effectiveMaxWorkers;
                    _probeBaselineBps = measuredBps;
                    _probeInFlight = true;
                    _logger.LogDebug(
                        "BBR ProbeBW periodic re-probe: testing {Previous} -> {Next} workers (baseline {BaselineBps:F0} B/s).",
                        _effectiveMaxWorkers,
                        next,
                        measuredBps);
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Probing);
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
                    return;
                }
            }

            ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
        }

        private void EvaluateThrottledRecoveryLocked(
            long now,
            double measuredBps,
            bool hasEnoughWork,
            bool anyCongestion,
            int currentRetries,
            long currentDownloadedBytes,
            out int newWorkerTarget,
            out TaskCompletionSource? slotToRelease)
        {
            newWorkerTarget = 0;
            slotToRelease = null;

            int upperCap = Math.Min(_downloadOption.EnableAdaptiveWorkers ? _maxAdaptiveWorkers : _configuredWorkers, _adaptiveUpperBound);
            if (anyCongestion || !hasEnoughWork || _effectiveMaxWorkers >= upperCap)
            {
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: !anyCongestion);
                return;
            }

            int next = Math.Min(upperCap, _effectiveMaxWorkers + ThrottleRecoveryStepSize);
            if (next > _effectiveMaxWorkers)
            {
                _logger.LogDebug(
                    "Throttled recovery: cautiously stepping workers {Previous} -> {Next} after clean cooldown (bps={Bps:F0}).",
                    _effectiveMaxWorkers,
                    next,
                    measuredBps);

                _bestWorkers = _effectiveMaxWorkers;
                if (measuredBps > 0)
                {
                    _bestThroughputBps = measuredBps;
                }

                _probePreviousWorkers = _effectiveMaxWorkers;
                _probeBaselineBps = measuredBps;
                _probeInFlight = false;
                Volatile.Write(ref _adaptivePhase, (int)(_downloadOption.EnableAdaptiveWorkers ? AdaptiveScalingPhase.Probing : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget, out slotToRelease);
            }
            else
            {
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
        }

        private void ResetEvalWindowLocked(long now, int currentRetries, long currentDownloadedBytes, bool skipWarmup = false)
        {
            _evalWindowState = skipWarmup ? AdaptiveEvalWindowState.Sampling : AdaptiveEvalWindowState.Warmup;
            _evalStateTimestamp = now;
            _warmupStartRetryCount = currentRetries;
            _sampleStartRetryCount = currentRetries;
            _sampleStartDownloadedBytes = currentDownloadedBytes;
        }

        private void ApplyWorkerLimitChangeLocked(
            int newWorkers,
            long now,
            int currentRetries,
            long currentDownloadedBytes,
            out int spawnTarget,
            out TaskCompletionSource? slotToRelease)
        {
            int previous = _effectiveMaxWorkers;
            _effectiveMaxWorkers = newWorkers;
            _lastLockedProbeTimestamp = now;
            ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: false);

            if (newWorkers > previous)
            {
                spawnTarget = newWorkers;
                slotToRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                spawnTarget = 0;
                slotToRelease = null;
            }
        }

        private int ComputeHealthyFloor(double effectiveRttMs)
        {
            int targetFloor = effectiveRttMs > HighRttThresholdMs
                ? HighRttHealthyFloor
                : Math.Max(LowRttHealthyFloor, _configuredWorkers / 4);
            return Math.Max(1, Math.Min(_configuredWorkers, targetFloor));
        }

        private int ComputePullbackTargetLocked(int floor, int currentWorkers, double factor = PullbackFactor)
        {
            int scaled = (int)Math.Floor(currentWorkers * factor);
            if (scaled >= currentWorkers && currentWorkers > floor)
            {
                scaled = currentWorkers - 1;
            }

            return Math.Max(floor, scaled);
        }

        private void UpdateHealthyBaselinesLocked(double rttMs, double headerLatencyMs)
        {
            if (double.IsFinite(rttMs) && rttMs > 0)
            {
                if (_baselineRttMs <= 0 || rttMs < _baselineRttMs)
                {
                    _baselineRttMs = rttMs;
                }
                else if (rttMs <= _baselineRttMs * 1.25)
                {
                    _baselineRttMs = 0.95 * _baselineRttMs + 0.05 * rttMs;
                }
            }

            if (double.IsFinite(headerLatencyMs) && headerLatencyMs > 0)
            {
                if (_baselineHeaderLatencyMs <= 0 || headerLatencyMs < _baselineHeaderLatencyMs)
                {
                    _baselineHeaderLatencyMs = headerLatencyMs;
                }
                else if (headerLatencyMs <= _baselineHeaderLatencyMs * 1.25)
                {
                    _baselineHeaderLatencyMs = 0.95 * _baselineHeaderLatencyMs + 0.05 * headerLatencyMs;
                }
            }
        }

        private bool IsLatencyCongestedLocked(double rttMs, double headerLatencyMs, double severityMultiplier = 1.0)
        {
            if (_baselineRttMs > 0 && double.IsFinite(rttMs) && rttMs > 0)
            {
                double rttThreshold = Math.Max(
                    _baselineRttMs * RttCongestionRatio * severityMultiplier,
                    _baselineRttMs + RttCongestionMinDeltaMs * severityMultiplier);
                if (rttMs >= rttThreshold)
                {
                    return true;
                }
            }

            if (_baselineHeaderLatencyMs > 0 && double.IsFinite(headerLatencyMs) && headerLatencyMs > 0)
            {
                double headerThreshold = Math.Max(
                    _baselineHeaderLatencyMs * HeaderLatencyCongestionRatio * severityMultiplier,
                    _baselineHeaderLatencyMs + HeaderLatencyCongestionMinDeltaMs * severityMultiplier);
                if (headerLatencyMs >= headerThreshold)
                {
                    return true;
                }
            }

            return false;
        }

        private double GetEffectiveRttMs(DownloadTelemetrySnapshot telemetry, double headerLatencyMs = 0)
        {
            if (double.IsFinite(telemetry.RttMs) && telemetry.RttMs > 0)
            {
                return telemetry.RttMs;
            }

            return double.IsFinite(headerLatencyMs) && headerLatencyMs > 0 ? headerLatencyMs : 0.0;
        }

        private double GetLiveEffectiveRttMs()
        {
            return GetEffectiveRttMs(_diagnostics.GetTelemetrySnapshot(), _diagnostics.ReusedHeaderLatencyMs);
        }

        private static int GetSlowStartStepSize(double effectiveRttMs, int currentWorkers)
        {
            if (effectiveRttMs > VeryHighRttThresholdMs)
            {
                return Math.Clamp(currentWorkers / 3, VeryHighRttSlowStartStepSize, 12);
            }

            if (effectiveRttMs > HighRttThresholdMs)
            {
                return Math.Clamp((int)Math.Ceiling(currentWorkers * 0.5), HighRttSlowStartStepSize, SlowStartMaxStepSize);
            }

            return Math.Clamp(currentWorkers, WorkerStepSize, SlowStartMaxStepSize);
        }

        private static int GetProbeStepSize(double effectiveRttMs, int currentWorkers)
        {
            int proportional = Math.Clamp(currentWorkers / 4, WorkerStepSize, SlowStartMaxStepSize);
            if (effectiveRttMs > VeryHighRttThresholdMs)
            {
                return Math.Clamp(currentWorkers / 6, VeryHighRttWorkerStepSize, 12);
            }

            return effectiveRttMs > HighRttThresholdMs
                ? Math.Clamp(currentWorkers / 4, HighRttWorkerStepSize, SlowStartMaxStepSize)
                : proportional;
        }

        private static TimeSpan GetEffectiveWarmupCooldown(double effectiveRttMs)
        {
            if (effectiveRttMs <= 0)
            {
                return AdaptiveWarmupCooldown;
            }

            double seconds = Math.Clamp(Math.Max(AdaptiveWarmupCooldown.TotalSeconds, effectiveRttMs / 1000.0 * 4.0), AdaptiveWarmupCooldown.TotalSeconds, 8.0);
            return TimeSpan.FromSeconds(seconds);
        }

        private static TimeSpan GetEffectiveSampleWindow(double effectiveRttMs)
        {
            if (effectiveRttMs <= 0)
            {
                return AdaptiveSampleWindow;
            }

            double seconds = Math.Clamp(Math.Max(AdaptiveSampleWindow.TotalSeconds, effectiveRttMs / 1000.0 * 3.0), AdaptiveSampleWindow.TotalSeconds, 6.0);
            return TimeSpan.FromSeconds(seconds);
        }

        private static double ComputeMeasuredWindowSpeed(
            double currentSmoothedBytesPerSecond,
            long currentDownloadedBytes,
            long sampleStartDownloadedBytes,
            double elapsedSeconds)
        {
            if (currentDownloadedBytes >= 0 &&
                sampleStartDownloadedBytes >= 0 &&
                currentDownloadedBytes >= sampleStartDownloadedBytes &&
                elapsedSeconds > 0.1)
            {
                double windowBps = (currentDownloadedBytes - sampleStartDownloadedBytes) / elapsedSeconds;
                if (double.IsFinite(windowBps) && windowBps > 0)
                {
                    return windowBps;
                }
            }

            return double.IsFinite(currentSmoothedBytesPerSecond) && currentSmoothedBytesPerSecond > 0
                ? currentSmoothedBytesPerSecond
                : 0.0;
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
            TimeSpan triggerDelay = GetEffectiveHedgeTriggerDelay();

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
            TimeSpan triggerDelay = GetEffectiveHedgeTriggerDelay();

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

        private TimeSpan GetEffectiveHedgeTriggerDelay()
        {
            TimeSpan configured = _downloadOption.HedgeTriggerDelay > TimeSpan.Zero
                ? _downloadOption.HedgeTriggerDelay
                : TimeSpan.FromSeconds(3);
            double rttMs = GetLiveEffectiveRttMs();
            if (rttMs <= HighRttThresholdMs)
            {
                return configured;
            }

            double scaledSeconds = Math.Clamp(Math.Max(configured.TotalSeconds, rttMs / 1000.0 * 4.0), configured.TotalSeconds, 15.0);
            return TimeSpan.FromSeconds(scaledSeconds);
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

            double rttMs = GetLiveEffectiveRttMs();
            TimeSpan effective = configured;
            if (rttMs > HighRttThresholdMs)
            {
                // High-RTT links need extra tolerance for transient retransmissions before aborting as zombie sockets.
                double rttScaledSeconds = Math.Max(configured.TotalSeconds, rttMs / 1000.0 * 8.0);
                effective = TimeSpan.FromSeconds(rttScaledSeconds);
            }

            if (effective < minTimeout)
            {
                return minTimeout;
            }

            return effective > maxTimeout ? maxTimeout : effective;
        }

        private TimeSpan GetEffectiveLowSpeedGraceWindow(TimeSpan chunkReadTimeout)
        {
            double rttMs = GetLiveEffectiveRttMs();
            if (rttMs < 50.0)
            {
                return chunkReadTimeout;
            }

            double baseSeconds = chunkReadTimeout.TotalSeconds;
            double graceSeconds;
            if (rttMs <= HighRttThresholdMs)
            {
                // Smoothly widen observation window across medium RTT (50..300ms).
                graceSeconds = baseSeconds + ((rttMs - 50.0) * 0.01);
            }
            else
            {
                // High RTT (>300ms): give TCP slow-start enough round trips (at least 10s, up to 25s) before aborting.
                graceSeconds = Math.Clamp(Math.Max(10.0, rttMs / 1000.0 * 10.0), 10.0, 25.0);
            }

            double maxSeconds = Math.Max(baseSeconds, Math.Min(_downloadOption.ReadIdleTimeout.TotalSeconds, 30.0));
            return TimeSpan.FromSeconds(Math.Clamp(graceSeconds, baseSeconds, maxSeconds));
        }

        private TimeSpan GetEffectiveRecentSpeedWindow()
        {
            double rttMs = GetLiveEffectiveRttMs();
            if (rttMs <= HighRttThresholdMs)
            {
                return TimeSpan.FromSeconds(3.0);
            }

            return TimeSpan.FromSeconds(Math.Clamp(rttMs / 1000.0 * 4.0, 4.0, 8.0));
        }

        private void NotifyRateLimited(TimeSpan? retryAfter)
        {
            int previousLimit;
            int newLimit;
            int floor = Math.Min(HardThrottleFloor, _configuredWorkers);
            long now = Stopwatch.GetTimestamp();
            int currentRetries = _diagnostics.GetTelemetrySnapshot().TotalRetryCount;

            lock (_throttleLock)
            {
                previousLimit = _effectiveMaxWorkers;
                int rollbackTarget = _probeInFlight
                    ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit / 2)
                    : previousLimit / 2;
                newLimit = Math.Max(floor, rollbackTarget);
                ApplyThrottleRollbackLocked(now, previousLimit, newLimit, currentRetries, retryAfter);
            }

            if (newLimit < previousLimit)
            {
                _logger.LogWarning(
                    "HTTP 429 rate limit triggered: throttling effective concurrency from {PreviousLimit} to {NewLimit} and entering cooldown.",
                    previousLimit,
                    newLimit);
            }
        }

        private void NotifyServerOverloaded(TimeSpan? retryAfter)
        {
            int previousLimit;
            int newLimit;
            int floor = Math.Min(HardThrottleFloor, _configuredWorkers);
            long now = Stopwatch.GetTimestamp();
            int currentRetries = _diagnostics.GetTelemetrySnapshot().TotalRetryCount;

            lock (_throttleLock)
            {
                previousLimit = _effectiveMaxWorkers;
                int rollbackTarget = _probeInFlight
                    ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit - WorkerStepSize)
                    : Math.Max(floor, (int)(previousLimit * PullbackFactor));
                newLimit = Math.Max(floor, rollbackTarget);
                ApplyThrottleRollbackLocked(now, previousLimit, newLimit, currentRetries, retryAfter);
            }

            if (newLimit < previousLimit)
            {
                _logger.LogWarning(
                    "HTTP 503 service unavailable triggered: rolling back effective concurrency from {PreviousLimit} to {NewLimit} and entering cooldown.",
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
            int currentRetries = _diagnostics.GetTelemetrySnapshot().TotalRetryCount;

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
                    int floor = Math.Min(HardThrottleFloor, _configuredWorkers);
                    previousLimit = _effectiveMaxWorkers;
                    int rollbackTarget = _probeInFlight
                        ? Math.Min(_probePreviousWorkers - WorkerStepSize, previousLimit / 2)
                        : previousLimit / 2;
                    newLimit = Math.Max(floor, rollbackTarget);
                    _lastBurstThrottleTimestamp = now;
                    ApplyThrottleRollbackLocked(now, previousLimit, newLimit, currentRetries, retryAfter: null);
                    throttled = newLimit < previousLimit;
                }
            }

            if (throttled)
            {
                _logger.LogWarning(
                    "Detected connection reset burst ({BurstCount} resets in 2s); rolling back effective concurrency from {PreviousLimit} to {NewLimit} and entering cooldown.",
                    burstCount,
                    previousLimit,
                    newLimit);
            }

            return burstCount;
        }

        private void ApplyThrottleRollbackLocked(
            long now,
            int previousLimit,
            int newLimit,
            int currentRetries,
            TimeSpan? retryAfter)
        {
            _effectiveMaxWorkers = newLimit;
            _adaptiveUpperBound = Math.Max(newLimit, Math.Min(_adaptiveUpperBound, previousLimit - 1));
            _probeInFlight = false;
            _consecutiveDegradations = 0;
            _bestWorkers = newLimit;
            _bestThroughputBps = 0;
            _lastThrottleEventTimestamp = now;
            ResetEvalWindowLocked(now, currentRetries, -1, skipWarmup: false);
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
            long connectionsBefore = _diagnostics.NewConnections;
            long requestStart = Stopwatch.GetTimestamp();

            try
            {
                var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    headerCts.Token).ConfigureAwait(false);
                if (_diagnostics.NewConnections == connectionsBefore)
                {
                    _diagnostics.ObserveReusedHeaderLatency(Stopwatch.GetElapsedTime(requestStart).TotalMilliseconds);
                }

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
                            _logger.LogDebug(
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
                        _logger.LogDebug(
                            ex,
                            "Single-stream retry detail for task {TaskId} (attempt {Attempt}/{MaxRetries}).",
                            task.Id,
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

        private bool HasCandidateWork(ChannelReader<DownloadChunkTask> channelReader)
        {
            if (channelReader.TryPeek(out _))
            {
                return true;
            }

            if (_downloadOption.EnableWorkStealing &&
                ActiveWorkers < Math.Min(EffectiveMaxWorkers, _maxWorkStealConcurrency))
            {
                foreach (var job in _activeJobs.Values)
                {
                    var (chunkIdx, remaining) = job.GetSlowestActiveChunkSnapshot();
                    if (chunkIdx.HasValue && remaining >= _effectiveMinStealChunkSize * 2)
                    {
                        return true;
                    }
                }
            }

            if (_downloadOption.EnableHedgedRequests && HasHedgeableStraggler())
            {
                return true;
            }

            return false;
        }

        private bool TryReserveWorkerSlot(out Task slotSignal)
        {
            lock (_throttleLock)
            {
                if (_activeWorkerSlots < _effectiveMaxWorkers)
                {
                    _activeWorkerSlots++;
                    slotSignal = Task.CompletedTask;
                    return true;
                }

                slotSignal = _slotSignal.Task;
                return false;
            }
        }

        private void ReleaseWorkerSlot()
        {
            TaskCompletionSource toRelease;
            lock (_throttleLock)
            {
                if (_activeWorkerSlots > 0)
                {
                    _activeWorkerSlots--;
                }

                toRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            toRelease.TrySetResult();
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

                    if (!HasCandidateWork(channelReader))
                    {
                        if (channelReader.Completion.IsCompleted)
                        {
                            break;
                        }

                        await workSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    // Enforce effective concurrency cap before dequeuing/stealing/hedging so excess workers stay parked after AIMD pullback.
                    // 在出队、窃取或对冲前严格执行有效并发上限，确保主动回退后多余 Worker 立即休眠回收。
                    if (!TryReserveWorkerSlot(out Task slotSignal))
                    {
                        if (channelReader.Completion.IsCompleted)
                        {
                            break;
                        }

                        await slotSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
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
                    }
                    finally
                    {
                        ReleaseWorkerSlot();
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
            int stragglerEvictions = 0;

            for (int retryCount = 1; ; )
            {
                await WaitForRateLimitCooldownAsync(cancellationToken).ConfigureAwait(false);
                await AcquireTransferSlotAsync(cancellationToken).ConfigureAwait(false);
                bool slotHeld = true;
                string? lastAttemptUrl = null;
                WorkerMetricSlot slot = _workerMetrics[workerId - 1];
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                slot.BeginAttempt(task.Chunk.Index, task.Chunk.GetRemainingBytesSnapshot(), attemptCts);

                try
                {
                    await ExecuteSingleAttemptAsync(
                        workerId,
                        task,
                        buffer,
                        forceHttp11,
                        excludeUrl,
                        url => lastAttemptUrl = url,
                        attemptCts.Token).ConfigureAwait(false);
                    NotifyChunkSuccess();
                    return;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                        slot.ConsumeEvictionRequest())
                {
                    excludeUrl = lastAttemptUrl;
                    stragglerEvictions++;
                    if (stragglerEvictions <= MaxStragglerEvictionsPerChunk)
                    {
                        // Soft eviction: reconnect promptly on a fresh socket/IP without counting as a hard retry
                        // or triggering AIMD concurrency pullback.
                        ReleaseTransferSlot();
                        slotHeld = false;
                        await Task.Delay(TimeSpan.FromMilliseconds(150 + Random.Shared.Next(0, 150)), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    // Exceeded soft eviction cap for this chunk; stop evicting and treat as normal transient retry if allowed.
                    if (retryCount <= _downloadOption.MaxConsecutiveRetries)
                    {
                        retryCount++;
                        ReleaseTransferSlot();
                        slotHeld = false;
                        await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    throw;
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
                        _logger.LogDebug(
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
                    _logger.LogDebug(
                        ex,
                        "Chunk #{ChunkIndex} retry detail (attempt {Attempt}/{MaxRetries}).",
                        task.Chunk.Index,
                        retryCount,
                        _downloadOption.MaxConsecutiveRetries);

                    retryCount++;

                    // Release concurrency slot before waiting so other workers are not blocked during backoff.
                    // 在退避等待前释放并发槽位，避免等待期间占用有效并发名额。
                    ReleaseTransferSlot();
                    slotHeld = false;

                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    slot.EndAttempt();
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
                // In Auto mode, prefer independent HTTP/1.1 TCP pipes for multi-chunk ranged downloads so every worker
                // gets its own TCP congestion window, avoids HTTP/2 single-connection HoL blocking, and maximizes Multi-IP striping.
                // Auto 模式下多线程分块默认使用 HTTP/1.1 独立 TCP 管道，避免 HTTP/2 单连接队头阻塞并吃满多 IP 条带化。
                if (forceHttp11 || _downloadOption.HttpVersionMode == HttpVersionMode.Auto)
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
                TimeSpan lowSpeedGraceWindow = GetEffectiveLowSpeedGraceWindow(chunkReadTimeout);
                TimeSpan recentSpeedWindow = GetEffectiveRecentSpeedWindow();
                attemptStartTimestamp = Stopwatch.GetTimestamp();
                WorkerMetricSlot activeSlot = _workerMetrics[workerId - 1];
                Volatile.Write(ref activeSlot.ActiveHost, Uri.TryCreate(requestUrl, UriKind.Absolute, out Uri? reqUri) ? reqUri.Host : null);
                Interlocked.Exchange(ref activeSlot.ActiveAttemptStartTimestamp, attemptStartTimestamp);
                Interlocked.Exchange(ref activeSlot.ActiveAttemptBytes, 0);
                Interlocked.Exchange(ref activeSlot.ActiveChunkRemainingBytes, task.Chunk.GetRemainingBytesSnapshot());
                long recentWindowStartTimestamp = attemptStartTimestamp;
                long recentWindowBytesRead = 0;

                // Adaptive large buffer (256 KiB for large chunks >= 8 MiB or high-speed links > 20 MB/s)
                // paired with Ping-Pong double buffering so network ReadAsync overlaps 100% with disk RandomAccess.WriteAsync.
                // 自适应大缓冲区（单块 >= 8 MiB 或高速任务 > 20 MB/s 时自动升至 256 KiB）配合 Ping-Pong 双缓冲实现网络读与磁盘写 100% 重叠。
                int effectiveReadBufferSize = _bufferSize;
                if (_bufferSize < AdaptiveLargeBufferSize &&
                    (task.Chunk.TotalBytes >= LargeChunkBufferThresholdBytes ||
                     Volatile.Read(ref _lastObservedAggregateBps) >= HighSpeedBufferThresholdBps))
                {
                    effectiveReadBufferSize = AdaptiveLargeBufferSize;
                }

                byte[]? rentedPrimary = effectiveReadBufferSize > _bufferSize
                    ? ArrayPool<byte>.Shared.Rent(effectiveReadBufferSize)
                    : null;
                byte[] rentedSecondary = ArrayPool<byte>.Shared.Rent(effectiveReadBufferSize);
                byte[] readBuf = rentedPrimary ?? buffer;
                byte[] writeBuf = rentedSecondary;

                ValueTask pendingWrite = ValueTask.CompletedTask;
                bool hasPendingWrite = false;
                long pendingWriteStart = 0;
                int pendingWriteBytes = 0;
                long nextWriteOffset = task.Chunk.CurrentOffset;

                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        long liveRemaining = task.Chunk.GetRemainingBytesSnapshot() - pendingWriteBytes;
                        if (liveRemaining <= 0)
                        {
                            // Chunk completed (including when its trailing range was stolen and shrunk to the current offset).
                            // 当前分块已完成（含尾部被其他 Worker 窃取后提前收缩到当前位置的情况）。
                            break;
                        }

                        int toRead = (int)Math.Min(effectiveReadBufferSize, liveRemaining);
                        int bytesRead = await ReadWithIdleTimeoutAsync(
                            networkStream,
                            readBuf.AsMemory(0, toRead),
                            readTimeoutCts,
                            cancellationToken,
                            chunkReadTimeout).ConfigureAwait(false);

                        // Await previous overlapped disk write before swapping buffers or advancing chunk progress.
                        if (hasPendingWrite)
                        {
                            await pendingWrite.ConfigureAwait(false);
                            _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(pendingWriteStart).TotalMilliseconds);
                            task.Chunk.AdvanceProgress(pendingWriteBytes);
                            hasPendingWrite = false;
                            pendingWriteBytes = 0;
                        }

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

                        // Swap Ping-Pong buffers and kick off overlapped asynchronous disk write immediately.
                        (readBuf, writeBuf) = (writeBuf, readBuf);
                        long writeOffset = nextWriteOffset;
                        nextWriteOffset += bytesToWrite;
                        pendingWriteStart = Stopwatch.GetTimestamp();
                        pendingWriteBytes = bytesToWrite;
                        pendingWrite = RandomAccess.WriteAsync(task.FileHandle, writeBuf.AsMemory(0, bytesToWrite), writeOffset, cancellationToken);
                        hasPendingWrite = true;

                        Interlocked.Add(ref activeSlot.DownloadedBytes, bytesToWrite);
                        Interlocked.Add(ref activeSlot.ActiveAttemptBytes, bytesToWrite);
                        Interlocked.Exchange(ref activeSlot.ActiveChunkRemainingBytes, Math.Max(0L, remainingBeforeWrite - bytesToWrite));
                        attemptBytesRead += bytesToWrite;
                        recentWindowBytesRead += bytesToWrite;

                        // RTT-aware per-chunk sustained low-speed circuit breaker:
                        // waits for an RTT-scaled grace window and checks BOTH cumulative and recent-window throughput
                        // so TCP slow-start connections that are actively ramping up are never prematurely aborted.
                        // RTT 自适应单分块持续低速熔断器：在高 RTT 链路自动放宽观察窗口，并同时检查累计均速与近期滑动速度，
                        // 避免误杀仍在 TCP 慢启动爬坡阶段的正常连接（用户主动限速时跳过）。
                        if (_downloadOption.MinChunkSpeedBytesPerSecond > 0 &&
                            _rateLimiter.RateLimitBytesPerSecond <= 0 &&
                            remainingBeforeWrite - bytesToWrite > 0)
                        {
                            long nowTs = Stopwatch.GetTimestamp();
                            TimeSpan attemptElapsed = Stopwatch.GetElapsedTime(attemptStartTimestamp, nowTs);
                            TimeSpan recentElapsed = Stopwatch.GetElapsedTime(recentWindowStartTimestamp, nowTs);

                            if (attemptElapsed >= lowSpeedGraceWindow && recentElapsed >= recentSpeedWindow)
                            {
                                double attemptAvgSpeed = attemptBytesRead / attemptElapsed.TotalSeconds;
                                double recentAvgSpeed = recentWindowBytesRead / recentElapsed.TotalSeconds;
                                if (attemptAvgSpeed < _downloadOption.MinChunkSpeedBytesPerSecond &&
                                    recentAvgSpeed < _downloadOption.MinChunkSpeedBytesPerSecond)
                                {
                                    throw new TimeoutException(
                                        $"Chunk #{task.Chunk.Index} sustained low speed (avg {attemptAvgSpeed:F0} B/s, recent {recentAvgSpeed:F0} B/s < {_downloadOption.MinChunkSpeedBytesPerSecond} B/s over {attemptElapsed.TotalSeconds:F1}s); reconnecting.");
                                }

                                recentWindowStartTimestamp = nowTs;
                                recentWindowBytesRead = 0;
                            }
                            else if (recentElapsed >= recentSpeedWindow)
                            {
                                recentWindowStartTimestamp = nowTs;
                                recentWindowBytesRead = 0;
                            }
                        }
                    }

                    if (hasPendingWrite)
                    {
                        await pendingWrite.ConfigureAwait(false);
                        _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(pendingWriteStart).TotalMilliseconds);
                        task.Chunk.AdvanceProgress(pendingWriteBytes);
                        hasPendingWrite = false;
                        pendingWriteBytes = 0;
                    }
                }
                finally
                {
                    if (hasPendingWrite)
                    {
                        try
                        {
                            await pendingWrite.ConfigureAwait(false);
                            task.Chunk.AdvanceProgress(pendingWriteBytes);
                        }
                        catch
                        {
                            // Ensure the in-flight RandomAccess.WriteAsync finishes before returning buffers to ArrayPool.
                        }
                    }

                    ArrayPool<byte>.Shared.Return(rentedSecondary);
                    if (rentedPrimary != null)
                    {
                        ArrayPool<byte>.Shared.Return(rentedPrimary);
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

                bool useHttp11ForHedge = _downloadOption.HttpVersionMode == HttpVersionMode.Auto;
                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl)
                {
                    Version = useHttp11ForHedge ? HttpVersion.Version11 : _httpClient.DefaultRequestVersion,
                    VersionPolicy = useHttp11ForHedge ? HttpVersionPolicy.RequestVersionExact : _httpClient.DefaultVersionPolicy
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
            private readonly object _attemptLock = new();
            private CancellationTokenSource? _attemptCts;

            public long DownloadedBytes;
            public int CompletedChunks;
            public int StolenTaskCount;
            public long StolenBytes;
            public long ActiveStopwatchTicks;
            public int IsWorking;
            public long LastSampledBytes;
            public double RecentBps;
            public long ActiveAttemptStartTimestamp;
            public long ActiveAttemptBytes;
            public long ActiveChunkRemainingBytes;
            public int ActiveAttemptChunkIndex = -1;
            public string? ActiveHost;
            public int ConsecutiveSlowTicks;
            private int _evictionRequested;

            public void BeginAttempt(int chunkIndex, long remainingBytes, CancellationTokenSource attemptCts)
            {
                lock (_attemptLock)
                {
                    _attemptCts = attemptCts;
                    Interlocked.Exchange(ref _evictionRequested, 0);
                    Volatile.Write(ref ConsecutiveSlowTicks, 0);
                    Volatile.Write(ref ActiveAttemptChunkIndex, chunkIndex);
                    Interlocked.Exchange(ref ActiveAttemptStartTimestamp, 0);
                    Interlocked.Exchange(ref ActiveAttemptBytes, 0);
                    Interlocked.Exchange(ref ActiveChunkRemainingBytes, remainingBytes);
                }
            }

            public void EndAttempt()
            {
                lock (_attemptLock)
                {
                    _attemptCts = null;
                    Volatile.Write(ref ActiveAttemptChunkIndex, -1);
                    Volatile.Write(ref ActiveHost, null);
                    Interlocked.Exchange(ref ActiveAttemptStartTimestamp, 0);
                    Interlocked.Exchange(ref ActiveAttemptBytes, 0);
                    Interlocked.Exchange(ref ActiveChunkRemainingBytes, 0);
                    Volatile.Write(ref ConsecutiveSlowTicks, 0);
                }
            }

            public bool TryRequestEviction(out int chunkIndex)
            {
                CancellationTokenSource? cts;
                lock (_attemptLock)
                {
                    chunkIndex = ActiveAttemptChunkIndex;
                    cts = _attemptCts;
                    if (cts == null || chunkIndex < 0 || Interlocked.CompareExchange(ref _evictionRequested, 1, 0) != 0)
                    {
                        return false;
                    }
                }

                try
                {
                    cts.Cancel();
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }

            public bool ConsumeEvictionRequest() => Interlocked.Exchange(ref _evictionRequested, 0) != 0;

            public void Reset()
            {
                EndAttempt();
                Interlocked.Exchange(ref DownloadedBytes, 0);
                Interlocked.Exchange(ref CompletedChunks, 0);
                Interlocked.Exchange(ref StolenTaskCount, 0);
                Interlocked.Exchange(ref StolenBytes, 0);
                Interlocked.Exchange(ref ActiveStopwatchTicks, 0);
                Volatile.Write(ref IsWorking, 0);
                LastSampledBytes = 0;
                RecentBps = 0;
                Interlocked.Exchange(ref _evictionRequested, 0);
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