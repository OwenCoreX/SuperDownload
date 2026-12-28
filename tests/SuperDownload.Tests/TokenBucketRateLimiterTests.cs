using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;

namespace SuperDownload.Tests;

[TestClass]
public sealed class TokenBucketRateLimiterTests
{
    [TestMethod]
    public void ThrottleAsync_UnlimitedOrNonPositiveBytes_CompletesSynchronously()
    {
        var unlimited = new TokenBucketRateLimiter(0);
        Assert.AreEqual(0L, unlimited.RateLimitBytesPerSecond);

        ValueTask vt1 = unlimited.ThrottleAsync(1024 * 1024);
        Assert.IsTrue(vt1.IsCompletedSuccessfully);

        var limited = new TokenBucketRateLimiter(10_000);
        ValueTask vt2 = limited.ThrottleAsync(0);
        ValueTask vt3 = limited.ThrottleAsync(-50);
        Assert.IsTrue(vt2.IsCompletedSuccessfully);
        Assert.IsTrue(vt3.IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task ThrottleAsync_ExceedingBurstCapacity_DelaysProportionally()
    {
        // 100 KB/s -> initial burst is 25 KB (0.25s). Consuming 45 KB creates 20 KB deficit (~200ms wait).
        var limiter = new TokenBucketRateLimiter(100_000);

        ValueTask withinBurst = limiter.ThrottleAsync(20_000);
        Assert.IsTrue(withinBurst.IsCompletedSuccessfully);

        var sw = Stopwatch.StartNew();
        await limiter.ThrottleAsync(25_000);
        sw.Stop();

        Assert.IsTrue(sw.ElapsedMilliseconds >= 120,
            $"Expected async throttle delay >= 120ms for 20 KB deficit at 100 KB/s, actual {sw.ElapsedMilliseconds}ms.");
    }

    [TestMethod]
    public async Task SetRateLimit_HotReloadToUnlimitedOrHigherRate_WakesWaitingCallerImmediately()
    {
        // 10 KB/s -> burst = 4096 B. Consuming 64 KB would normally block for ~6 seconds.
        var limiter = new TokenBucketRateLimiter(10_000);
        var sw = Stopwatch.StartNew();

        Task waitTask = limiter.ThrottleAsync(64_000).AsTask();
        await Task.Delay(50);
        Assert.IsFalse(waitTask.IsCompleted);

        // Hot-reload to unlimited (0) -> should wake waiting caller immediately
        limiter.SetRateLimit(0);
        await waitTask.WaitAsync(TimeSpan.FromSeconds(1));
        sw.Stop();

        Assert.AreEqual(0L, limiter.RateLimitBytesPerSecond);
        Assert.IsTrue(sw.ElapsedMilliseconds < 1500,
            $"Expected hot-reload wake-up well under 1.5s, actual {sw.ElapsedMilliseconds}ms.");

        // Repeat test: hot-reload from slow rate (10 KB/s) to high rate (10 MB/s) clears stale debt and wakes immediately
        limiter.SetRateLimit(10_000);
        sw.Restart();
        Task waitTask2 = limiter.ThrottleAsync(64_000).AsTask();
        await Task.Delay(50);
        Assert.IsFalse(waitTask2.IsCompleted);

        limiter.SetRateLimit(10_000_000);
        await waitTask2.WaitAsync(TimeSpan.FromSeconds(1));
        sw.Stop();

        Assert.AreEqual(10_000_000L, limiter.RateLimitBytesPerSecond);
        Assert.IsTrue(sw.ElapsedMilliseconds < 1500,
            $"Expected hot-reload to higher rate to wake promptly, actual {sw.ElapsedMilliseconds}ms.");
    }

    [TestMethod]
    public async Task ThrottleAsync_CallerCancellation_ThrowsOperationCanceledException()
    {
        var limiter = new TokenBucketRateLimiter(10_000);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(async () =>
            await limiter.ThrottleAsync(100_000, cts.Token));
    }

    [TestMethod]
    public async Task ThrottleAsync_ConcurrentCallers_CompleteCleanlyWithoutDeadlock()
    {
        var limiter = new TokenBucketRateLimiter(500_000); // 500 KB/s

        Task[] workers = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(async () =>
            {
                for (int i = 0; i < 4; i++)
                {
                    await limiter.ThrottleAsync(4096);
                }
            }))
            .ToArray();

        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(5));
    }
}
