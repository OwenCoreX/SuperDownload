using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Requests;

namespace SuperDownload.Core.Services
{
    public sealed partial class DownloadService
    {
        private static HttpClient CreateHttpClient(
            DownloadOption effectiveOption,
            bool allowAutoRedirect,
            ILogger logger,
            DownloadDiagnostics? diagnostics,
            out Action<string?, string?, double>? slowIpReporter)
        {
            int maxPossibleWorkers = effectiveOption.EnableAdaptiveWorkers
                ? Math.Max(effectiveOption.MaxDegreeOfParallelism, Math.Clamp(effectiveOption.MaxAdaptiveWorkers, 1, 256))
                : effectiveOption.MaxDegreeOfParallelism;

            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = allowAutoRedirect,
                MaxAutomaticRedirections = effectiveOption.MaxAutomaticRedirections,
                ConnectTimeout = effectiveOption.HeaderTimeout,
                // Open additional HTTP/2 connections when concurrent streams approach server MAX_CONCURRENT_STREAMS
                // instead of multiplexing all workers onto a single TCP connection (prevents GOAWAY / RST_STREAM storms).
                // 当并发流逼近服务端单连接上限时自动建立多条 HTTP/2 连接，避免所有线程挤在同一条连接上触发 GOAWAY / RST_STREAM 风暴。
                EnableMultipleHttp2Connections = true,
                MaxConnectionsPerServer = Math.Max(maxPossibleWorkers, 64),
                // Keep persistent TCP/TLS connections warm across sequential chunks to avoid repeated handshakes on high-RTT links.
                // 保持长连接池温热以在多 Chunk 间充分复用 Keep-Alive 连接，减少高 RTT 链路的重复握手开销。
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(3),
                PooledConnectionLifetime = TimeSpan.FromMinutes(15),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
                KeepAlivePingDelay = TimeSpan.FromSeconds(30),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(15),
                // Disable automatic decompression so ranged binary downloads never suffer byte-offset corruption.
                // 禁用自动解压，防止分块二进制下载因透明解压导致字节偏移量错位损坏。
                AutomaticDecompression = DecompressionMethods.None
            };

            if (diagnostics != null)
            {
                handler.PlaintextStreamFilter = (context, _) =>
                {
                    if (context.PlaintextStream is SslStream sslStream)
                    {
                        diagnostics.ObserveTls(sslStream.SslProtocol, TryGetCipherSuiteDisplayName(sslStream));
                    }
                    else
                    {
                        diagnostics.ObservePlaintext();
                    }

                    return ValueTask.FromResult(context.PlaintextStream);
                };
            }

            ConfigureHandlerProxy(handler, effectiveOption, logger, diagnostics, out slowIpReporter);

            if (effectiveOption.AllowInsecureTls)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                logger.LogWarning("AllowInsecureTls is enabled: TLS/SSL server certificate validation is bypassed.");
            }

            // Use InfiniteTimeSpan on HttpClient itself so long-running chunk streams are governed strictly
            // by HeaderTimeout (handshake) and ReadIdleTimeout (stall/idle), never a fixed 100s total cap.
            // 将 HttpClient 整体超时设为 InfiniteTimeSpan，避免大文件分块被默认 100 秒硬上限误杀；
            // 握手与空闲超时由 HeaderTimeout 和 ReadIdleTimeout 精确控制。
            var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            ApplyHttpVersionMode(client, effectiveOption.HttpVersionMode);

