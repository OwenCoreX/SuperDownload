using System.Diagnostics;

namespace SuperDownload.Core.Engine;

/// <summary>
/// Manages a primary download URL and verified mirror URLs for multi-source concurrent chunk downloads.
/// Dynamically routes chunk requests to the healthiest mirror with the highest estimated throughput per in-flight worker,
/// applying brief cooldowns on failures or HTTP 429 rate-limiting so sibling mirrors take over seamlessly.
/// 管理主下载源与已验证镜像源，基于 EMA 吞吐量与在途并发数动态选择最优源，并在失败或 429 限流时自动短暂冷却以平滑切换。
/// </summary>
public sealed class MirrorSourceManager
{
    private const double EmaAlpha = 0.3;
    private const double DefaultBaselineBytesPerSecond = 1_000_000.0; // 1 MB/s cold-start baseline
    private const double BaseFailureCooldownSeconds = 5.0;
    private const double BaseRateLimitCooldownSeconds = 10.0;
    private const double MaxCooldownSeconds = 15.0;
    private const double FailureSpeedDecayFactor = 0.7;

    private readonly object _sync = new();
    private readonly MirrorEndpointState[] _sources;
    private readonly Dictionary<string, MirrorEndpointState> _sourceByUrl;
    private readonly IReadOnlyList<string> _allUrls;

    /// <summary>
    /// Initializes a new <see cref="MirrorSourceManager"/> with a required primary URL and optional mirror URLs.
    /// </summary>
    public MirrorSourceManager(string primaryUrl, IEnumerable<string>? mirrorUrls = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryUrl);

        string normalizedPrimary = primaryUrl.Trim();
        var urls = new List<string> { normalizedPrimary };
        var seen = new HashSet<string>(StringComparer.Ordinal) { normalizedPrimary };

