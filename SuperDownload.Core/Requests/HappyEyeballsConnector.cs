using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace SuperDownload.Core.Requests
{
    /// <summary>
    /// RFC 8305-inspired dual-stack IPv4/IPv6 Happy Eyeballs TCP connector with winning-IP latency caching.
    /// Prevents stalling on slow or black-holed IPv6 routes by racing candidate addresses and caching the fastest endpoint.
    /// 参照 RFC 8305 的 IPv4/IPv6 双栈竞速连接器（Happy Eyeballs），并缓存最快获胜 IP：
    /// 避免在黑洞或高延迟 IPv6 路由上阻塞，通过竞速挑选握手 RTT 最低的端点。
    /// </summary>
    internal sealed class HappyEyeballsConnector
    {
        private static readonly TimeSpan WinnerCacheTtl = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan DualStackStaggerDelay = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan SubsequentAttemptDelay = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan CachedWinnerMinHeadStart = TimeSpan.FromMilliseconds(120);
        private static readonly TimeSpan CachedWinnerMaxHeadStart = TimeSpan.FromMilliseconds(350);
        private const int MaxRaceCandidates = 6;

        private sealed record CachedWinner(IPAddress Address, double ConnectRttMs, DateTimeOffset ExpiresAtUtc);

        private readonly ILogger _logger;
        private readonly ConcurrentDictionary<string, CachedWinner> _winnerCache = new(StringComparer.OrdinalIgnoreCase);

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

            IPAddress[] ordered = BuildInterleavedCandidates(resolved, host, out bool hasCachedWinner, out double cachedRttMs);
            if (ordered.Length == 1)
            {
                long start = Stopwatch.GetTimestamp();
                Stream stream = await ConnectSingleEndpointAsync(
                    new IPEndPoint(ordered[0], port),
                    configureSocket: null,
                    cancellationToken).ConfigureAwait(false);
                RecordWinner(host, ordered[0], Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                return stream;
            }

            return await RaceAndCacheAsync(
                cacheKey: host,
                candidates: ordered,
                port: port,
                hasCachedWinner: hasCachedWinner,
                cachedRttMs: cachedRttMs,
                configureSocket: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Races a pre-resolved list of target IPs (for example, direct physical-NIC IPv4 edges)
        /// and caches the lowest-RTT winner for subsequent connections to the same host.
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

            IPAddress[] ordered = BuildInterleavedCandidates(targets, host, out bool hasCachedWinner, out double cachedRttMs);
            if (ordered.Length == 1)
            {
                return ConnectSingleAndCacheAsync(host, ordered[0], port, configureSocket, cancellationToken);
            }

            return new ValueTask<Stream>(RaceAndCacheAsync(
                cacheKey: host,
                candidates: ordered,
                port: port,
                hasCachedWinner: hasCachedWinner,
                cachedRttMs: cachedRttMs,
                configureSocket: configureSocket,
                cancellationToken: cancellationToken));
        }

        private async ValueTask<Stream> ConnectSingleAndCacheAsync(
            string host,
            IPAddress ip,
            int port,
            Action<Socket>? configureSocket,
            CancellationToken cancellationToken)
        {
            long start = Stopwatch.GetTimestamp();
            Stream stream = await ConnectSingleEndpointAsync(
                new IPEndPoint(ip, port),
                configureSocket,
                cancellationToken).ConfigureAwait(false);
            RecordWinner(host, ip, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return stream;
        }

        private async Task<Stream> RaceAndCacheAsync(
            string cacheKey,
            IPAddress[] candidates,
            int port,
            bool hasCachedWinner,
            double cachedRttMs,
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
                        TimeSpan stagger = GetStaggerDelay(i, hasCachedWinner, cachedRttMs, candidates[0], candidates[i]);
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
                            if (TryConsumeWinner(attemptTask, out var winner, ref lastException))
                            {
                                await delayCts.CancelAsync().ConfigureAwait(false);
                                raceCts.Cancel();
                                CleanupLosingAttempts(activeTasks);
                                RecordWinner(cacheKey, winner.Ip, winner.ElapsedMs);
                                LogRaceResultIfChanged(cacheKey, candidates[0], winner.Ip, winner.ElapsedMs, hasCachedWinner);
                                return new NetworkStream(winner.Socket, ownsSocket: true);
                            }
                        }

                        if (delayTask.IsCompleted && activeTasks.Count == 0 && cancellationToken.IsCancellationRequested)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        await delayCts.CancelAsync().ConfigureAwait(false);
                    }

                    activeTasks.Add(ConnectAttemptAsync(candidates[i], port, configureSocket, raceCts.Token));
                }

                // All candidates launched; wait for the first one to succeed or all to fail.
                while (activeTasks.Count > 0)
                {
                    var finished = await Task.WhenAny(activeTasks).ConfigureAwait(false);
                    activeTasks.Remove(finished);
                    if (TryConsumeWinner(finished, out var winner, ref lastException))
                    {
                        raceCts.Cancel();
                        CleanupLosingAttempts(activeTasks);
                        RecordWinner(cacheKey, winner.Ip, winner.ElapsedMs);
                        LogRaceResultIfChanged(cacheKey, candidates[0], winner.Ip, winner.ElapsedMs, hasCachedWinner);
                        return new NetworkStream(winner.Socket, ownsSocket: true);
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

        private static TimeSpan GetStaggerDelay(
            int candidateIndex,
            bool hasCachedWinner,
            double cachedRttMs,
            IPAddress firstCandidate,
            IPAddress nextCandidate)
        {
            // Give a previously proven winning IP a bounded head start to avoid redundant SYN bursts.
            if (hasCachedWinner && candidateIndex == 1)
            {
                double headStartMs = cachedRttMs > 0
                    ? Math.Clamp(cachedRttMs * 1.5, CachedWinnerMinHeadStart.TotalMilliseconds, CachedWinnerMaxHeadStart.TotalMilliseconds)
                    : CachedWinnerMaxHeadStart.TotalMilliseconds;
                return TimeSpan.FromMilliseconds(headStartMs);
            }

            // On cold start across IPv4 vs IPv6, race aggressively so the lower-RTT family wins immediately.
            if (!hasCachedWinner && candidateIndex == 1 && firstCandidate.AddressFamily != nextCandidate.AddressFamily)
            {
                return DualStackStaggerDelay;
            }

            return SubsequentAttemptDelay;
        }

        private IPAddress[] BuildInterleavedCandidates(
            IPAddress[] addresses,
            string cacheKey,
            out bool hasCachedWinner,
            out double cachedRttMs)
        {
            hasCachedWinner = false;
            cachedRttMs = 0;

            IPAddress? cachedIp = null;
            if (_winnerCache.TryGetValue(cacheKey, out CachedWinner? cached) &&
                cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                cachedIp = cached.Address;
                cachedRttMs = cached.ConnectRttMs;
            }

            // Deduplicate while separating families.
            var ipv4 = new List<IPAddress>();
            var ipv6 = new List<IPAddress>();
            var seen = new HashSet<IPAddress>();

            foreach (IPAddress ip in addresses)
            {
                if (!seen.Add(ip))
                {
                    continue;
                }

                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    ipv4.Add(ip);
                }
                else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    ipv6.Add(ip);
                }
            }

            var ordered = new List<IPAddress>(ipv4.Count + ipv6.Count);
            if (cachedIp != null && seen.Contains(cachedIp))
            {
                hasCachedWinner = true;
                ordered.Add(cachedIp);
                ipv4.Remove(cachedIp);
                ipv6.Remove(cachedIp);
            }

            // Interleave IPv4 and IPv6 (preferring IPv4 slightly on cold start ties avoids broken/high-RTT IPv6 tunnels,
            // while the 50ms stagger ensures IPv6 still wins whenever it is genuinely faster).
            int maxLen = Math.Max(ipv4.Count, ipv6.Count);
            for (int i = 0; i < maxLen; i++)
            {
                if (i < ipv4.Count)
                {
                    ordered.Add(ipv4[i]);
                }

                if (i < ipv6.Count)
                {
                    ordered.Add(ipv6[i]);
                }
            }

            return ordered.ToArray();
        }

        private void RecordWinner(string cacheKey, IPAddress ip, double elapsedMs)
        {
            _winnerCache[cacheKey] = new CachedWinner(ip, elapsedMs, DateTimeOffset.UtcNow + WinnerCacheTtl);
        }

        private void LogRaceResultIfChanged(
            string host,
            IPAddress firstCandidate,
            IPAddress winnerIp,
            double elapsedMs,
            bool hadCachedWinner)
        {
            if (!hadCachedWinner || !firstCandidate.Equals(winnerIp))
            {
                _logger.LogDebug(
                    "Happy Eyeballs selected {WinnerIp} ({Family}) for {Host} in {ConnectMs:F0}ms (first={FirstIp}).",
                    winnerIp,
                    winnerIp.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4",
                    host,
                    elapsedMs,
                    firstCandidate);
            }
        }

        private static bool TryConsumeWinner(
            Task<(Socket Socket, IPAddress Ip, double ElapsedMs)> task,
            out (Socket Socket, IPAddress Ip, double ElapsedMs) winner,
            ref Exception? lastException)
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
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static async Task<Stream> ConnectSingleEndpointAsync(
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
    }
}
