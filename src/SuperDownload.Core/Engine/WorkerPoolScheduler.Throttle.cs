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
        public bool HasHedgeableStraggler()
        {
            if (!_runtimeEnableHedgedRequests ||
                _maxActiveHedgedRequests <= 0 ||
                _activeJobs.IsEmpty ||
                _channel.Reader.TryPeek(out _) ||
                Volatile.Read(ref _activeHedgeWorkers) >= _maxActiveHedgedRequests ||
                ActiveWorkers >= EffectiveMaxWorkers + _maxActiveHedgedRequests)
            {
                return false;
            }

            int maxCopies = Math.Clamp(_runtimeMaxHedgedCopiesPerChunk, 1, 4);
            TimeSpan triggerDelay = GetEffectiveHedgeTriggerDelay();
            double perChunkAvgBps = GetPoolPerChunkAverageBps();

            foreach (var job in _activeJobs.Values)
            {
                if (job.HasHedgeableStraggler(triggerDelay, maxCopies, perChunkAvgBps, _tailOnlyMaxActiveChunks, _hedgeSlowSpeedRatio, _tailMinProgressRatio))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryStealChunk(int thiefWorkerId, out DownloadChunkTask? stolenTask,
            out WorkStealEventArgs? stealEvent)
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

            if (!_runtimeEnableHedgedRequests ||
                _maxActiveHedgedRequests <= 0 ||
                _channel.Reader.TryPeek(out _) ||
                Volatile.Read(ref _activeHedgeWorkers) >= _maxActiveHedgedRequests ||
                ActiveWorkers >= EffectiveMaxWorkers + _maxActiveHedgedRequests)
            {
                return false;
            }

            int maxCopies = Math.Clamp(_runtimeMaxHedgedCopiesPerChunk, 1, 4);
            TimeSpan triggerDelay = GetEffectiveHedgeTriggerDelay();
            double perChunkAvgBps = GetPoolPerChunkAverageBps();

            foreach (var job in _activeJobs.Values)
            {
                if (job.TryAcquireHedgedTask(racerWorkerId, triggerDelay, maxCopies, out hedgedWork, perChunkAvgBps, _tailOnlyMaxActiveChunks, _hedgeSlowSpeedRatio, _tailMinProgressRatio) &&
                    hedgedWork != null)
                {
                    Interlocked.Increment(ref _hedgeStartedCount);
                    return true;
                }
            }

            return false;
        }

        private double GetPoolPerChunkAverageBps()
        {
            double aggregateBps = Volatile.Read(ref _lastObservedAggregateBps);
            if (!double.IsFinite(aggregateBps) || aggregateBps <= 0)
            {
                return 0;
            }

            int active = Math.Max(1, ActiveWorkers);
            return aggregateBps / active;
        }

        private TimeSpan GetEffectiveHedgeTriggerDelay()
        {
            TimeSpan configured = _runtimeHedgeTriggerDelay > TimeSpan.Zero
                ? _runtimeHedgeTriggerDelay
                : TimeSpan.FromSeconds(3);
            double rttMs = GetLiveEffectiveRttMs();
            if (rttMs <= HighRttThresholdMs)
            {
                return configured;
            }

            double scaledSeconds = Math.Clamp(Math.Max(configured.TotalSeconds, rttMs / 1000.0 * 4.0),
                configured.TotalSeconds, 15.0);
            return TimeSpan.FromSeconds(scaledSeconds);
        }

        private TimeSpan GetEffectiveChunkReadTimeout()
        {
            TimeSpan configured = _runtimeChunkReadTimeout > TimeSpan.Zero
                ? _runtimeChunkReadTimeout
                : TimeSpan.FromSeconds(8);
            TimeSpan minTimeout = TimeSpan.FromSeconds(2);
            TimeSpan maxTimeout = _runtimeReadIdleTimeout > minTimeout
                ? _runtimeReadIdleTimeout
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

            double maxSeconds = Math.Max(baseSeconds, Math.Min(_runtimeReadIdleTimeout.TotalSeconds, 30.0));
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

        /// <summary>
        /// Computes a dynamic per-chunk low-speed threshold scaled to the active pool's fair-share throughput:
        /// <c>min(configuredCap, aggregateBps / activeWorkers * 0.20)</c> with a safe floor (1024 Byte/s),
        /// preventing high-concurrency slow links from falsely tripping the circuit breaker on healthy chunks.
        /// 按当前全局速率与活跃并发数动态计算单分块低速熔断阈值（平均单块速率的 20%，封顶为配置值，下限 1024 Byte/s），
        /// 避免弱网高并发场景下误杀正常下载中的分块。
        /// </summary>
        private double GetEffectiveLowSpeedThresholdBps()
        {
            double configuredCap = _runtimeMinChunkSpeedBps;
            if (configuredCap <= 0)
            {
                return 0;
            }

            double minFloor = Math.Min(configuredCap, LowSpeedMinFloorBps);
            double aggregateBps = Volatile.Read(ref _lastObservedAggregateBps);
            if (!double.IsFinite(aggregateBps) || aggregateBps <= 0)
            {
                return Math.Max(minFloor, Math.Min(configuredCap, LowSpeedColdStartCapBps));
            }

            int activeCount = Math.Max(1, Volatile.Read(ref _activeWorkers));
            double fairShareThreshold = (aggregateBps / activeCount) * LowSpeedDynamicShareRatio;
            return Math.Clamp(fairShareThreshold, minFloor, configuredCap);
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
            Interlocked.Increment(ref _runtimeThrottleRollbackCount);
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
                if (_diagnostics.NewConnections == connectionsBefore || _diagnostics.IsViaProxy)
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
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                     headerCts.IsCancellationRequested)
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
            TimeSpan effectiveTimeout = idleTimeoutOverride ?? _runtimeReadIdleTimeout;
            readTimeoutCts.CancelAfter(effectiveTimeout);
            try
            {
                int bytesRead = await networkStream.ReadAsync(buffer, readTimeoutCts.Token).ConfigureAwait(false);
                readTimeoutCts.CancelAfter(Timeout.InfiniteTimeSpan);
                return bytesRead;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                     readTimeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Network stream read idle timeout ({effectiveTimeout.TotalSeconds:F1}s without data; zombie connection aborted).");
            }
        }
    }
}