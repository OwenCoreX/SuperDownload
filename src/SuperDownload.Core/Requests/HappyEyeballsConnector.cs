using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace SuperDownload.Core.Requests
{
    /// <summary>
    /// RFC 8305-inspired dual-stack IPv4/IPv6 Happy Eyeballs connector with Multi-IP CDN Striping.
    /// Maintains a per-host health pool tracking connect RTT, live socket throughput (EMA bytes/s),
    /// active connection leases, and failure cooldowns so concurrent workers automatically stripe across
    /// all fast edge IPs instead of pinning onto a single IP or stalling on slow/black-holed routes.
    /// 参照 RFC 8305 的 IPv4/IPv6 双栈竞速连接器，并内置多 IP CDN 条带化健康池：
    /// 按主机维度追踪每个边缘 IP 的握手 RTT、实时吞吐量（EMA 字节/秒）、活跃连接数与故障冷却，
    /// 让并发 Worker 自动分散到多个高速边缘 IP 上，突破单 IP 限速并规避慢节点。
    /// </summary>
    internal sealed class HappyEyeballsConnector
    {
        private static readonly TimeSpan DualStackStaggerDelay = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan SubsequentAttemptDelay = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan PrimaryMinHeadStart = TimeSpan.FromMilliseconds(120);
        private static readonly TimeSpan PrimaryMaxHeadStart = TimeSpan.FromMilliseconds(350);
        private static readonly TimeSpan EndpointStaleTtl = TimeSpan.FromMinutes(10);
        private const int MaxRaceCandidates = 6;
        private const double RttEmaAlpha = 0.3;
        private const double SpeedEmaAlpha = 0.3;
        private const double BaseFailureCooldownSeconds = 5.0;
        private const double MaxFailureCooldownSeconds = 30.0;
        private const double FailureSpeedDecayFactor = 0.6;
        private const long MinFlushBytes = 256 * 1024;
        private const double MinFlushSeconds = 1.0;
        private const double MaxFlushIntervalSeconds = 3.0;

        private readonly ILogger _logger;
        private readonly ConcurrentDictionary<string, HostIpPool> _hostPools = new(StringComparer.OrdinalIgnoreCase);

        public HappyEyeballsConnector(ILogger logger)
        {
            _logger = logger;
        }

        public async ValueTask<Stream> ConnectAsync(
            string host,
            int port,
            CancellationToken cancellationToken)
        {
            // Literal IPs and loopback addresses bypass DNS & racing overhead.
            if (IsLoopbackOrLiteral(host, out IPAddress? literalIp))
            {
                if (literalIp != null)
                {
                    return await ConnectSingleEndpointAsync(
                        new IPEndPoint(literalIp, port),
                        configureSocket: null,
                        cancellationToken).ConfigureAwait(false);
                }

                return await ConnectStandardAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            IPAddress[] resolved;
            try
            {
                resolved = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Dual-stack DNS lookup failed for {Host}; falling back to standard socket connect.", host);
                return await ConnectStandardAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            if (resolved.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            HostIpPool pool = GetOrCreatePool(host);
            IPAddress[] ordered = pool.SelectCandidates(resolved, out bool primaryIsProbed, out double primaryRttMs);
            if (ordered.Length == 1)
            {
                return await ConnectSingleTrackedAsync(host, pool, ordered[0], port, configureSocket: null, cancellationToken).ConfigureAwait(false);
            }

            return await RaceAndTrackAsync(
                host: host,
                pool: pool,
                candidates: ordered,
                port: port,
                primaryIsProbed: primaryIsProbed,
                primaryRttMs: primaryRttMs,
                configureSocket: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Races and stripes a pre-resolved list of target IPs (for example, direct physical-NIC IPv4 edges)
        /// across the host's IP health pool.
        /// </summary>
        public ValueTask<Stream> RaceTargetsAsync(
            string host,
            IPAddress[] targets,
            int port,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            if (targets.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            HostIpPool pool = GetOrCreatePool(host);
            IPAddress[] ordered = pool.SelectCandidates(targets, out bool primaryIsProbed, out double primaryRttMs);
            if (ordered.Length == 1)
            {
                return new ValueTask<Stream>(ConnectSingleTrackedAsync(host, pool, ordered[0], port, configureSocket, cancellationToken));
            }

            return new ValueTask<Stream>(RaceAndTrackAsync(
                host: host,
                pool: pool,
                candidates: ordered,
                port: port,
                primaryIsProbed: primaryIsProbed,
                primaryRttMs: primaryRttMs,
                configureSocket: configureSocket,
                cancellationToken: cancellationToken));
        }

        /// <summary>
        /// Records a soft throughput penalty against a remote IP (used when relative straggler eviction
        /// detects an unusually slow socket so subsequent connections favor healthier edges).
        /// 对被相对慢速淘汰的远端 IP 施加软降权与短时冷却，促使重连与后续新线程优先转向高速边缘 IP。
        /// </summary>
        public void ReportSlowIp(string? host, IPAddress? ip, double observedBps = 0)
        {
            if (string.IsNullOrWhiteSpace(host) || ip == null)
            {
                return;
            }

            if (_hostPools.TryGetValue(host, out HostIpPool? pool))
            {
                pool.RecordSlowPenalty(ip, observedBps);
            }
        }

        /// <summary>
        /// Overload accepting a string IP address for straggler eviction feedback.
        /// 接受字符串形式 IP 的慢节点降权回调重载。
        /// </summary>
        public void ReportSlowIp(string? host, string? ipText, double observedBps = 0)
        {
            if (!string.IsNullOrWhiteSpace(ipText) && IPAddress.TryParse(ipText.Trim(), out IPAddress? parsed))
            {
                ReportSlowIp(host, parsed, observedBps);
            }
        }

        private HostIpPool GetOrCreatePool(string host)
        {
            return _hostPools.GetOrAdd(host, static _ => new HostIpPool());
        }

        private async Task<Stream> ConnectSingleTrackedAsync(
            string host,
            HostIpPool pool,
            IPAddress ip,
            int port,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                var networkStream = await ConnectSingleEndpointAsync(
                    new IPEndPoint(ip, port),
                    configureSocket,
                    cancellationToken).ConfigureAwait(false);
                double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                IpEndpointStats stats = pool.RecordConnectSuccess(ip, elapsedMs);
                return new TrackedIpStream(networkStream, pool, stats, ip);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                pool.RecordConnectFailure(ip);
                throw;
            }
        }

        private async Task<Stream> RaceAndTrackAsync(
            string host,
            HostIpPool pool,
            IPAddress[] candidates,
            int port,
            bool primaryIsProbed,
            double primaryRttMs,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            int count = Math.Min(candidates.Length, MaxRaceCandidates);
            using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var activeTasks = new List<Task<(Socket Socket, IPAddress Ip, double ElapsedMs)>>(count);
            Exception? lastException = null;

            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (i > 0)
                    {
                        TimeSpan stagger = GetStaggerDelay(i, primaryIsProbed, primaryRttMs, candidates[0], candidates[i]);
                        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(raceCts.Token);
                        Task delayTask = Task.Delay(stagger, delayCts.Token);

                        while (activeTasks.Count > 0)
                        {
                            Task completed = await Task.WhenAny(activeTasks.Cast<Task>().Append(delayTask)).ConfigureAwait(false);
                            if (completed == delayTask)
                            {
                                break;
                            }

                            var attemptTask = (Task<(Socket Socket, IPAddress Ip, double ElapsedMs)>)completed;
                            activeTasks.Remove(attemptTask);
                            if (TryConsumeWinner(attemptTask, pool, out var winner, ref lastException, cancellationToken.IsCancellationRequested))
                            {
                                await delayCts.CancelAsync().ConfigureAwait(false);
                                raceCts.Cancel();
                                CleanupLosingAttempts(activeTasks);
                                return WrapWinner(host, pool, candidates[0], winner, primaryIsProbed);
                            }
                        }

                        await delayCts.CancelAsync().ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    activeTasks.Add(ConnectAttemptAsync(pool, candidates[i], port, configureSocket, raceCts.Token));
                }

                // All candidates launched; wait for the first one to succeed or all to fail.
                while (activeTasks.Count > 0)
                {
                    var finished = await Task.WhenAny(activeTasks).ConfigureAwait(false);
                    activeTasks.Remove(finished);
                    if (TryConsumeWinner(finished, pool, out var winner, ref lastException, cancellationToken.IsCancellationRequested))
                    {
                        raceCts.Cancel();
                        CleanupLosingAttempts(activeTasks);
                        return WrapWinner(host, pool, candidates[0], winner, primaryIsProbed);
                    }
                }
            }
            catch
            {
                raceCts.Cancel();
                CleanupLosingAttempts(activeTasks);
                throw;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (lastException != null)
            {
                throw lastException;
            }

            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        private Stream WrapWinner(
            string host,
            HostIpPool pool,
            IPAddress firstCandidate,
            (Socket Socket, IPAddress Ip, double ElapsedMs) winner,
            bool hadProbedPrimary)
        {
            IpEndpointStats stats = pool.RecordConnectSuccess(winner.Ip, winner.ElapsedMs);
            if (!hadProbedPrimary || !firstCandidate.Equals(winner.Ip))
            {
                _logger.LogDebug(
                    "Multi-IP race selected {WinnerIp} ({Family}, inFlight={InFlight}) for {Host} in {ConnectMs:F0}ms (first={FirstIp}).",
                    winner.Ip,
                    winner.Ip.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4",
                    stats.InFlight,
                    host,
                    winner.ElapsedMs,
                    firstCandidate);
            }

            return new TrackedIpStream(new NetworkStream(winner.Socket, ownsSocket: true), pool, stats, winner.Ip);
        }

        private static TimeSpan GetStaggerDelay(
            int candidateIndex,
            bool primaryIsProbed,
            double primaryRttMs,
            IPAddress firstCandidate,
            IPAddress nextCandidate)
        {
            // Give an already-proven healthy primary a bounded head start to avoid unnecessary duplicate SYNs.
            if (primaryIsProbed && candidateIndex == 1)
            {
                double headStartMs = primaryRttMs > 0
                    ? Math.Clamp(primaryRttMs * 1.5, PrimaryMinHeadStart.TotalMilliseconds, PrimaryMaxHeadStart.TotalMilliseconds)
                    : PrimaryMaxHeadStart.TotalMilliseconds;
                return TimeSpan.FromMilliseconds(headStartMs);
            }

            // On cold start across IPv4 vs IPv6, race aggressively so the lower-RTT family wins immediately.
            if (!primaryIsProbed && candidateIndex == 1 && firstCandidate.AddressFamily != nextCandidate.AddressFamily)
            {
                return DualStackStaggerDelay;
            }

            return SubsequentAttemptDelay;
        }

        private static bool TryConsumeWinner(
            Task<(Socket Socket, IPAddress Ip, double ElapsedMs)> task,
            HostIpPool pool,
            out (Socket Socket, IPAddress Ip, double ElapsedMs) winner,
            ref Exception? lastException,
            bool outerCancelled)
        {
            if (task.IsCompletedSuccessfully)
            {
                winner = task.Result;
                return true;
            }

            if (task.IsFaulted && task.Exception != null)
            {
                lastException = task.Exception.GetBaseException();
            }

            winner = default;
            return false;
        }

        private static void CleanupLosingAttempts(List<Task<(Socket Socket, IPAddress Ip, double ElapsedMs)>> tasks)
        {
            foreach (var task in tasks)
            {
                _ = task.ContinueWith(
                    static t =>
                    {
                        if (t.IsCompletedSuccessfully)
                        {
                            try
                            {
                                t.Result.Socket.Dispose();
                            }
                            catch
                            {
                                // Ignore disposal errors for losing race sockets.
                            }
                        }
                        else if (t.IsFaulted)
                        {
                            _ = t.Exception;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        private static async Task<(Socket Socket, IPAddress Ip, double ElapsedMs)> ConnectAttemptAsync(
            HostIpPool pool,
            IPAddress ip,
            int port,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            long start = Stopwatch.GetTimestamp();
            try
            {
                configureSocket?.Invoke(socket);
                await socket.ConnectAsync(new IPEndPoint(ip, port), cancellationToken).ConfigureAwait(false);
                double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                return (socket, ip, elapsedMs);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                pool.RecordConnectFailure(ip);
                socket.Dispose();
                throw;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static async Task<NetworkStream> ConnectSingleEndpointAsync(
            IPEndPoint endPoint,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            var socket = new Socket(endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                configureSocket?.Invoke(socket);
                await socket.ConnectAsync(endPoint, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static async Task<Stream> ConnectStandardAsync(
            string host,
            int port,
            CancellationToken cancellationToken)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static bool IsLoopbackOrLiteral(string host, out IPAddress? literalIp)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                literalIp = null;
                return true;
            }

            if (IPAddress.TryParse(host, out IPAddress? parsed))
            {
                literalIp = parsed;
                return true;
            }

            literalIp = null;
            return false;
        }

        internal sealed class IpEndpointStats
        {
            public readonly object Sync = new();
            public IPAddress Address { get; }
            public int InFlight;
            public bool HasRttSample;
            public double ConnectRttMs;
            public bool HasSpeedSample;
            public double EmaBytesPerSecond;
            public int ConsecutiveFailures;
            public long CooldownUntilTimestamp;
            public long LastUpdatedTimestamp;

            public IpEndpointStats(IPAddress address)
            {
                Address = address;
            }

            public bool IsCoolingDown(long nowTimestamp) =>
                CooldownUntilTimestamp > 0 && nowTimestamp < CooldownUntilTimestamp;

            public bool IsStale(long nowTimestamp) =>
                LastUpdatedTimestamp > 0 && Stopwatch.GetElapsedTime(LastUpdatedTimestamp, nowTimestamp) > EndpointStaleTtl;
        }

        internal sealed class HostIpPool
        {
            private readonly ConcurrentDictionary<IPAddress, IpEndpointStats> _endpoints = new();
            private int _exploreCursor;

            public IPAddress[] SelectCandidates(IPAddress[] addresses, out bool primaryIsProbed, out double primaryRttMs)
            {
                primaryIsProbed = false;
                primaryRttMs = 0;

                long now = Stopwatch.GetTimestamp();
                var seen = new HashSet<IPAddress>();
                var untriedV4 = new List<IPAddress>();
                var untriedV6 = new List<IPAddress>();
                var probed = new List<(IPAddress Ip, double Score, double RttMs)>();
                var coolingDown = new List<(IPAddress Ip, long CooldownUntil)>();

                foreach (IPAddress ip in addresses)
                {
                    if (!seen.Add(ip) ||
                        ip.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
                    {
                        continue;
                    }

                    if (!_endpoints.TryGetValue(ip, out IpEndpointStats? stats))
                    {
                        if (ip.AddressFamily == AddressFamily.InterNetwork)
                        {
                            untriedV4.Add(ip);
                        }
                        else
                        {
                            untriedV6.Add(ip);
                        }
                        continue;
                    }

                    lock (stats.Sync)
                    {
                        if (stats.IsCoolingDown(now))
                        {
                            coolingDown.Add((ip, stats.CooldownUntilTimestamp));
                            continue;
                        }

                        if (!stats.HasRttSample || stats.IsStale(now))
                        {
                            if (ip.AddressFamily == AddressFamily.InterNetwork)
                            {
                                untriedV4.Add(ip);
                            }
                            else
                            {
                                untriedV6.Add(ip);
                            }
                            continue;
                        }

                        // Multi-IP striping score:
                        // Once real transfer throughput samples exist, route to highest (EMA B/s) / (inFlight + 1).
                        // Before throughput samples arrive, stripe across lowest-RTT edges via (1000 / rttMs) / (inFlight + 1).
                        double baseQuality = stats.HasSpeedSample
                            ? Math.Max(stats.EmaBytesPerSecond, 1.0)
                            : 1000.0 / Math.Max(stats.ConnectRttMs, 1.0);
                        double score = baseQuality / (stats.InFlight + 1);
                        probed.Add((ip, score, stats.ConnectRttMs));
                    }
                }

                // Prefer throughput-scored probed edges when all have throughput samples; otherwise keep RTT scores comparable.
                probed.Sort(static (a, b) => b.Score.CompareTo(a.Score));
                coolingDown.Sort(static (a, b) => a.CooldownUntil.CompareTo(b.CooldownUntil));

                var untried = new List<IPAddress>(untriedV4.Count + untriedV6.Count);
                int maxUntried = Math.Max(untriedV4.Count, untriedV6.Count);
                for (int i = 0; i < maxUntried; i++)
                {
                    if (i < untriedV4.Count) untried.Add(untriedV4[i]);
                    if (i < untriedV6.Count) untried.Add(untriedV6[i]);
                }

                // Rotate untried candidates slightly so concurrent workers probe distinct CDN edges instead of slamming the same one.
                if (untried.Count > 1)
                {
                    int offset = (Interlocked.Increment(ref _exploreCursor) & int.MaxValue) % untried.Count;
                    if (offset > 0)
                    {
                        var rotated = new List<IPAddress>(untried.Count);
                        for (int i = 0; i < untried.Count; i++)
                        {
                            rotated.Add(untried[(i + offset) % untried.Count]);
                        }
                        untried = rotated;
                    }
                }

                var ordered = new List<IPAddress>(untried.Count + probed.Count + coolingDown.Count);

                // Exploration vs exploitation:
                // When we still have untried CDN edge IPs, let every new connection try one untried edge first
                // (backed up by our best probed IP via Happy Eyeballs stagger) so the pool discovers all fast edges quickly.
                if (untried.Count > 0)
                {
                    ordered.Add(untried[0]);
                    if (probed.Count > 0)
                    {
                        ordered.Add(probed[0].Ip);
                    }

                    for (int i = 1; i < untried.Count; i++) ordered.Add(untried[i]);
                    for (int i = 1; i < probed.Count; i++) ordered.Add(probed[i].Ip);
                }
                else if (probed.Count > 0)
                {
                    primaryIsProbed = true;
                    primaryRttMs = probed[0].RttMs;
                    for (int i = 0; i < probed.Count; i++) ordered.Add(probed[i].Ip);
                }

                for (int i = 0; i < coolingDown.Count; i++) ordered.Add(coolingDown[i].Ip);

                return ordered.ToArray();
            }

            public IpEndpointStats RecordConnectSuccess(IPAddress ip, double connectRttMs)
            {
                long now = Stopwatch.GetTimestamp();
                var stats = _endpoints.GetOrAdd(ip, static addr => new IpEndpointStats(addr));
                lock (stats.Sync)
                {
                    stats.InFlight++;
                    stats.ConsecutiveFailures = 0;
                    stats.CooldownUntilTimestamp = 0;
                    stats.LastUpdatedTimestamp = now;
                    if (double.IsFinite(connectRttMs) && connectRttMs >= 0)
                    {
                        stats.ConnectRttMs = stats.HasRttSample
                            ? (RttEmaAlpha * connectRttMs) + ((1.0 - RttEmaAlpha) * stats.ConnectRttMs)
                            : connectRttMs;
                        stats.HasRttSample = true;
                    }
                }

                return stats;
            }

            public void RecordConnectFailure(IPAddress ip)
            {
                long now = Stopwatch.GetTimestamp();
                var stats = _endpoints.GetOrAdd(ip, static addr => new IpEndpointStats(addr));
                lock (stats.Sync)
                {
                    stats.ConsecutiveFailures++;
                    stats.LastUpdatedTimestamp = now;
                    double cooldownSec = Math.Min(MaxFailureCooldownSeconds, BaseFailureCooldownSeconds * Math.Pow(2, Math.Min(stats.ConsecutiveFailures - 1, 3)));
                    stats.CooldownUntilTimestamp = now + (long)(cooldownSec * Stopwatch.Frequency);
                    if (stats.HasSpeedSample)
                    {
                        stats.EmaBytesPerSecond = Math.Max(1.0, stats.EmaBytesPerSecond * FailureSpeedDecayFactor);
                    }
                }
            }

            public void RecordThroughputSample(IpEndpointStats stats, long bytesRead, double elapsedSeconds)
            {
                if (bytesRead <= 0 || !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0.001)
                {
                    return;
                }

                double sampleBps = bytesRead / elapsedSeconds;
                if (!double.IsFinite(sampleBps) || sampleBps <= 0)
                {
                    return;
                }

                long now = Stopwatch.GetTimestamp();
                lock (stats.Sync)
                {
                    stats.EmaBytesPerSecond = stats.HasSpeedSample
                        ? (SpeedEmaAlpha * sampleBps) + ((1.0 - SpeedEmaAlpha) * stats.EmaBytesPerSecond)
                        : sampleBps;
                    stats.HasSpeedSample = true;
                    stats.LastUpdatedTimestamp = now;
                }
            }

            public void RecordSlowPenalty(IPAddress ip, double observedBps)
            {
                if (!_endpoints.TryGetValue(ip, out IpEndpointStats? stats))
                {
                    return;
                }

                long now = Stopwatch.GetTimestamp();
                lock (stats.Sync)
                {
                    stats.LastUpdatedTimestamp = now;
                    double penalized = stats.HasSpeedSample
                        ? Math.Min(stats.EmaBytesPerSecond * FailureSpeedDecayFactor, observedBps > 0 ? observedBps : stats.EmaBytesPerSecond * FailureSpeedDecayFactor)
                        : Math.Max(1.0, observedBps);
                    stats.EmaBytesPerSecond = Math.Max(1.0, penalized);
                    stats.HasSpeedSample = true;
                    // Brief soft cooldown so the immediate reconnect chooses a different edge IP.
                    stats.CooldownUntilTimestamp = Math.Max(
                        stats.CooldownUntilTimestamp,
                        now + (long)(BaseFailureCooldownSeconds * Stopwatch.Frequency));
                }
            }

            public void ReleaseLease(IpEndpointStats stats, long pendingBytes, double pendingElapsedSeconds)
            {
                long now = Stopwatch.GetTimestamp();
                lock (stats.Sync)
                {
                    if (stats.InFlight > 0)
                    {
                        stats.InFlight--;
                    }

                    if (pendingBytes > 0 && pendingElapsedSeconds > 0.01)
                    {
                        double sampleBps = pendingBytes / pendingElapsedSeconds;
                        if (double.IsFinite(sampleBps) && sampleBps > 0)
                        {
                            stats.EmaBytesPerSecond = stats.HasSpeedSample
                                ? (SpeedEmaAlpha * sampleBps) + ((1.0 - SpeedEmaAlpha) * stats.EmaBytesPerSecond)
                                : sampleBps;
                            stats.HasSpeedSample = true;
                        }
                    }

                    stats.LastUpdatedTimestamp = now;
                }
            }
        }

        /// <summary>
        /// Lightweight pass-through stream wrapper that reports live socket throughput and active lease lifetime
        /// back into <see cref="HostIpPool"/> for Multi-IP CDN striping.
        /// </summary>
        internal sealed class TrackedIpStream : Stream
        {
            private readonly NetworkStream _inner;
            private readonly HostIpPool _pool;
            private readonly IpEndpointStats _stats;
            private long _windowStartTimestamp;
            private long _windowBytesRead;
            private int _disposed;

            public IPAddress RemoteIp { get; }
            public NetworkStream InnerStream => _inner;

            public TrackedIpStream(NetworkStream inner, HostIpPool pool, IpEndpointStats stats, IPAddress remoteIp)
            {
                _inner = inner;
                _pool = pool;
                _stats = stats;
                RemoteIp = remoteIp;
                _windowStartTimestamp = Stopwatch.GetTimestamp();
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => _inner.CanWrite;
            public override bool CanTimeout => _inner.CanTimeout;
            public override long Length => _inner.Length;
            public override long Position
            {
                get => _inner.Position;
                set => _inner.Position = value;
            }
            public override int ReadTimeout
            {
                get => _inner.ReadTimeout;
                set => _inner.ReadTimeout = value;
            }
            public override int WriteTimeout
            {
                get => _inner.WriteTimeout;
                set => _inner.WriteTimeout = value;
            }

            public override void Flush() => _inner.Flush();
            public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void SetLength(long value) => _inner.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
            public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                _inner.WriteAsync(buffer, offset, count, cancellationToken);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
                _inner.WriteAsync(buffer, cancellationToken);

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = _inner.Read(buffer, offset, count);
                if (read > 0) RecordBytes(read);
                return read;
            }

            public override int Read(Span<byte> buffer)
            {
                int read = _inner.Read(buffer);
                if (read > 0) RecordBytes(read);
                return read;
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                int read = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                if (read > 0) RecordBytes(read);
                return read;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read > 0) RecordBytes(read);
                return read;
            }

            private void RecordBytes(int bytesRead)
            {
                long total = Interlocked.Add(ref _windowBytesRead, bytesRead);
                long start = Interlocked.Read(ref _windowStartTimestamp);
                long now = Stopwatch.GetTimestamp();
                double elapsedSec = Stopwatch.GetElapsedTime(start, now).TotalSeconds;

                // Flush either when >= 256 KiB arrived over >= 1s (high-speed path)
                // OR when >= 3.0s elapsed regardless of byte count (exposes slow 10 KB/s edges within 3s instead of 20+s).
                bool shouldFlush = (total >= MinFlushBytes && elapsedSec >= MinFlushSeconds) ||
                                   elapsedSec >= MaxFlushIntervalSeconds;
                if (!shouldFlush)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _windowStartTimestamp, now, start) == start)
                {
                    long flushed = Interlocked.Exchange(ref _windowBytesRead, 0);
                    _pool.RecordThroughputSample(_stats, flushed, elapsedSec);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    ReleasePoolLease();
                    if (disposing)
                    {
                        _inner.Dispose();
                    }
                }

                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    ReleasePoolLease();
                    await _inner.DisposeAsync().ConfigureAwait(false);
                }

                await base.DisposeAsync().ConfigureAwait(false);
            }

            private void ReleasePoolLease()
            {
                long pendingBytes = Interlocked.Exchange(ref _windowBytesRead, 0);
                double pendingElapsed = Stopwatch.GetElapsedTime(Interlocked.Read(ref _windowStartTimestamp)).TotalSeconds;
                _pool.ReleaseLease(_stats, pendingBytes, pendingElapsed);
            }
        }
    }
}
