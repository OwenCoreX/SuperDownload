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
    public partial class WorkerPoolScheduler
    {
        /// <summary>
        /// Evaluates slow-start ramp-up, adaptive concurrency probing, and AIMD pullback using throughput, RTT, and retry telemetry
        /// after a post-change handshake warmup cooldown and steady-state sampling window.
        /// 在并发调整后的握手冷静期与稳态采样窗口之后，综合吞吐量、RTT 延迟与重试计数执行慢启动爬坡、自适应探测及 AIMD 主动回退。
        /// </summary>
        public void TickAdaptiveController(double currentSmoothedBytesPerSecond, long remainingBytes,
            long totalDownloadedBytes = -1)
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
                                          IsLatencyCongestedLocked(telemetry.RttMs, headerLatencyMs,
                                              severityMultiplier: 1.35);

                    if ((warmupHardThrottle || severeRttSpike) &&
                        phase is AdaptiveScalingPhase.SlowStart or AdaptiveScalingPhase.Probing)
                    {
                        int activeFloor = warmupHardThrottle ? hardFloor : healthyFloor;
                        int pullbackTarget = _probeInFlight
                            ? Math.Max(activeFloor,
                                Math.Min(_probePreviousWorkers,
                                    ComputePullbackTargetLocked(activeFloor, _effectiveMaxWorkers)))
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
                        Volatile.Write(ref _adaptivePhase,
                            (int)(warmupHardThrottle ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                        ApplyWorkerLimitChangeLocked(pullbackTarget, now, telemetry.TotalRetryCount,
                            totalDownloadedBytes, out newWorkerTarget, out slotToRelease);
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
                    ? TimeSpan.FromSeconds(Math.Max(LockedMonitorWindow.TotalSeconds,
                        GetEffectiveSampleWindow(effectiveRttMs).TotalSeconds))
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
                                       Stopwatch.GetElapsedTime(lastEvictionInSample, now) <
                                       GetEffectiveWarmupCooldown(effectiveRttMs));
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
            EvaluateAutoStrategy(now, currentSmoothedBytesPerSecond, totalDownloadedBytes, telemetry);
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
            TimeSpan evalInterval =
                TimeSpan.FromSeconds(Math.Clamp(Math.Max(1.5, effectiveRttMs / 1000.0 * 3.0), 1.5, 6.0));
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
                    if (!hasNewRetries && (_bestThroughputBps <= 0 || measuredBps >= _bestThroughputBps))
                    {
                        _bestWorkers = _effectiveMaxWorkers;
                        _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                        Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                        ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                        return;
                    }

                    int target = ComputePullbackTargetLocked(floor, _effectiveMaxWorkers);
                    _bestWorkers = target;
                    _bestThroughputBps = measuredBps;
                    Volatile.Write(ref _adaptivePhase,
                        (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes,
                        out newWorkerTarget, out slotToRelease);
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
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                        out slotToRelease);
                }
                else
                {
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                }

                return;
            }

            // Evaluate the in-flight slow-start step.
            bool improved = _probeBaselineBps > 0 && measuredBps >= _probeBaselineBps * AdaptiveImprovementThreshold;
            if (anyCongestion)
            {
                if (!hasNewRetries && improved)
                {
                    _bestWorkers = _effectiveMaxWorkers;
                    _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                    _probeInFlight = false;
                    _consecutiveDegradations = 0;
                    _logger.LogDebug(
                        "Slow-start latency inflation with throughput gain ({BaselineBps:F0} -> {CurrentBps:F0} B/s); locking at {Workers} workers without pullback.",
                        _probeBaselineBps,
                        measuredBps,
                        _effectiveMaxWorkers);
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                    return;
                }

                int rollbackTarget = hasNewRetries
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
                Volatile.Write(ref _adaptivePhase,
                    (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(rollbackTarget, now, currentRetries, currentDownloadedBytes,
                    out newWorkerTarget, out slotToRelease);
                return;
            }

            if (measuredBps < _probeBaselineBps)
            {
                int rollbackTarget = Math.Max(floor, _bestWorkers);

                _logger.LogDebug(
                    "Slow-start pullback ({BaselineBps:F0} -> {CurrentBps:F0} B/s, congestion=False); reverting {Current} -> {Optimal} workers.",
                    _probeBaselineBps,
                    measuredBps,
                    _effectiveMaxWorkers,
                    rollbackTarget);

                _probeInFlight = false;
                _consecutiveDegradations = 0;
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                ApplyWorkerLimitChangeLocked(rollbackTarget, now, currentRetries, currentDownloadedBytes,
                    out newWorkerTarget, out slotToRelease);
                return;
            }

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
                ApplyWorkerLimitChangeLocked(optimal, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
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
                bool strongGrowth = _probeBaselineBps > 0 &&
                                    measuredBps >= _probeBaselineBps * HyStartImprovementThreshold;
                bool rttStable = _baselineRttMs <= 0 || effectiveRttMs <= _baselineRttMs * HyStartRttHeadroomRatio;
                int step = (!hasNewRetries && strongGrowth && rttStable)
                    ? Math.Clamp((int)Math.Ceiling(_effectiveMaxWorkers * 0.5), WorkerStepSize, SlowStartMaxStepSize)
                    : GetProbeStepSize(effectiveRttMs, _effectiveMaxWorkers);
                int next = Math.Min(upperCap, _effectiveMaxWorkers + step);
                _probeInFlight = true;
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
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
            if (_runtimeEnableAdaptiveWorkers && _adaptiveUpperBound > _effectiveMaxWorkers)
            {
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Probing);
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
            else if (_runtimeEnableAdaptiveWorkers)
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
            if (!_runtimeEnableAdaptiveWorkers || upperCap <= _configuredWorkers)
            {
                _probeInFlight = false;
                Volatile.Write(ref _adaptivePhase,
                    (int)(_runtimeEnableAdaptiveWorkers
                        ? AdaptiveScalingPhase.Locked
                        : AdaptiveScalingPhase.Disabled));
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                return;
            }

            if (!_probeInFlight)
            {
                if (anyCongestion)
                {
                    if (!hasNewRetries && (_bestThroughputBps <= 0 || measuredBps >= _bestThroughputBps))
                    {
                        _bestWorkers = _effectiveMaxWorkers;
                        _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                        _consecutiveDegradations = 0;
                        Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                        ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                        return;
                    }

                    int target = ComputePullbackTargetLocked(floor, _effectiveMaxWorkers);
                    _consecutiveDegradations = 0;
                    Volatile.Write(ref _adaptivePhase,
                        (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes,
                        out newWorkerTarget, out slotToRelease);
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

                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
                return;
            }

            // Evaluate an active probe step.
            bool improved = _probeBaselineBps > 0 && measuredBps >= _probeBaselineBps * AdaptiveImprovementThreshold;
            if (anyCongestion)
            {
                if (!hasNewRetries && improved)
                {
                    _bestWorkers = _effectiveMaxWorkers;
                    _bestThroughputBps = Math.Max(_bestThroughputBps, measuredBps);
                    _probeInFlight = false;
                    _consecutiveDegradations = 0;
                    _logger.LogDebug(
                        "Adaptive probe latency inflation with throughput gain ({BaselineBps:F0} -> {CurrentBps:F0} B/s); locking at {Workers} workers without pullback.",
                        _probeBaselineBps,
                        measuredBps,
                        _effectiveMaxWorkers);
                    Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.Locked);
                    ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
                    return;
                }

                int target = hasNewRetries
                    ? Math.Max(floor, Math.Min(_probePreviousWorkers, ComputePullbackTargetLocked(floor, _effectiveMaxWorkers)))
                    : Math.Max(floor, _probePreviousWorkers);
                _logger.LogDebug(
                    "Adaptive probe hit congestion ({BaselineBps:F0} -> {CurrentBps:F0} B/s, retries={HasRetries}); pulling back {Current} -> {Target} workers.",
                    _probeBaselineBps,
                    measuredBps,
                    hasNewRetries,
                    _effectiveMaxWorkers,
                    target);

                _probeInFlight = false;
                _consecutiveDegradations = 0;
                Volatile.Write(ref _adaptivePhase,
                    (int)(hasNewRetries ? AdaptiveScalingPhase.Throttled : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
                return;
            }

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
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                        out slotToRelease);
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
                ApplyWorkerLimitChangeLocked(reverted, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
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

                    ApplyWorkerLimitChangeLocked(target, now, currentRetries, currentDownloadedBytes,
                        out newWorkerTarget, out slotToRelease);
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
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
                return;
            }

            // BBR-style periodic ProbeBW: after 25s of clean Retry==0 steady state below MaxAdaptiveWorkers,
            // launch a proportional upward probe to harvest any newly available bandwidth.
            int probeBwCap = Math.Min(_maxAdaptiveWorkers, _adaptiveUpperBound);
            if (_runtimeEnableAdaptiveWorkers &&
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
                    ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                        out slotToRelease);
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

            int upperCap = Math.Min(_runtimeEnableAdaptiveWorkers ? _maxAdaptiveWorkers : _configuredWorkers,
                _adaptiveUpperBound);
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
                Volatile.Write(ref _adaptivePhase,
                    (int)(_runtimeEnableAdaptiveWorkers
                        ? AdaptiveScalingPhase.Probing
                        : AdaptiveScalingPhase.Locked));
                ApplyWorkerLimitChangeLocked(next, now, currentRetries, currentDownloadedBytes, out newWorkerTarget,
                    out slotToRelease);
            }
            else
            {
                ResetEvalWindowLocked(now, currentRetries, currentDownloadedBytes, skipWarmup: true);
            }
        }

        private void ResetEvalWindowLocked(long now, int currentRetries, long currentDownloadedBytes,
            bool skipWarmup = false)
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
            if (_baselineRttMs > 0 && double.IsFinite(rttMs) && rttMs >= RttCongestionMinAbsoluteMs)
            {
                double rttThreshold = Math.Max(
                    RttCongestionMinAbsoluteMs,
                    Math.Max(
                        _baselineRttMs * RttCongestionRatio * severityMultiplier,
                        _baselineRttMs + RttCongestionMinDeltaMs * severityMultiplier));
                if (rttMs >= rttThreshold)
                {
                    return true;
                }
            }

            if (_baselineHeaderLatencyMs > 0 && double.IsFinite(headerLatencyMs) &&
                headerLatencyMs >= HeaderLatencyCongestionMinAbsoluteMs)
            {
                double headerThreshold = Math.Max(
                    HeaderLatencyCongestionMinAbsoluteMs,
                    Math.Max(
                        _baselineHeaderLatencyMs * HeaderLatencyCongestionRatio * severityMultiplier,
                        _baselineHeaderLatencyMs + HeaderLatencyCongestionMinDeltaMs * severityMultiplier));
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
                return Math.Clamp((int)Math.Ceiling(currentWorkers * 0.5), HighRttSlowStartStepSize,
                    SlowStartMaxStepSize);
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

            double seconds = Math.Clamp(Math.Max(AdaptiveWarmupCooldown.TotalSeconds, effectiveRttMs / 1000.0 * 4.0),
                AdaptiveWarmupCooldown.TotalSeconds, 8.0);
            return TimeSpan.FromSeconds(seconds);
        }

        private static TimeSpan GetEffectiveSampleWindow(double effectiveRttMs)
        {
            if (effectiveRttMs <= 0)
            {
                return AdaptiveSampleWindow;
            }

            double seconds = Math.Clamp(Math.Max(AdaptiveSampleWindow.TotalSeconds, effectiveRttMs / 1000.0 * 3.0),
                AdaptiveSampleWindow.TotalSeconds, 6.0);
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
            int availableMirrors = 0;
            int totalMirrors = 0;
            foreach (var job in _activeJobs.Values)
            {
                var (chunkIdx, remaining) = job.GetSlowestActiveChunkSnapshot();
                if (chunkIdx.HasValue && remaining > slowestChunkRemaining)
                {
                    slowestChunkIndex = chunkIdx;
                    slowestChunkRemaining = remaining;
                }

                if (totalMirrors == 0 && job.MirrorManager is { HasMirrors: true } mm)
                {
                    (availableMirrors, totalMirrors) = mm.GetHealthSnapshot();
                }
            }

            long cooldownUntilTicks = Interlocked.Read(ref _rateLimitCooldownUntilTicks);
            double cooldownRemainingSec = 0.0;
            if (cooldownUntilTicks > 0)
            {
                double rem = (new DateTimeOffset(cooldownUntilTicks, TimeSpan.Zero) - DateTimeOffset.UtcNow).TotalSeconds;
                if (rem > 0.0)
                {
                    cooldownRemainingSec = rem;
                }
            }

            long strategyActiveSince = Volatile.Read(ref _strategyActiveSinceTimestamp);
            double strategyElapsedSec = strategyActiveSince != 0
                ? Math.Max(0.0, _timeProvider.GetElapsedTime(strategyActiveSince).TotalSeconds)
                : 0.0;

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
                AdaptivePhase: AdaptivePhase,
                RequestedStrategy: _requestedStrategy,
                EffectiveStrategy: EffectiveStrategy,
                HedgeStartedCount: Volatile.Read(ref _hedgeStartedCount),
                HedgeWonCount: Volatile.Read(ref _hedgeWonCount),
                RateLimitCooldownRemainingSeconds: cooldownRemainingSec,
                StrategyDowngradeCount: Volatile.Read(ref _strategyDowngradeCount),
                AvailableMirrors: availableMirrors,
                TotalMirrors: totalMirrors,
                StrategyElapsedSeconds: strategyElapsedSec);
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
    }
}