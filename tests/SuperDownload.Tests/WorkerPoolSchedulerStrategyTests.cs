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
        Assert.IsTrue(GetField<bool>(scheduler, "_hasDowngradedFromAggressive"));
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
}