        if (mirrorUrls is not null)
        {
            foreach (string? candidate in mirrorUrls)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                string trimmed = candidate.Trim();
                if (seen.Add(trimmed))
                {
                    urls.Add(trimmed);
                }
            }
        }

        _allUrls = urls.AsReadOnly();
        _sources = new MirrorEndpointState[urls.Count];
        _sourceByUrl = new Dictionary<string, MirrorEndpointState>(urls.Count, StringComparer.Ordinal);

        for (int i = 0; i < urls.Count; i++)
        {
            var state = new MirrorEndpointState(urls[i], i);
            _sources[i] = state;
            _sourceByUrl[urls[i]] = state;
        }
    }

    /// <summary>
    /// All managed URLs, with the primary URL at index 0 followed by deduplicated mirrors.
    /// </summary>
    public IReadOnlyList<string> AllUrls => _allUrls;

    /// <summary>
    /// Whether at least one additional mirror URL is available alongside the primary URL.
    /// </summary>
    public bool HasMirrors => _sources.Length > 1;

    /// <summary>
    /// Returns the number of currently available (not cooling down) sources and the total managed sources.
    /// 返回当前可用（未处于冷却状态）的源数量与托管的总源数量。
    /// </summary>
    public (int AvailableCount, int TotalCount) GetHealthSnapshot()
    {
        if (_sources.Length <= 1)
        {
            return (_sources.Length, _sources.Length);
        }

        long now = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            int available = 0;
            for (int i = 0; i < _sources.Length; i++)
            {
                if (!_sources[i].IsCoolingDown(now))
                {
                    available++;
                }
            }

            return (available, _sources.Length);
        }
    }

    /// <summary>
    /// Selects the best currently available URL based on <c>EMA throughput / (inFlight + 1)</c>,
    /// avoiding cooled-down sources unless all sources are cooling down.
    /// Does not modify in-flight counts; use <see cref="AcquireUrl"/> / <see cref="ReleaseUrl"/> for leased tracking.
    /// </summary>
    public string SelectBestUrl(string? excludeUrl = null)
    {
        if (_sources.Length == 1)
        {
            return _sources[0].Url;
        }

        lock (_sync)
        {
            return SelectBestSourceLocked(excludeUrl, Stopwatch.GetTimestamp()).Url;
        }
    }

    /// <summary>
    /// Atomically selects the best available URL and increments its in-flight lease count.
    /// Pair with <see cref="ReleaseUrl"/> when the chunk request completes or fails.
    /// </summary>
    public string AcquireUrl(string? excludeUrl = null)
    {
        lock (_sync)
        {
            MirrorEndpointState chosen = _sources.Length == 1
                ? _sources[0]
                : SelectBestSourceLocked(excludeUrl, Stopwatch.GetTimestamp());

            chosen.InFlight++;
            return chosen.Url;
        }
    }

    /// <summary>
    /// Releases a previously acquired URL lease and records transfer outcome for adaptive routing.
    /// </summary>
    public void ReleaseUrl(
        string url,
        long bytesTransferred,
        TimeSpan elapsed,
        bool succeeded,
        bool isRateLimited = false)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        lock (_sync)
        {
            if (!_sourceByUrl.TryGetValue(url, out MirrorEndpointState? state))
            {
                return;
            }

            if (state.InFlight > 0)
            {
                state.InFlight--;
            }

            if (succeeded)
            {
                state.ConsecutiveFailures = 0;
                state.CooldownUntilTimestamp = 0;
                state.SuccessCount++;

                if (bytesTransferred > 0)
                {
                    state.TotalBytesTransferred += bytesTransferred;
                    if (elapsed > TimeSpan.Zero)
                    {
                        double seconds = Math.Max(elapsed.TotalSeconds, 0.001);
                        double sampleBps = bytesTransferred / seconds;
                        state.EmaBytesPerSecond = state.HasSpeedSample
                            ? (EmaAlpha * sampleBps) + ((1.0 - EmaAlpha) * state.EmaBytesPerSecond)
                            : sampleBps;
                        state.HasSpeedSample = true;
                    }
                }
            }
            else
            {
                state.FailureCount++;
                state.ConsecutiveFailures++;

                double cooldownSeconds = isRateLimited
                    ? Math.Min(MaxCooldownSeconds, BaseRateLimitCooldownSeconds + ((state.ConsecutiveFailures - 1) * 2.5))
                    : Math.Min(MaxCooldownSeconds, BaseFailureCooldownSeconds * state.ConsecutiveFailures);

                long now = Stopwatch.GetTimestamp();
                long cooldownTicks = (long)(cooldownSeconds * Stopwatch.Frequency);
                state.CooldownUntilTimestamp = now + cooldownTicks;

                if (state.HasSpeedSample)
                {
                    state.EmaBytesPerSecond = Math.Max(1.0, state.EmaBytesPerSecond * FailureSpeedDecayFactor);
                }
            }
        }
    }

    private MirrorEndpointState SelectBestSourceLocked(string? excludeUrl, long nowTimestamp)
    {
        double baselineSpeed = ComputeBaselineSpeedLocked(nowTimestamp);

        // Tier 1: healthy (not cooling down) and not excluded.
        MirrorEndpointState? best = FindBestCandidate(nowTimestamp, baselineSpeed, excludeUrl, allowCoolingDown: false);
        if (best is not null)
        {
            return best;
        }

        // Tier 2: healthy even if it matches excludeUrl.
        if (!string.IsNullOrEmpty(excludeUrl))
        {
            best = FindBestCandidate(nowTimestamp, baselineSpeed, excludeUrl: null, allowCoolingDown: false);
            if (best is not null)
            {
                return best;
            }
        }

        // Tier 3: all sources are cooling down — prefer non-excluded source whose cooldown expires soonest.
        best = FindSoonestCooldownCandidate(excludeUrl);
        if (best is not null)
        {
            return best;
        }

        // Tier 4: fallback across all sources.
        return FindSoonestCooldownCandidate(excludeUrl: null) ?? _sources[0];
    }

    private MirrorEndpointState? FindBestCandidate(
        long nowTimestamp,
        double baselineSpeed,
        string? excludeUrl,
        bool allowCoolingDown)
    {
        MirrorEndpointState? best = null;
        double bestScore = double.NegativeInfinity;

        for (int i = 0; i < _sources.Length; i++)
        {
            MirrorEndpointState candidate = _sources[i];

            if (!string.IsNullOrEmpty(excludeUrl) &&
                string.Equals(candidate.Url, excludeUrl, StringComparison.Ordinal))
            {
                continue;
            }

            if (!allowCoolingDown && candidate.IsCoolingDown(nowTimestamp))
            {
                continue;
            }

            double effectiveSpeed = candidate.HasSpeedSample
                ? Math.Max(candidate.EmaBytesPerSecond, 1.0)
                : baselineSpeed;

            double score = effectiveSpeed / (candidate.InFlight + 1);

            if (best is null ||
                score > bestScore + 1e-6 ||
                (Math.Abs(score - bestScore) <= 1e-6 && IsPreferredTieBreak(candidate, best)))
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private MirrorEndpointState? FindSoonestCooldownCandidate(string? excludeUrl)
    {
        MirrorEndpointState? best = null;

        for (int i = 0; i < _sources.Length; i++)
        {
            MirrorEndpointState candidate = _sources[i];

            if (!string.IsNullOrEmpty(excludeUrl) &&
                string.Equals(candidate.Url, excludeUrl, StringComparison.Ordinal))
            {
                continue;
            }

            if (best is null ||
                candidate.CooldownUntilTimestamp < best.CooldownUntilTimestamp ||
                (candidate.CooldownUntilTimestamp == best.CooldownUntilTimestamp && IsPreferredTieBreak(candidate, best)))
            {
                best = candidate;
            }
        }

        return best;
    }

    private double ComputeBaselineSpeedLocked(long nowTimestamp)
    {
        double sum = 0;
        int count = 0;

        for (int i = 0; i < _sources.Length; i++)
        {
            MirrorEndpointState source = _sources[i];
            if (source.HasSpeedSample && !source.IsCoolingDown(nowTimestamp))
            {
                sum += source.EmaBytesPerSecond;
                count++;
            }
        }

        return count > 0 ? Math.Max(sum / count, 1.0) : DefaultBaselineBytesPerSecond;
    }

    private static bool IsPreferredTieBreak(MirrorEndpointState candidate, MirrorEndpointState currentBest)
    {
        if (candidate.InFlight != currentBest.InFlight)
        {
            return candidate.InFlight < currentBest.InFlight;
        }

        if (candidate.ConsecutiveFailures != currentBest.ConsecutiveFailures)
        {
            return candidate.ConsecutiveFailures < currentBest.ConsecutiveFailures;
        }

        return candidate.OrderIndex < currentBest.OrderIndex;
    }

    private sealed class MirrorEndpointState
    {
        public string Url { get; }
        public int OrderIndex { get; }
        public int InFlight;
        public double EmaBytesPerSecond;
        public bool HasSpeedSample;
        public int ConsecutiveFailures;
        public long CooldownUntilTimestamp;
        public long TotalBytesTransferred;
        public int SuccessCount;
        public int FailureCount;

        public MirrorEndpointState(string url, int orderIndex)
        {
            Url = url;
            OrderIndex = orderIndex;
        }

        public bool IsCoolingDown(long nowTimestamp) =>
            CooldownUntilTimestamp > 0 && nowTimestamp < CooldownUntilTimestamp;
    }
}
