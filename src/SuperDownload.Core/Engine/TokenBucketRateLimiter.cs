using System.Diagnostics;

namespace SuperDownload.Core.Engine;

/// <summary>
/// Thread-safe async token bucket rate limiter shared across all workers and single-stream downloads.
/// Supports hot-reloading the rate limit at runtime without blocking active callers.
/// 线程安全的异步令牌桶限速器，供多线程分块 Worker 与单流下载共享，支持运行时无阻塞热更新限速值。
/// </summary>
public sealed class TokenBucketRateLimiter
{
    private const double MinBurstBytes = 4096.0;
    private const double BurstWindowSeconds = 0.25;
    private const double MaxSingleDelaySeconds = 30.0;

    private readonly object _sync = new();
    private long _rateLimitBytesPerSecond;
    private double _availableTokens;
    private long _lastRefillTimestamp;
    private CancellationTokenSource _rateChangedCts = new();

    /// <summary>
    /// Initializes a new <see cref="TokenBucketRateLimiter"/>.
    /// Values less than or equal to 0 disable rate limiting (unlimited).
    /// </summary>
    public TokenBucketRateLimiter(long initialBytesPerSecond = 0)
    {
        _lastRefillTimestamp = Stopwatch.GetTimestamp();
        if (initialBytesPerSecond > 0)
        {
            _rateLimitBytesPerSecond = initialBytesPerSecond;
            _availableTokens = ComputeMaxBurst(initialBytesPerSecond);
        }
    }

    /// <summary>
    /// Current rate limit in bytes per second. A value of 0 indicates unlimited throughput.
    /// 当前限速值（字节/秒），0 表示不限速。
    /// </summary>
    public long RateLimitBytesPerSecond => Volatile.Read(ref _rateLimitBytesPerSecond);

    /// <summary>
    /// Updates the rate limit immediately without blocking.
    /// Values less than or equal to 0 disable rate limiting and immediately release any waiting callers.
    /// 立即热更新限速值（&lt;= 0 表示取消限速），并唤醒正在等待限速延迟的调用方。
    /// </summary>
    public void SetRateLimit(long bytesPerSecond)
    {
        long normalized = bytesPerSecond > 0 ? bytesPerSecond : 0;
        CancellationTokenSource? previousCts = null;

        lock (_sync)
        {
            long previousRate = _rateLimitBytesPerSecond;
            if (previousRate == normalized)
            {
                return;
            }

            long now = Stopwatch.GetTimestamp();
            if (previousRate > 0)
            {
                RefillLocked(now, previousRate);
            }

            Volatile.Write(ref _rateLimitBytesPerSecond, normalized);
            _lastRefillTimestamp = now;

            if (normalized <= 0)
            {
                _availableTokens = 0;
            }
            else if (previousRate <= 0)
            {
                _availableTokens = ComputeMaxBurst(normalized);
            }
            else
            {
                double maxBurst = ComputeMaxBurst(normalized);
                if (normalized > previousRate && _availableTokens < 0)
                {
                    // Clear accumulated debt when raising the limit so callers accelerate immediately.
                    _availableTokens = 0;
                }
                else if (_availableTokens > maxBurst)
                {
                    _availableTokens = maxBurst;
                }
            }

            previousCts = _rateChangedCts;
            _rateChangedCts = new CancellationTokenSource();
        }

        // Cancel outside the lock; do not dispose previousCts to avoid ObjectDisposedException races
        // with readers that captured its Token just before the swap.
        try
        {
            previousCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }
    }

    /// <summary>
    /// Consumes <paramref name="byteCount"/> tokens from the bucket, asynchronously delaying when a deficit occurs.
    /// Returns synchronously on the fast path when unlimited, when <paramref name="byteCount"/> &lt;= 0,
    /// or when sufficient tokens are immediately available.
    /// </summary>
    public ValueTask ThrottleAsync(int byteCount, CancellationToken cancellationToken = default)
    {
        if (byteCount <= 0 || Volatile.Read(ref _rateLimitBytesPerSecond) <= 0)
        {
            return ValueTask.CompletedTask;
        }

        double deficitBytes;
        long rateAtReserve;
        CancellationToken rateChangeToken;

        lock (_sync)
        {
            rateAtReserve = _rateLimitBytesPerSecond;
            if (rateAtReserve <= 0)
            {
                return ValueTask.CompletedTask;
            }

            long now = Stopwatch.GetTimestamp();
            RefillLocked(now, rateAtReserve);

            _availableTokens -= byteCount;
            if (_availableTokens >= 0)
            {
                return ValueTask.CompletedTask;
            }

            deficitBytes = -_availableTokens;
            rateChangeToken = _rateChangedCts.Token;
        }

        return WaitForDeficitAsync(deficitBytes, rateAtReserve, rateChangeToken, cancellationToken);
    }

    private async ValueTask WaitForDeficitAsync(
        double remainingDeficitBytes,
        long currentRate,
        CancellationToken rateChangeToken,
        CancellationToken callerToken)
    {
        while (remainingDeficitBytes > 0)
        {
            callerToken.ThrowIfCancellationRequested();

            if (currentRate <= 0)
            {
                return;
            }

            double delaySeconds = remainingDeficitBytes / currentRate;
            if (delaySeconds <= 0.0005)
            {
                return;
            }

            double sliceSeconds = Math.Min(delaySeconds, MaxSingleDelaySeconds);
            TimeSpan delay = TimeSpan.FromSeconds(sliceSeconds);
            long waitStart = Stopwatch.GetTimestamp();

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, rateChangeToken);
            try
            {
                await Task.Delay(delay, linkedCts.Token).ConfigureAwait(false);
                remainingDeficitBytes -= sliceSeconds * currentRate;
            }
            catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
            {
                // Rate limit was hot-reloaded while sleeping.
                double elapsedSeconds = Stopwatch.GetElapsedTime(waitStart).TotalSeconds;
                remainingDeficitBytes -= elapsedSeconds * currentRate;

                long newRate;
                lock (_sync)
                {
                    newRate = _rateLimitBytesPerSecond;
                    rateChangeToken = _rateChangedCts.Token;
                }

                if (newRate <= 0 || remainingDeficitBytes <= 0)
                {
                    return;
                }

                if (newRate > currentRate)
                {
                    // Immediately honor higher limit without carrying over stale slow-rate debt.
                    return;
                }

                currentRate = newRate;
            }
        }
    }

    private void RefillLocked(long nowTimestamp, long rateBytesPerSecond)
    {
        double elapsedSeconds = Stopwatch.GetElapsedTime(_lastRefillTimestamp, nowTimestamp).TotalSeconds;
        if (elapsedSeconds <= 0)
        {
            return;
        }

        double maxBurst = ComputeMaxBurst(rateBytesPerSecond);
        double added = elapsedSeconds * rateBytesPerSecond;
        _availableTokens = Math.Min(maxBurst, _availableTokens + added);
        _lastRefillTimestamp = nowTimestamp;
    }

    private static double ComputeMaxBurst(long rateBytesPerSecond)
    {
        double quarterSecond = rateBytesPerSecond * BurstWindowSeconds;
        double minBurst = Math.Min(rateBytesPerSecond, MinBurstBytes);
        return Math.Clamp(quarterSecond, minBurst, rateBytesPerSecond);
    }
}