            if (!string.IsNullOrWhiteSpace(effectiveOption.UserAgent))
            {
                if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd(effectiveOption.UserAgent))
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", effectiveOption.UserAgent);
                }
            }

            ApplyDefaultHeaders(client, effectiveOption);

            return client;
        }

        private static string? TryGetCipherSuiteDisplayName(SslStream sslStream)
        {
            try
            {
                TlsCipherSuite suite = sslStream.NegotiatedCipherSuite;
                if (suite != 0)
                {
                    return suite.ToString();
                }
            }
            catch
            {
                // Ignore TLS cipher suite inspection errors on unsupported platforms.
            }

            return null;
        }

        private static void ApplyHttpVersionMode(HttpClient client, HttpVersionMode mode)
        {
            switch (mode)
            {
                case HttpVersionMode.Http11:
                    client.DefaultRequestVersion = HttpVersion.Version11;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    break;
                case HttpVersionMode.Http3:
                    client.DefaultRequestVersion = HttpVersion.Version30;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    break;
                case HttpVersionMode.Http2:
                case HttpVersionMode.Auto:
                default:
                    client.DefaultRequestVersion = HttpVersion.Version20;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    break;
            }
        }

        private static void ApplyDefaultHeaders(HttpClient client, DownloadOption option)
        {
            if (option.CustomHeaders is { Count: > 0 })
            {
                foreach (var (rawKey, value) in option.CustomHeaders)
                {
                    if (string.IsNullOrWhiteSpace(rawKey) || string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    string key = rawKey.Trim();
                    if (string.Equals(key, "Range", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(key, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    client.DefaultRequestHeaders.Remove(key);
                    client.DefaultRequestHeaders.TryAddWithoutValidation(key, value);
                }
            }

            if (!string.IsNullOrWhiteSpace(option.Referer))
            {
                client.DefaultRequestHeaders.Remove("Referer");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", option.Referer);
            }

            if (!string.IsNullOrWhiteSpace(option.Cookie))
            {
                client.DefaultRequestHeaders.Remove("Cookie");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", option.Cookie);
            }

            if (!string.IsNullOrWhiteSpace(option.Authorization))
            {
                client.DefaultRequestHeaders.Remove("Authorization");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", option.Authorization);
            }
        }

        private static DownloadOption NormalizeOption(DownloadOption raw)
        {
            var defaults = new DownloadOption();
            long minChunkSize = raw.MinChunkSize > 0 ? raw.MinChunkSize : defaults.MinChunkSize;
            long maxChunkSize = raw.MaxChunkSize > 0 ? raw.MaxChunkSize : defaults.MaxChunkSize;
            if (maxChunkSize < minChunkSize)
            {
                maxChunkSize = minChunkSize;
            }

            TimeSpan readIdleTimeout = raw.ReadIdleTimeout > TimeSpan.Zero ? raw.ReadIdleTimeout : defaults.ReadIdleTimeout;
            TimeSpan rawChunkReadTimeout = raw.ChunkReadTimeout > TimeSpan.Zero ? raw.ChunkReadTimeout : defaults.ChunkReadTimeout;
            TimeSpan minChunkReadTimeout = TimeSpan.FromSeconds(2);
            TimeSpan maxChunkReadTimeout = readIdleTimeout > minChunkReadTimeout ? readIdleTimeout : minChunkReadTimeout;
            TimeSpan chunkReadTimeout = rawChunkReadTimeout < minChunkReadTimeout
                ? minChunkReadTimeout
                : (rawChunkReadTimeout > maxChunkReadTimeout ? maxChunkReadTimeout : rawChunkReadTimeout);

            return raw with
            {
                MaxDegreeOfParallelism = raw.MaxDegreeOfParallelism > 0 ? raw.MaxDegreeOfParallelism : defaults.MaxDegreeOfParallelism,
                HeaderTimeout = raw.HeaderTimeout > TimeSpan.Zero ? raw.HeaderTimeout : defaults.HeaderTimeout,
                ReadIdleTimeout = readIdleTimeout,
                ChunkReadTimeout = chunkReadTimeout,
                MinChunkSpeedBytesPerSecond = raw.MinChunkSpeedBytesPerSecond >= 0 ? raw.MinChunkSpeedBytesPerSecond : defaults.MinChunkSpeedBytesPerSecond,
                EnableHedgedRequests = raw.EnableHedgedRequests,
                HedgeTriggerDelay = raw.HedgeTriggerDelay > TimeSpan.Zero ? raw.HedgeTriggerDelay : defaults.HedgeTriggerDelay,
                MaxHedgedCopiesPerChunk = Math.Clamp(raw.MaxHedgedCopiesPerChunk, 1, 4),
                MaxConsecutiveRetries = raw.MaxConsecutiveRetries >= 0 ? raw.MaxConsecutiveRetries : defaults.MaxConsecutiveRetries,
                MaxRetryDelay = raw.MaxRetryDelay > TimeSpan.Zero ? raw.MaxRetryDelay : defaults.MaxRetryDelay,
                BufferSize = raw.BufferSize >= 4096 ? raw.BufferSize : defaults.BufferSize,
                MinStealChunkSize = raw.MinStealChunkSize > 0 ? raw.MinStealChunkSize : defaults.MinStealChunkSize,
                MaxWorkStealConcurrency = raw.MaxWorkStealConcurrency >= 0 ? raw.MaxWorkStealConcurrency : defaults.MaxWorkStealConcurrency,
                SpeedSmoothingAlpha = double.IsFinite(raw.SpeedSmoothingAlpha)
                    ? Math.Clamp(raw.SpeedSmoothingAlpha, 0.05, 1.0)
                    : defaults.SpeedSmoothingAlpha,
                ProgressReportIntervalMs = Math.Clamp(raw.ProgressReportIntervalMs, 100, 5000),
                CheckpointSaveIntervalSeconds = Math.Clamp(raw.CheckpointSaveIntervalSeconds, 1, 60),
                MaxAutomaticRedirections = Math.Clamp(raw.MaxAutomaticRedirections, 1, 30),
                MinChunkSize = minChunkSize,
                MaxChunkSize = maxChunkSize,
                EnableAdaptiveWorkers = raw.EnableAdaptiveWorkers,
                MaxAdaptiveWorkers = Math.Clamp(raw.MaxAdaptiveWorkers > 0 ? raw.MaxAdaptiveWorkers : defaults.MaxAdaptiveWorkers, 1, 256),
                SlowStartWorkerThreshold = Math.Clamp(raw.SlowStartWorkerThreshold > 0 ? raw.SlowStartWorkerThreshold : defaults.SlowStartWorkerThreshold, 1, 256),
                SlowStartInitialWorkers = Math.Clamp(raw.SlowStartInitialWorkers > 0 ? raw.SlowStartInitialWorkers : defaults.SlowStartInitialWorkers, 1, 64),
                EnableServerGeoLookup = raw.EnableServerGeoLookup,
                ServerGeoLookupTimeoutMs = Math.Clamp(raw.ServerGeoLookupTimeoutMs > 0 ? raw.ServerGeoLookupTimeoutMs : defaults.ServerGeoLookupTimeoutMs, 100, 10000)
            };
        }

        private static void ConfigureHandlerProxy(
            SocketsHttpHandler handler,
            DownloadOption option,
            ILogger logger,
            DownloadDiagnostics? diagnostics,
            out Action<string?, string?, double>? slowIpReporter)
        {
            string? lastGeoLookupKey = null;

            void TriggerBackgroundGeoLookup(string? targetHost, string? remoteIp, bool viaProxy)
            {
                if (diagnostics == null || !option.EnableServerGeoLookup)
                {
                    return;
                }

                string? lookupKey = viaProxy
                    ? (string.IsNullOrWhiteSpace(targetHost) ? null : $"proxy:{targetHost.Trim()}")
                    : remoteIp?.Trim();
                if (string.IsNullOrWhiteSpace(lookupKey))
                {
                    return;
                }

                if (ServerGeoLocator.TryGetCached(lookupKey, out string? cachedLoc))
                {
                    if (!string.IsNullOrWhiteSpace(cachedLoc))
                    {
                        diagnostics.ObserveServerLocation(cachedLoc);
                    }
                    return;
                }

                string? previous = Interlocked.Exchange(ref lastGeoLookupKey, lookupKey);
                if (string.Equals(previous, lookupKey, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                int timeoutMs = option.ServerGeoLookupTimeoutMs;
                _ = Task.Run(async () =>
                {
                    string? loc = await ServerGeoLocator.LookupHostAsync(targetHost, remoteIp, viaProxy, timeoutMs).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(loc))
                    {
                        diagnostics.ObserveServerLocation(loc);
                    }
                });
            }

            if (option.ProxyMode == ProxyMode.Direct)
            {
                handler.UseProxy = false;
                handler.Proxy = null;
                var directConnector = new DirectNetworkConnector(logger);
                slowIpReporter = directConnector.ReportSlowIp;
                handler.ConnectCallback = async (context, cancellationToken) =>
                {
                    long connectStart = Stopwatch.GetTimestamp();
                    Stream stream = await directConnector.ConnectAsync(context, cancellationToken).ConfigureAwait(false);
                    if (diagnostics != null)
                    {
                        diagnostics.ObserveConnectLatency(Stopwatch.GetElapsedTime(connectStart).TotalMilliseconds);
                        string? remoteIp = TryExtractRemoteIp(stream);
                        diagnostics.ObserveRemoteEndpoint(remoteIp, null, viaProxy: false);
                        TriggerBackgroundGeoLookup(context.DnsEndPoint.Host, remoteIp, viaProxy: false);
                    }
                    return stream;
                };
                logger.LogInformation(DirectNetworkConnector.DescribeDirectModeBehavior());
                return;
            }

            if (option.ProxyMode == ProxyMode.Custom || option.Proxy != null)
            {
                if (option.Proxy != null)
                {
                    handler.UseProxy = true;
                    handler.Proxy = option.Proxy;
                    logger.LogInformation("HTTP proxy mode: Custom proxy configured.");
                }
                else
                {
                    handler.UseProxy = false;
                    handler.Proxy = null;
                    logger.LogWarning("HTTP proxy mode was set to Custom, but no Proxy instance was provided; falling back to no proxy.");
                }
            }
            else
            {
                // ProxyMode.System: honor OS / environment proxy settings (e.g. Windows System Proxy / Clash).
                // ProxyMode.System：遵循操作系统或环境变量默认代理设置（如 Windows 系统代理 / Clash）。
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
                logger.LogInformation("HTTP proxy mode: System default proxy.");
            }

            var happyEyeballs = new HappyEyeballsConnector(logger);
            slowIpReporter = happyEyeballs.ReportSlowIp;
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                long connectStart = Stopwatch.GetTimestamp();
                Stream stream = await happyEyeballs.ConnectAsync(
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    cancellationToken).ConfigureAwait(false);

                if (diagnostics != null)
                {
                    double connectMs = Stopwatch.GetElapsedTime(connectStart).TotalMilliseconds;
                    string? remoteIp = TryExtractRemoteIp(stream);
                    Uri? requestUri = context.InitialRequestMessage?.RequestUri;
                    string? targetHost = requestUri?.Host ?? context.DnsEndPoint.Host;
                    bool viaProxy = IsUsingProxyForRequest(handler, requestUri);
                    if (!viaProxy &&
                        !string.IsNullOrWhiteSpace(remoteIp) &&
                        IPAddress.TryParse(remoteIp, out IPAddress? parsedRemote) &&
                        IPAddress.IsLoopback(parsedRemote) &&
                        !IsLoopbackHostName(targetHost))
                    {
                        viaProxy = true;
                    }

                    if (viaProxy)
                    {
                        // Local proxy TCP connect only measures loopback latency, not remote server RTT.
                        // 本地代理的 TCP 握手仅反映回环耗时，不能作为远端服务器 RTT，也不应将代理地址记为远端 IP。
                        diagnostics.ObserveNewConnection();
                        diagnostics.ObserveRemoteEndpoint(null, null, viaProxy: true);
                        TriggerBackgroundGeoLookup(targetHost, null, viaProxy: true);
                    }
                    else
                    {
                        diagnostics.ObserveConnectLatency(connectMs);
                        diagnostics.ObserveRemoteEndpoint(remoteIp, null, viaProxy: false);
                        TriggerBackgroundGeoLookup(context.DnsEndPoint.Host, remoteIp, viaProxy: false);
                    }
                }

                return stream;
            };
        }

        private static string? TryExtractRemoteIp(Stream stream)
        {
            try
            {
                if (stream is HappyEyeballsConnector.TrackedIpStream trackedStream)
                {
                    return trackedStream.RemoteIp.ToString();
                }

                if (stream is NetworkStream networkStream &&
                    networkStream.Socket.RemoteEndPoint is IPEndPoint ipEndPoint)
                {
                    return ipEndPoint.Address.ToString();
                }
            }
            catch
            {
                // Ignore socket endpoint inspection errors.
            }

            return null;
        }

        private static bool IsLoopbackHostName(string? host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            string trimmed = host.Trim().Trim('[', ']');
            return string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   (IPAddress.TryParse(trimmed, out IPAddress? ip) && IPAddress.IsLoopback(ip));
        }

        private static bool IsUsingProxyForRequest(SocketsHttpHandler handler, Uri? requestUri)
        {
            if (!handler.UseProxy || handler.Proxy == null || requestUri == null)
            {
                return false;
            }

            try
            {
                if (handler.Proxy.IsBypassed(requestUri))
                {
                    return false;
                }

                Uri? proxyUri = handler.Proxy.GetProxy(requestUri);
                return proxyUri != null &&
                       Uri.Compare(
                           proxyUri,
                           requestUri,
                           UriComponents.SchemeAndServer,
                           UriFormat.SafeUnescaped,
                           StringComparison.OrdinalIgnoreCase) != 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
