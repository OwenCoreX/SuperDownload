using System.Net;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class WorkerPoolSchedulerStrategyTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>
    /// Deterministic controllable time source decoupled from wall-clock and profiler overhead.
    /// 与真实系统时钟及分析器开销完全解耦的可控虚拟时间源。
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestampTicks = TimeSpan.FromMinutes(10).Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref _timestampTicks);

        public void Advance(TimeSpan delta) => Interlocked.Add(ref _timestampTicks, delta.Ticks);
    }

    private static DownloadTelemetrySnapshot CleanTelemetry(int retries = 0, double rttMs = 20.0) => new(
        RttMs: rttMs,
        JitterMs: 1.0,
        NewConnections: 1,
        TotalRequests: 10,
        ConnectionReuseRate: 0.9,
        RemoteIp: "93.184.216.34",
        ServerOrCdnHint: null,
        RouteLabel: "Direct",
        Retry429Count: 0,
        Retry503Count: 0,
        RetryTimeoutCount: 0,
        RetryResetCount: 0,
        RetryOtherCount: 0,
        TotalRetryCount: retries,
        DiskWriteLatencyMs: 0.5,
        IntegrityBadge: null);

    private static T GetField<T>(object target, string fieldName)
    {
        FieldInfo field = target.GetType().GetField(fieldName, NonPublicInstance)
            ?? throw new InvalidOperationException($"Field '{fieldName}' not found.");
        return (T)field.GetValue(target)!;
    }

    private static void SetField(object target, string fieldName, object? value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, NonPublicInstance)
            ?? throw new InvalidOperationException($"Field '{fieldName}' not found.");
        field.SetValue(target, value);
    }

    private static T InvokePrivate<T>(object target, string methodName, params object?[] args)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, NonPublicInstance)
            ?? throw new InvalidOperationException($"Method '{methodName}' not found.");
        return (T)method.Invoke(target, args)!;
    }

    [TestMethod]
    public async Task RecordStrategyFault_CategorizesRateLimitVsTimeoutResetCorrectly()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 20));

        // 429, 6xx, RateLimitedException, HTTP/2 ENHANCE_YOUR_CALM -> _runtimeRateLimitOr6xxCount
        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(618, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, new RateLimitedException("429"), isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, new HttpProtocolException(0x0b, "ENHANCE_YOUR_CALM", null), isLowSpeedReconnect: false);

        // 503, low-speed reconnect, TimeoutException, IOException reset -> _runtimeIdleTimeoutOrResetCount
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, null, isLowSpeedReconnect: true);
        scheduler.RecordStrategyFault(null, new TimeoutException("idle timeout"), isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, new IOException("connection reset"), isLowSpeedReconnect: false);

        Assert.AreEqual(4, GetField<int>(scheduler, "_runtimeRateLimitOr6xxCount"));
        Assert.AreEqual(4, GetField<int>(scheduler, "_runtimeIdleTimeoutOrResetCount"));
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_Single429DowngradesAndClearsResidualFaultCounters()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);

        // Advance past both StrategyEvalInterval (14s) and StrategySwitchCooldown (18s)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 5_000_000,
            totalDownloadedBytes: 100_000_000,
            CleanTelemetry());

        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
        Assert.AreEqual(0, GetField<int>(scheduler, "_runtimeRateLimitOr6xxCount"));
        Assert.AreEqual(0, GetField<int>(scheduler, "_runtimeIdleTimeoutOrResetCount"));
        Assert.IsTrue(GetField<bool>(scheduler, "_hasRateLimitDowngradedFromAggressive"));
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_TimeoutOr503RequiresAtLeastTwoFaultsToDowngrade()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        // Only 1 timeout fault -> should NOT downgrade
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 5_000_000,
            totalDownloadedBytes: 100_000_000,
            CleanTelemetry());
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);

        // 2 timeout faults in next window -> MUST downgrade
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, new TimeoutException("read timeout"), isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 5_000_000,
            totalDownloadedBytes: 200_000_000,
            CleanTelemetry());
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_AfterDowngradeFromAggressive_BlocksReUpgradeToAggressive()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 20));

        // Trigger downgrade Aggressive -> Conservative
        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 10_000_000,
            totalDownloadedBytes: 200_000_000,
            CleanTelemetry());
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);

        // Even with zero errors, high per-worker speed (> 1 MB/s), full workers, pending chunks, and elapsed doubled cooldown (36s),
        // _hasDowngradedFromAggressive must permanently prevent re-entering Aggressive.
        fakeTime.Advance(TimeSpan.FromSeconds(40));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 40_000_000,
            totalDownloadedBytes: 1_800_000_000,
            CleanTelemetry(),
            activeWorkersOverride: scheduler.EffectiveMaxWorkers,
            hasPendingChunksOverride: true);

        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_UpgradesCautiouslyAndNeverAutoUpgradesToUltraAggressive()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.UltraConservative,
            StrategySelectionRule.HighLatency,
            EffectiveLatencyMs: 250));

        // Window 1: UltraConservative -> Conservative (zero errors, > 1 MB/s per worker)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 16_000_000,
            totalDownloadedBytes: 320_000_000,
            CleanTelemetry(),
            activeWorkersOverride: scheduler.EffectiveMaxWorkers,
            hasPendingChunksOverride: true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);

        // Window 2: Conservative -> Aggressive
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 40_000_000,
            totalDownloadedBytes: 1_120_000_000,
            CleanTelemetry(),
            activeWorkersOverride: scheduler.EffectiveMaxWorkers,
            hasPendingChunksOverride: true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);

        // Window 3: Aggressive must NEVER auto-upgrade to UltraAggressive
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 200_000_000,
            totalDownloadedBytes: 5_120_000_000,
            CleanTelemetry(),
            activeWorkersOverride: scheduler.EffectiveMaxWorkers,
            hasPendingChunksOverride: true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_SpeedLimitActive_SuppressesUpgrade()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Conservative,
            StrategySelectionRule.MediumLatency,
            EffectiveLatencyMs: 100));

        scheduler.SetSpeedLimit(20 * 1024 * 1024);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 20_000_000,
            totalDownloadedBytes: 400_000_000,
            CleanTelemetry(),
            activeWorkersOverride: scheduler.EffectiveMaxWorkers,
            hasPendingChunksOverride: true);

        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_LongPauseGapOverThreeIntervals_ResetsWindowWithoutSwitching()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);

        // 45s > 3 * 14s (42s): simulates a pause/resume gap; window resets cleanly without firing a stale switch.
        fakeTime.Advance(TimeSpan.FromSeconds(45));
        long tAfterPause = fakeTime.GetTimestamp();
        scheduler.EvaluateAutoStrategy(
            tAfterPause,
            currentSmoothedBps: 0,
            totalDownloadedBytes: 50_000_000,
            CleanTelemetry());

        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(tAfterPause, GetField<long>(scheduler, "_strategyLastEvalTimestamp"));
        Assert.AreEqual(0.0, GetField<double>(scheduler, "_strategyPreviousWindowBps"));
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_ManualStrategy_NeverAutoSwitches()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Aggressive },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.Manual));

        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);

        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 1_000_000,
            totalDownloadedBytes: 20_000_000,
            CleanTelemetry());

        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_FaultFreeLatencyInflation_NeverDowngradesMacroStrategy()
    {
        var fakeTime = new FakeTimeProvider();
        var diagnostics = new DownloadDiagnostics();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            diagnostics: diagnostics,
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 24));

        // Establish low baselines matching the gigabit log (probeRtt=24ms, baseline TTFB=40ms)
        SetField(scheduler, "_baselineRttMs", 24.0);
        SetField(scheduler, "_baselineHeaderLatencyMs", 40.0);
        SetField(scheduler, "_effectiveMaxWorkers", 24);

        // Window 1: exact gigabit saturation scenario (liveRtt=48ms, ttfb=160ms, 147 MB/s, 0 faults)
        diagnostics.ObserveReusedHeaderLatency(160.0);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 147_000_000,
            totalDownloadedBytes: 2_940_000_000,
            CleanTelemetry(retries: 0, rttMs: 48.0),
            activeWorkersOverride: 24,
            hasPendingChunksOverride: true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(24, scheduler.EffectiveMaxWorkers);

        // Window 2: even severe fault-free latency inflation (liveRtt=220ms, ttfb=420ms, 0 faults)
        // must NOT trigger a macro strategy downgrade; latency tuning belongs to AdaptiveController.
        diagnostics.ObserveReusedHeaderLatency(420.0);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 140_000_000,
            totalDownloadedBytes: 5_740_000_000,
            CleanTelemetry(retries: 0, rttMs: 220.0),
            activeWorkersOverride: 24,
            hasPendingChunksOverride: true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task IsLatencyCongested_AbsoluteFloorsIgnoreLowLatencyInflation()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);

        SetField(scheduler, "_baselineRttMs", 24.0);
        SetField(scheduler, "_baselineHeaderLatencyMs", 40.0);

        // Below absolute floors (RTT < 100ms, TTFB < 250ms) -> healthy even at > 2x baseline
        Assert.IsFalse(InvokePrivate<bool>(scheduler, "IsLatencyCongestedLocked", 48.0, 160.0, 1.0));
        Assert.IsFalse(InvokePrivate<bool>(scheduler, "IsLatencyCongestedLocked", 99.0, 249.0, 1.0));

        // At/above absolute floors with relative inflation -> congested
        Assert.IsTrue(InvokePrivate<bool>(scheduler, "IsLatencyCongestedLocked", 105.0, 160.0, 1.0));
        Assert.IsTrue(InvokePrivate<bool>(scheduler, "IsLatencyCongestedLocked", 48.0, 260.0, 1.0));

        // Above absolute floor (260ms) but NOT inflated relative to high baseline (200ms) -> healthy
        SetField(scheduler, "_baselineHeaderLatencyMs", 200.0);
        Assert.IsFalse(InvokePrivate<bool>(scheduler, "IsLatencyCongestedLocked", 48.0, 260.0, 1.0));
    }

    [TestMethod]
    public async Task AdaptiveProbing_FaultFreeLatencyInflationWithThroughputGain_LocksWithoutSlashingWorkers()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 24));

        // Simulate an in-flight probe from 16 -> 24 workers
        SetField(scheduler, "_effectiveMaxWorkers", 24);
        SetField(scheduler, "_probeInFlight", true);
        SetField(scheduler, "_probePreviousWorkers", 16);
        SetField(scheduler, "_probeBaselineBps", 100_000_000.0);
        SetField(scheduler, "_bestWorkers", 16);
        SetField(scheduler, "_bestThroughputBps", 100_000_000.0);
        SetField(scheduler, "_adaptivePhase", (int)AdaptiveScalingPhase.Probing);

        MethodInfo method = scheduler.GetType().GetMethod("EvaluateProbingLocked", NonPublicInstance)
            ?? throw new InvalidOperationException("EvaluateProbingLocked not found.");

        // Case 1: latency congested (anyCongestion=true, hasNewRetries=false) BUT throughput increased (+15%)
        // -> should lock at 24 workers without pulling back!
        object?[] argsGain =
        [
            fakeTime.GetTimestamp(),
            115_000_000.0,
            true,
            true,
            false,
            4,
            150.0,
            0,
            1_000_000_000L,
            0,
            null
        ];
        method.Invoke(scheduler, argsGain);

        Assert.AreEqual(24, scheduler.EffectiveMaxWorkers);
        Assert.AreEqual(AdaptiveScalingPhase.Locked, scheduler.AdaptivePhase);

        // Case 2: latency congested (anyCongestion=true, hasNewRetries=false) AND throughput stayed flat
        // -> should roll back to previous 16 workers and lock.
        SetField(scheduler, "_effectiveMaxWorkers", 24);
        SetField(scheduler, "_probeInFlight", true);
        SetField(scheduler, "_probePreviousWorkers", 16);
        SetField(scheduler, "_probeBaselineBps", 100_000_000.0);
        SetField(scheduler, "_adaptivePhase", (int)AdaptiveScalingPhase.Probing);

        object?[] argsFlat =
        [
            fakeTime.GetTimestamp(),
            100_000_000.0,
            true,
            true,
            false,
            4,
            150.0,
            0,
            2_000_000_000L,
            0,
            null
        ];
        method.Invoke(scheduler, argsFlat);

        Assert.AreEqual(16, scheduler.EffectiveMaxWorkers);
        Assert.AreEqual(AdaptiveScalingPhase.Locked, scheduler.AdaptivePhase);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_SoftFaultDowngrade_StepsDownProportionallyInsteadOfDroppingToBaseFloor()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        // Running at 24 workers in Aggressive; 2 timeout faults without Manager #4 throttle rollback
        SetField(scheduler, "_effectiveMaxWorkers", 24);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(null, new TimeoutException("read timeout"), isLowSpeedReconnect: false);

        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 80_000_000,
            totalDownloadedBytes: 1_600_000_000,
            CleanTelemetry(),
            activeWorkersOverride: 24,
            hasPendingChunksOverride: true);

        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
        // round(24 * 0.65) = 16, clamped to Conservative's [8, 12] -> 12 (instead of hard drop to 8)
        Assert.AreEqual(12, scheduler.EffectiveMaxWorkers);
        Assert.IsFalse(GetField<bool>(scheduler, "_hasRateLimitDowngradedFromAggressive"));
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_ThrottleAlreadyRanInWindow_ClampsWithoutDoubleReduction()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        // Manager #4 (NotifyServerOverloaded) already cut workers from 12 -> 9 in this eval window
        SetField(scheduler, "_effectiveMaxWorkers", 12);
        InvokePrivate<object?>(scheduler, "NotifyServerOverloaded", (TimeSpan?)null);
        int afterThrottleWorkers = scheduler.EffectiveMaxWorkers;
        Assert.AreEqual(9, afterThrottleWorkers);

        // Two 503 faults also trigger Manager #2 downgrade Aggressive -> Conservative
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);

        fakeTime.Advance(TimeSpan.FromSeconds(20));
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 45_000_000,
            totalDownloadedBytes: 900_000_000,
            CleanTelemetry(),
            activeWorkersOverride: afterThrottleWorkers,
            hasPendingChunksOverride: true);

        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
        // Must clamp only (min(9, 12) = 9) without re-multiplying by 0.65 or slashing to 8!
        Assert.AreEqual(9, scheduler.EffectiveMaxWorkers);
    }

    [TestMethod]
    public async Task EvaluateAutoStrategy_AfterSoftFaultDowngrade_RecoversUpToTwoTimesAndRespectsLatencyGate()
    {
        var fakeTime = new FakeTimeProvider();
        var diagnostics = new DownloadDiagnostics();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            diagnostics: diagnostics,
            timeProvider: fakeTime);
        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        SetField(scheduler, "_baselineRttMs", 25.0);
        SetField(scheduler, "_baselineHeaderLatencyMs", 40.0);
        SetField(scheduler, "_effectiveMaxWorkers", 24);

        long totalBytes = 0;

        // Downgrade #1 (soft fault) -> Conservative at 12 workers
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_000_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 50_000_000, totalBytes, CleanTelemetry(), 24, true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
        Assert.AreEqual(12, scheduler.EffectiveMaxWorkers);

        // Recovery blocked while latency is still inflated (RTT=160ms >= 100ms floor & > 1.75x baseline)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 160.0), 12, true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);

        // Recovery #1 succeeds once latency settles and link is clean (after 18s cooldown)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 30.0), 12, true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(1, GetField<int>(scheduler, "_aggressiveRecoveryCount"));

        // Downgrade #2 (soft fault) -> Conservative
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 30.0), 16, true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);

        // Recovery #2 succeeds (reaches MaxAggressiveRecoveries = 2)
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 30.0), 12, true);
        Assert.AreEqual(DownloadStrategy.Aggressive, scheduler.EffectiveStrategy);
        Assert.AreEqual(2, GetField<int>(scheduler, "_aggressiveRecoveryCount"));

        // Downgrade #3 (soft fault) -> Conservative; no further recovery allowed (oscillation guard)
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        scheduler.RecordStrategyFault(503, null, isLowSpeedReconnect: false);
        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 30.0), 16, true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);

        fakeTime.Advance(TimeSpan.FromSeconds(20));
        totalBytes += 1_200_000_000;
        scheduler.EvaluateAutoStrategy(fakeTime.GetTimestamp(), 60_000_000, totalBytes, CleanTelemetry(rttMs: 30.0), 12, true);
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
    }

    [TestMethod]
    public async Task StrategyElapsedSeconds_TracksDurationAndResetsOnTierSwitch()
    {
        var fakeTime = new FakeTimeProvider();
        await using var scheduler = new WorkerPoolScheduler(
            downloadOption: new DownloadOption { Strategy = DownloadStrategy.Auto },
            timeProvider: fakeTime);

        scheduler.ConfigureInitialStrategy(new StrategySelectionResult(
            DownloadStrategy.Aggressive,
            StrategySelectionRule.LowLatencyLargeFile,
            EffectiveLatencyMs: 25));

        Assert.AreEqual(0.0, scheduler.GetSchedulerTelemetrySnapshot().StrategyElapsedSeconds, 0.01);

        fakeTime.Advance(TimeSpan.FromSeconds(25));
        Assert.AreEqual(25.0, scheduler.GetSchedulerTelemetrySnapshot().StrategyElapsedSeconds, 0.01);

        // Trigger downgrade (429 rate limit) -> Aggressive to Conservative; elapsed duration must reset to 0.
        scheduler.RecordStrategyFault(429, null, isLowSpeedReconnect: false);
        scheduler.EvaluateAutoStrategy(
            fakeTime.GetTimestamp(),
            currentSmoothedBps: 5_000_000,
            totalDownloadedBytes: 100_000_000,
            CleanTelemetry());
        Assert.AreEqual(DownloadStrategy.Conservative, scheduler.EffectiveStrategy);
        Assert.AreEqual(0.0, scheduler.GetSchedulerTelemetrySnapshot().StrategyElapsedSeconds, 0.01);

        fakeTime.Advance(TimeSpan.FromSeconds(83));
        Assert.AreEqual(83.0, scheduler.GetSchedulerTelemetrySnapshot().StrategyElapsedSeconds, 0.01);
    }
}
