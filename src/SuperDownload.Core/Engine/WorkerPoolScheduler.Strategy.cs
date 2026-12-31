using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public partial class WorkerPoolScheduler
    {
        private enum StrategyTransitionMode
        {
            InitialOrHardReset = 0,
            Upgrade = 1,
            SoftFaultStepDown = 2,
            ClampAfterThrottle = 3
        }

        private static readonly TimeSpan StrategyEvalInterval = TimeSpan.FromSeconds(14);
        private static readonly TimeSpan StrategySwitchCooldown = TimeSpan.FromSeconds(18);
        private const double StrategyUpgradeMinPerWorkerBps = 1024.0 * 1024.0; // 1 MB/s
        private const double StrategyUpgradeGrowthRatio = 1.25;
        private const double StrategyUpgradeMinGrowthAggregateBps = 512.0 * 1024.0; // 512 KB/s
        private const double SoftFaultDowngradeWorkerFactor = 0.65;
        private const int MaxAggressiveRecoveries = 2;

        /// <summary>
        /// Current requested strategy (Auto or manual preset).
        /// 当前请求的策略模式（Auto 或手动预设档位）。
        /// </summary>
        public DownloadStrategy RequestedStrategy => _requestedStrategy;

        /// <summary>
        /// Currently active effective strategy tier.
        /// 当前实际生效的策略档位。
        /// </summary>
        public DownloadStrategy EffectiveStrategy => (DownloadStrategy)Volatile.Read(ref _currentStrategy);

        /// <summary>
        /// Applies the pre-flight <see cref="StrategySelectionResult"/> before chunks are enqueued.
        /// 在分块入队前应用起跑前静态预判得到的策略结果。
        /// </summary>
        public void ConfigureInitialStrategy(StrategySelectionResult selection)
        {
            ArgumentNullException.ThrowIfNull(selection);

            int targetWorkers;
            TaskCompletionSource? slotToRelease = null;
            lock (_throttleLock)
            {
                ApplyStrategyProfileLocked(selection.EffectiveStrategy, resetPoolLimits: true);
                targetWorkers = _effectiveMaxWorkers;
                slotToRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                long now = _timeProvider.GetTimestamp();
                _strategyLastEvalTimestamp = now;
                _strategyLastSwitchTimestamp = now;
                Volatile.Write(ref _strategyActiveSinceTimestamp, now);
                _strategyPreviousWindowBps = 0;
                _strategyWindowStartBytes = 0;
                _strategyDowngradeCount = 0;
                _hasRateLimitDowngradedFromAggressive = false;
                _aggressiveRecoveryCount = 0;
                _strategyInitialProbeLatencyMs = selection.EffectiveLatencyMs;
                Interlocked.Exchange(ref _runtimeRateLimitOr6xxCount, 0);
                Interlocked.Exchange(ref _runtimeIdleTimeoutOrResetCount, 0);
                Interlocked.Exchange(ref _runtimeThrottleRollbackCount, 0);
                _strategyWindowStartRateLimitCount = 0;
                _strategyWindowStartTimeoutResetCount = 0;
                _strategyWindowStartThrottleRollbackCount = 0;
                _strategyWindowStartTotalRetries = _diagnostics.GetTelemetrySnapshot().TotalRetryCount;
            }

            if (targetWorkers > 0)
            {
                EnsureWorkersSpawned(targetWorkers);
            }

            slotToRelease?.TrySetResult();
            NotifyWorkAvailable();

            _logger.LogInformation(
                "[Strategy] RequestedStrategy={Requested}, InitialEffectiveStrategy={Effective}, Rule={Rule} ({Reason}).",
                _requestedStrategy,
                selection.EffectiveStrategy,
                selection.RuleName,
                selection.FormatDiagnosticReason());
        }

        internal void RecordStrategyFault(int? statusCode, Exception? ex, bool isLowSpeedReconnect)
        {
            if (statusCode is 429 or (>= 600 and <= 699) ||
                ex is RateLimitedException ||
                (ex != null && RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex)))
            {
                Interlocked.Increment(ref _runtimeRateLimitOr6xxCount);
                return;
            }

            if (statusCode == 503 ||
                isLowSpeedReconnect ||
                ex is TimeoutException ||
                (ex != null && RetryPolicyHelper.IsConnectionResetOrAbort(ex)))
            {
                Interlocked.Increment(ref _runtimeIdleTimeoutOrResetCount);
            }
        }

        private void ApplyStrategyProfileLocked(
            DownloadStrategy strategy,
            bool resetPoolLimits,
            StrategyTransitionMode transitionMode = StrategyTransitionMode.InitialOrHardReset)
        {
            DownloadStrategy resolved = strategy == DownloadStrategy.Auto
                ? DownloadStrategy.Conservative
                : strategy;
            DownloadOption preset = resolved == DownloadStrategy.Custom
                ? _downloadOption
                : DownloadOption.ForStrategy(resolved);

            int previousEffectiveWorkers = _effectiveMaxWorkers;
            int previousAdaptiveUpperBound = _adaptiveUpperBound;
            AdaptiveScalingPhase previousPhase = (AdaptiveScalingPhase)Volatile.Read(ref _adaptivePhase);

            Volatile.Write(ref _currentStrategy, (int)resolved);
            _runtimeEnableAdaptiveWorkers = preset.EnableAdaptiveWorkers;
            _runtimeEnableWorkStealing = preset.EnableWorkStealing;
            _effectiveMinStealChunkSize = Math.Max(preset.MinStealChunkSize, _bufferSize);
            _runtimeEnableHedgedRequests = preset.EnableHedgedRequests;
            _runtimeHedgeTriggerDelay = preset.HedgeTriggerDelay;
            _runtimeMaxHedgedCopiesPerChunk = preset.MaxHedgedCopiesPerChunk;
            _runtimeMinChunkSpeedBps = preset.MinChunkSpeedBytesPerSecond;
            _runtimeChunkReadTimeout = preset.ChunkReadTimeout;
            _runtimeReadIdleTimeout = preset.ReadIdleTimeout;
            _runtimeMaxConsecutiveRetries = preset.MaxConsecutiveRetries;
            _runtimeMaxRetryDelay = preset.MaxRetryDelay;

            (_maxActiveHedgedRequests, _tailOnlyMaxActiveChunks, _tailMinProgressRatio, _hedgeSlowSpeedRatio) = resolved switch
            {
                DownloadStrategy.UltraConservative => (0, 0, (double?)null, 0.0),
                DownloadStrategy.Conservative => (1, 3, (double?)null, 0.15),
                DownloadStrategy.Aggressive => (4, 8, (double?)null, 0.35),
                DownloadStrategy.UltraAggressive => (6, 12, (double?)0.85, 0.50),
                DownloadStrategy.Custom => (
                    Math.Max(0, preset.MaxHedgedCopiesPerChunk > 0 ? 2 : 0),
                    3,
                    (double?)null,
                    0.20),
                _ => (1, 3, (double?)null, 0.15)
            };

            if (!resetPoolLimits)
            {
                return;
            }

            int effectiveCap = Math.Min(Math.Min(_maxPoolCapacity, _globalConcurrencyLimit), _userConcurrencyCap);
            _configuredWorkers = Math.Clamp(preset.MaxDegreeOfParallelism, 1, effectiveCap);
            _maxAdaptiveWorkers = preset.EnableAdaptiveWorkers
                ? Math.Clamp(preset.MaxAdaptiveWorkers, _configuredWorkers, effectiveCap)
                : _configuredWorkers;
            _slowStartInitialCap = Math.Clamp(preset.SlowStartInitialWorkers, 1, _configuredWorkers);
            _adaptiveUpperBound = preset.EnableAdaptiveWorkers ? _maxAdaptiveWorkers : _configuredWorkers;

            if (transitionMode == StrategyTransitionMode.Upgrade && previousEffectiveWorkers > 0)
            {
                _effectiveMaxWorkers = Math.Clamp(
                    Math.Max(_configuredWorkers, previousEffectiveWorkers),
                    1,
                    _maxAdaptiveWorkers);
                AdaptiveScalingPhase upgradePhase = (preset.EnableAdaptiveWorkers && _effectiveMaxWorkers < _maxAdaptiveWorkers)
                    ? AdaptiveScalingPhase.Probing
                    : (preset.EnableAdaptiveWorkers ? AdaptiveScalingPhase.Locked : AdaptiveScalingPhase.Disabled);
                Volatile.Write(ref _adaptivePhase, (int)upgradePhase);
            }
            else if (transitionMode == StrategyTransitionMode.ClampAfterThrottle && previousEffectiveWorkers > 0)
            {
                // Manager #4 (Throttle) already cut concurrency during this evaluation window;
                // only clamp to the new tier's ceiling without multiplying or slashing a second time.
                _effectiveMaxWorkers = Math.Clamp(
                    Math.Min(previousEffectiveWorkers, _maxAdaptiveWorkers),
                    1,
                    _maxAdaptiveWorkers);
                if (previousAdaptiveUpperBound > 0)
                {
                    _adaptiveUpperBound = Math.Clamp(
                        Math.Min(previousAdaptiveUpperBound, _adaptiveUpperBound),
                        _effectiveMaxWorkers,
                        _maxAdaptiveWorkers);
                }

                AdaptiveScalingPhase clampedPhase = !preset.EnableAdaptiveWorkers
                    ? AdaptiveScalingPhase.Disabled
                    : (previousPhase == AdaptiveScalingPhase.Throttled
                        ? AdaptiveScalingPhase.Throttled
                        : AdaptiveScalingPhase.Locked);
                Volatile.Write(ref _adaptivePhase, (int)clampedPhase);
            }
            else if (transitionMode == StrategyTransitionMode.SoftFaultStepDown && previousEffectiveWorkers > 0)
            {
                // Soft fault (503/timeout/reset) without an in-window throttle rollback:
                // step down proportionally (* 0.65) within the new tier's [configured, maxAdaptive] range
                // instead of dropping straight to the base floor.
                int stepped = (int)Math.Round(
                    previousEffectiveWorkers * SoftFaultDowngradeWorkerFactor,
                    MidpointRounding.AwayFromZero);
                _effectiveMaxWorkers = previousEffectiveWorkers <= _configuredWorkers
                    ? Math.Max(1, previousEffectiveWorkers)
                    : Math.Clamp(stepped, _configuredWorkers, _maxAdaptiveWorkers);
                AdaptiveScalingPhase stepDownPhase = (preset.EnableAdaptiveWorkers && _effectiveMaxWorkers < _maxAdaptiveWorkers)
                    ? AdaptiveScalingPhase.Probing
                    : (preset.EnableAdaptiveWorkers ? AdaptiveScalingPhase.Locked : AdaptiveScalingPhase.Disabled);
                Volatile.Write(ref _adaptivePhase, (int)stepDownPhase);
            }
            else if (_configuredWorkers >= _slowStartThreshold)
            {
                _effectiveMaxWorkers = Math.Max(1, Math.Min(_slowStartInitialCap, _configuredWorkers));
                Volatile.Write(ref _adaptivePhase, (int)AdaptiveScalingPhase.SlowStart);
            }
            else
            {
                _effectiveMaxWorkers = _configuredWorkers;
                AdaptiveScalingPhase phase = (preset.EnableAdaptiveWorkers && _maxAdaptiveWorkers > _configuredWorkers)
                    ? AdaptiveScalingPhase.Probing
                    : AdaptiveScalingPhase.Disabled;
                Volatile.Write(ref _adaptivePhase, (int)phase);
            }

            _probeInFlight = false;
            _probePreviousWorkers = _effectiveMaxWorkers;
            if (transitionMode != StrategyTransitionMode.Upgrade)
            {
                _bestWorkers = _effectiveMaxWorkers;
                _bestThroughputBps = 0;
            }
            _consecutiveDegradations = 0;
            _consecutiveCleanLockedWindows = 0;
        }

        internal void EvaluateAutoStrategy(
            long now,
            double currentSmoothedBps,
            long totalDownloadedBytes,
            DownloadTelemetrySnapshot telemetry,
            int? activeWorkersOverride = null,
            bool? hasPendingChunksOverride = null)
        {
            if (_requestedStrategy != DownloadStrategy.Auto)
            {
                return;
            }

            if (_strategyLastEvalTimestamp == 0)
            {
                _strategyLastEvalTimestamp = now;
                _strategyWindowStartBytes = Math.Max(0, totalDownloadedBytes);
                _strategyWindowStartRateLimitCount = Volatile.Read(ref _runtimeRateLimitOr6xxCount);
                _strategyWindowStartTimeoutResetCount = Volatile.Read(ref _runtimeIdleTimeoutOrResetCount);
                _strategyWindowStartThrottleRollbackCount = Volatile.Read(ref _runtimeThrottleRollbackCount);
                _strategyWindowStartTotalRetries = telemetry.TotalRetryCount;
                return;
            }

            TimeSpan evalElapsed = _timeProvider.GetElapsedTime(_strategyLastEvalTimestamp, now);
            if (evalElapsed < StrategyEvalInterval)
            {
                return;
            }

            // If a long gap occurred (e.g. task was paused and resumed), reset the window cleanly so pause idle time does not skew throughput.
            if (evalElapsed > TimeSpan.FromTicks(StrategyEvalInterval.Ticks * 3))
            {
                _strategyLastEvalTimestamp = now;
                _strategyPreviousWindowBps = 0;
                _strategyWindowStartBytes = Math.Max(0, totalDownloadedBytes);
                _strategyWindowStartRateLimitCount = Volatile.Read(ref _runtimeRateLimitOr6xxCount);
                _strategyWindowStartTimeoutResetCount = Volatile.Read(ref _runtimeIdleTimeoutOrResetCount);
                _strategyWindowStartThrottleRollbackCount = Volatile.Read(ref _runtimeThrottleRollbackCount);
                _strategyWindowStartTotalRetries = telemetry.TotalRetryCount;
                return;
            }

            if (_strategyLastSwitchTimestamp != 0 &&
                _timeProvider.GetElapsedTime(_strategyLastSwitchTimestamp, now) < StrategySwitchCooldown)
            {
                return;
            }

            int currentRateLimit = Volatile.Read(ref _runtimeRateLimitOr6xxCount);
            int currentTimeoutReset = Volatile.Read(ref _runtimeIdleTimeoutOrResetCount);
            int currentThrottleRollbacks = Volatile.Read(ref _runtimeThrottleRollbackCount);
            int currentTotalRetries = telemetry.TotalRetryCount;

            int rateLimitDelta = Math.Max(0, currentRateLimit - _strategyWindowStartRateLimitCount);
            int timeoutResetDelta = Math.Max(0, currentTimeoutReset - _strategyWindowStartTimeoutResetCount);
            bool throttledInWindow = currentThrottleRollbacks > _strategyWindowStartThrottleRollbackCount;
            int totalRetryDelta = Math.Max(0, currentTotalRetries - _strategyWindowStartTotalRetries);

            double windowBps = currentSmoothedBps;
            if (totalDownloadedBytes >= 0 && _strategyWindowStartBytes >= 0 && totalDownloadedBytes >= _strategyWindowStartBytes)
            {
                windowBps = (totalDownloadedBytes - _strategyWindowStartBytes) / Math.Max(1.0, evalElapsed.TotalSeconds);
            }

            DownloadStrategy current = EffectiveStrategy;
            DownloadStrategy? nextStrategy = null;
            string? switchReason = null;
            bool isUpgrade = false;
            bool isHardRateLimitDowngrade = false;
            bool isSoftFaultDowngrade = false;

            double headerLatencyMs = _diagnostics.ReusedHeaderLatencyMs;
            int effectiveActiveWorkers = activeWorkersOverride ?? ActiveWorkers;
            int active = Math.Max(1, effectiveActiveWorkers);
            int currentEffectiveMax = Math.Max(1, EffectiveMaxWorkers);
            double perWorkerBps = windowBps / active;

            // 1. Downgrade check: macro tier ONLY reacts to hard faults (429/6xx or repeated 503/timeouts/resets).
            // Fault-free RTT/TTFB inflation is delegated entirely to the inner AdaptiveController (AIMD).
            if (rateLimitDelta >= 1)
            {
                nextStrategy = StepDownStrategy(current);
                isHardRateLimitDowngrade = true;
                switchReason = $"HTTP 429/6xx rate-limit or edge error (count={rateLimitDelta})";
            }
            else if (timeoutResetDelta >= 2)
            {
                nextStrategy = StepDownStrategy(current);
                isSoftFaultDowngrade = true;
                switchReason = $"Repeated 503/timeouts/resets/low-speed aborts (count={timeoutResetDelta})";
            }
            // 2. Upgrade / Recovery check (capped at Aggressive; 429-downgraded Aggressive stays locked,
            // while soft-fault downgrades may recover up to MaxAggressiveRecoveries times once clean and latency-healthy)
            else if (current is DownloadStrategy.UltraConservative or DownloadStrategy.Conservative &&
                     _strategyDowngradeCount < 3 &&
                     !(current == DownloadStrategy.Conservative &&
                       (_hasRateLimitDowngradedFromAggressive || _aggressiveRecoveryCount >= MaxAggressiveRecoveries)) &&
                     totalRetryDelta == 0 &&
                     rateLimitDelta == 0 &&
                     timeoutResetDelta == 0 &&
                     CurrentSpeedLimitBytesPerSecond <= 0)
            {
                bool latencyInflated;
                lock (_throttleLock)
                {
                    latencyInflated = IsLatencyCongestedLocked(telemetry.RttMs, headerLatencyMs, severityMultiplier: 1.0);
                }

                TimeSpan upgradeCooldown = _hasRateLimitDowngradedFromAggressive
                    ? TimeSpan.FromTicks(StrategySwitchCooldown.Ticks * (1L << Math.Min(_strategyDowngradeCount, 3)))
                    : StrategySwitchCooldown;
                bool upgradeCooldownElapsed = _strategyLastSwitchTimestamp == 0 ||
                                              _timeProvider.GetElapsedTime(_strategyLastSwitchTimestamp, now) >= upgradeCooldown;

                int nearFullLoadThreshold = Math.Max(1, (int)Math.Ceiling(currentEffectiveMax * 0.75));
                bool workersNearCapacity = effectiveActiveWorkers >= nearFullLoadThreshold;
                bool hasPendingChunks = hasPendingChunksOverride ?? _channel.Reader.TryPeek(out _);

                if (!latencyInflated && upgradeCooldownElapsed && workersNearCapacity && hasPendingChunks)
                {
                    bool strongGrowth = _strategyPreviousWindowBps > 0 &&
                                        windowBps >= _strategyPreviousWindowBps * StrategyUpgradeGrowthRatio &&
                                        windowBps >= StrategyUpgradeMinGrowthAggregateBps;
                    bool ceilingBound = currentEffectiveMax >= MaxAdaptiveWorkers;
                    bool notSaturated = ceilingBound
                        ? (_strategyPreviousWindowBps <= 0 || windowBps >= _strategyPreviousWindowBps * 0.95)
                        : (AdaptivePhase != AdaptiveScalingPhase.Locked &&
                           (_strategyPreviousWindowBps <= 0 || windowBps >= _strategyPreviousWindowBps * 1.05));
                    bool healthyPerWorker = perWorkerBps > StrategyUpgradeMinPerWorkerBps && notSaturated;

                    if (healthyPerWorker || strongGrowth)
                    {
                        nextStrategy = StepUpStrategy(current);
                        isUpgrade = true;
                        switchReason = healthyPerWorker
                            ? $"Zero errors & healthy per-worker speed ({perWorkerBps / (1024.0 * 1024.0):F2} MB/s > 1 MB/s)"
                            : $"Zero errors & sustained throughput growth ({_strategyPreviousWindowBps / 1024.0:F0} -> {windowBps / 1024.0:F0} KB/s)";
                    }
                }
            }

            // Reset window counters
            _strategyLastEvalTimestamp = now;
            _strategyPreviousWindowBps = windowBps;
            _strategyWindowStartBytes = Math.Max(0, totalDownloadedBytes);
            _strategyWindowStartRateLimitCount = currentRateLimit;
            _strategyWindowStartTimeoutResetCount = currentTimeoutReset;
            _strategyWindowStartThrottleRollbackCount = currentThrottleRollbacks;
            _strategyWindowStartTotalRetries = currentTotalRetries;

            if (!nextStrategy.HasValue || nextStrategy.Value == current || string.IsNullOrEmpty(switchReason))
            {
                return;
            }

            if (isUpgrade)
            {
                if (current == DownloadStrategy.Conservative &&
                    nextStrategy.Value == DownloadStrategy.Aggressive &&
                    _strategyDowngradeCount > 0)
                {
                    _aggressiveRecoveryCount++;
                }
            }
            else
            {
                _strategyDowngradeCount++;
                if (isHardRateLimitDowngrade &&
                    current == DownloadStrategy.Aggressive &&
                    nextStrategy.Value == DownloadStrategy.Conservative)
                {
                    _hasRateLimitDowngradedFromAggressive = true;
                }

                // Immediately clear fault counters and pre-downgrade throughput baseline so residual faults
                // or higher-tier throughput cannot skew post-downgrade recovery checks.
                _strategyPreviousWindowBps = 0;
                Interlocked.Exchange(ref _runtimeRateLimitOr6xxCount, 0);
                Interlocked.Exchange(ref _runtimeIdleTimeoutOrResetCount, 0);
                _strategyWindowStartRateLimitCount = 0;
                _strategyWindowStartTimeoutResetCount = 0;
            }

            StrategyTransitionMode transitionMode = isUpgrade
                ? StrategyTransitionMode.Upgrade
                : throttledInWindow
                    ? StrategyTransitionMode.ClampAfterThrottle
                    : isSoftFaultDowngrade
                        ? StrategyTransitionMode.SoftFaultStepDown
                        : StrategyTransitionMode.InitialOrHardReset;

            int newWorkerTarget = 0;
            TaskCompletionSource? slotToRelease = null;
            lock (_throttleLock)
            {
                ApplyStrategyProfileLocked(nextStrategy.Value, resetPoolLimits: true, transitionMode: transitionMode);
                _strategyLastSwitchTimestamp = now;
                Volatile.Write(ref _strategyActiveSinceTimestamp, now);
                newWorkerTarget = _effectiveMaxWorkers;
                slotToRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (newWorkerTarget > 0)
            {
                EnsureWorkersSpawned(newWorkerTarget);
            }

            slotToRelease?.TrySetResult();
            NotifyWorkAvailable();

            string probeLatencyText = _strategyInitialProbeLatencyMs is double pMs && pMs > 0 ? $"{pMs:F0}ms" : "n/a";
            string liveRttText = telemetry.RttMs > 0 ? $"{telemetry.RttMs:F0}ms" : "n/a";
            string ttfbText = headerLatencyMs > 0 ? $"{headerLatencyMs:F0}ms" : "n/a";
            string msg =
                $"{current} -> {nextStrategy.Value} | reason={switchReason} | probeRtt={probeLatencyText} | " +
                $"perWorker={perWorkerBps / (1024.0 * 1024.0):F2}MB/s | workers={ActiveWorkers}/{currentEffectiveMax}->{newWorkerTarget} | " +
                $"faults=(429/6xx:{rateLimitDelta}, 503/timeout:{timeoutResetDelta}, retries:{totalRetryDelta}) | " +
                $"liveRtt={liveRttText} | ttfb={ttfbText}";
            _logger.LogInformation("[Strategy] {Message}", msg);
            _diagnostics.Report(DiagnosticSeverity.Info, DiagnosticKind.StrategyChanged, $"[Strategy] {msg}");
        }

        private static DownloadStrategy? StepDownStrategy(DownloadStrategy current) => current switch
        {
            DownloadStrategy.UltraAggressive => DownloadStrategy.Aggressive,
            DownloadStrategy.Aggressive => DownloadStrategy.Conservative,
            DownloadStrategy.Conservative => DownloadStrategy.UltraConservative,
            _ => null
        };

        private static DownloadStrategy? StepUpStrategy(DownloadStrategy current) => current switch
        {
            DownloadStrategy.UltraConservative => DownloadStrategy.Conservative,
            DownloadStrategy.Conservative => DownloadStrategy.Aggressive,
            _ => null // Safety cap: never auto-upgrade to UltraAggressive
        };
    }
}
