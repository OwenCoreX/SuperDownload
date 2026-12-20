using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SuperDownload.Core.Requests;

namespace SuperDownload.Core.Helpers
{
    /// <summary>
    /// Lightweight, non-blocking asynchronous GeoIP resolver for remote download server IPs and hostnames.
    /// Formats physical locations as <c>({City}, {Region}, {Country})</c> (e.g. <c>(London, England, United Kingdom)</c>),
    /// pierces Clash/TUN/Fake-IP proxies by racing remote hostname resolution (<c>ip-api.com</c>), DoH, and physical-NIC DNS,
    /// caches results in memory, and enforces strict millisecond timeouts so downloads and UI rendering are never blocked.
    /// 轻量异步下载服务器物理地址探测服务（GeoIP）：
    /// 统一输出 "({City}, {Region}, {Country})" 格式（例如 "(London, England, United Kingdom)"），
    /// 在代理/Fake-IP/TUN 模式下并发竞速远端域名直解（ip-api.com）、DoH 与物理网卡直连 DNS，
    /// 失败或超时返回 null 由 UI 兜底显示 "未知(Unknown)"，绝不阻塞下载或界面渲染。
    /// </summary>
    public static class ServerGeoLocator
    {
        public const string LocalProxyLabel = "Local Proxy";

        private static readonly ConcurrentDictionary<string, string?> GeoCache = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(3),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private static readonly HttpClient DirectNoProxyHttpClient = new(new SocketsHttpHandler
        {
            UseProxy = false,
            Proxy = null,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(3),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>
        /// Looks up the cached physical location for <paramref name="cacheKey"/> without making any network request.
        /// 仅从内存缓存查询指定键的物理位置，不发起网络请求。
        /// </summary>
        public static bool TryGetCached(string? cacheKey, out string? location)
        {
            location = null;
            if (string.IsNullOrWhiteSpace(cacheKey))
            {
                return false;
            }

            return GeoCache.TryGetValue(cacheKey.Trim(), out location);
        }

        /// <summary>
        /// Resolves the physical location of the download server for both Direct and Proxy modes.
        /// Always formats resolved results in parentheses, e.g. <c>(London, England, United Kingdom)</c>.
        /// Returns <c>null</c> only when all lookup paths fail or time out.
        /// 支持直连与代理双模式的服务器物理位置解析，成功时统一输出带括号格式 "(City, Region, Country)"，
        /// 全部通道失败或超时时返回 null（交由 UI 显示 Unknown 兜底）。
        /// </summary>
        public static async Task<string?> LookupHostAsync(
            string? host,
            string? observedRemoteIp,
            bool viaProxy,
            int timeoutMs = 1500,
            CancellationToken cancellationToken = default)
        {
            if (!viaProxy && !string.IsNullOrWhiteSpace(observedRemoteIp))
            {
                string? byIp = await LookupAsync(observedRemoteIp, viaProxy: false, timeoutMs, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(byIp))
                {
                    return EnsureParentheses(byIp);
                }
            }

            if (string.IsNullOrWhiteSpace(host))
            {
                return null;
            }

            string trimmedHost = host.Trim();
            string cacheKey = viaProxy ? $"proxy:{trimmedHost}" : $"host:{trimmedHost}";
            if (GeoCache.TryGetValue(cacheKey, out string? cachedHostLocation) && !string.IsNullOrWhiteSpace(cachedHostLocation))
            {
                return EnsureParentheses(cachedHostLocation);
            }

            int clampedTimeoutMs = Math.Clamp(timeoutMs > 0 ? timeoutMs : 1500, 300, 10000);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(clampedTimeoutMs));

            // Race ALL paths in parallel: System Proxy (Clash) and Direct (No-Proxy) simultaneously,
            // plus local/physical-NIC/DoH DNS -> ipwho.is. First valid result wins immediately.
            var raceTasks = new List<Task<string?>>(4)
            {
                TryQueryIpApiAsync(SharedHttpClient, trimmedHost, timeoutCts.Token),
                TryQueryIpApiAsync(DirectNoProxyHttpClient, trimmedHost, timeoutCts.Token),
                ResolveViaDnsThenGeoAsync(trimmedHost, timeoutCts.Token)
            };

            string? resolved = await FirstNonEmptyResultAsync(raceTasks, timeoutCts).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(resolved) ||
                string.Equals(resolved, LocalProxyLabel, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string formatted = EnsureParentheses(resolved);
            GeoCache[cacheKey] = formatted;
            return formatted;
        }

        /// <summary>
        /// Asynchronously resolves the physical location of a remote server IP string within <paramref name="timeoutMs"/> milliseconds.
        /// 在指定毫秒超时内异步查询远端服务器 IP 的物理地理位置。
        /// </summary>
        public static Task<string?> LookupAsync(
            string? ipText,
            bool viaProxy,
            int timeoutMs = 1500,
            CancellationToken cancellationToken = default)
        {
            if (viaProxy)
            {
                return Task.FromResult<string?>(null);
            }

            if (string.IsNullOrWhiteSpace(ipText) || !IPAddress.TryParse(ipText.Trim(), out IPAddress? parsed))
            {
                return Task.FromResult<string?>(null);
            }

            return LookupAsync(parsed, viaProxy: false, timeoutMs, cancellationToken);
        }

        /// <summary>
        /// Asynchronously resolves the physical location of <paramref name="ip"/> within <paramref name="timeoutMs"/> milliseconds.
        /// 在指定毫秒超时内异步查询指定 <see cref="IPAddress"/> 的物理地理位置。
        /// </summary>
        public static async Task<string?> LookupAsync(
            IPAddress? ip,
            bool viaProxy,
            int timeoutMs = 1500,
            CancellationToken cancellationToken = default)
        {
            if (viaProxy || ip == null || IsLoopbackOrLocalAddress(ip))
            {
                return null;
            }

            string ipKey = ip.ToString();
            if (GeoCache.TryGetValue(ipKey, out string? cached) && !string.IsNullOrWhiteSpace(cached))
            {
                return EnsureParentheses(cached);
            }

            int clampedTimeoutMs = Math.Clamp(timeoutMs > 0 ? timeoutMs : 1500, 300, 10000);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(clampedTimeoutMs));

            // Race ipwho.is and ip-api.com across BOTH System Proxy and Direct paths in parallel.
            var raceTasks = new List<Task<string?>>(4)
            {
                TryQueryIpWhoIsAsync(SharedHttpClient, ipKey, timeoutCts.Token),
                TryQueryIpWhoIsAsync(DirectNoProxyHttpClient, ipKey, timeoutCts.Token),
                TryQueryIpApiAsync(SharedHttpClient, ipKey, timeoutCts.Token),
                TryQueryIpApiAsync(DirectNoProxyHttpClient, ipKey, timeoutCts.Token)
            };

            string? resolved = await FirstNonEmptyResultAsync(raceTasks, timeoutCts).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                return null;
            }

            string formatted = EnsureParentheses(resolved);
            GeoCache[ipKey] = formatted;
            return formatted;
        }

        private static async Task<string?> ResolveViaDnsThenGeoAsync(string host, CancellationToken cancellationToken)
        {
            IPAddress? realPublicIp = await TryResolveRealTargetIpAsync(host, cancellationToken).ConfigureAwait(false);
            if (realPublicIp == null || cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            string ipKey = realPublicIp.ToString();
            if (GeoCache.TryGetValue(ipKey, out string? cached) && !string.IsNullOrWhiteSpace(cached))
            {
                return cached;
            }

            using var localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var raceTasks = new List<Task<string?>>(4)
            {
                TryQueryIpWhoIsAsync(SharedHttpClient, ipKey, localCts.Token),
                TryQueryIpWhoIsAsync(DirectNoProxyHttpClient, ipKey, localCts.Token),
                TryQueryIpApiAsync(SharedHttpClient, ipKey, localCts.Token),
                TryQueryIpApiAsync(DirectNoProxyHttpClient, ipKey, localCts.Token)
            };

            string? loc = await FirstNonEmptyResultAsync(raceTasks, localCts).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(loc))
            {
                GeoCache[ipKey] = EnsureParentheses(loc);
            }

            return loc;
        }

        private static async Task<IPAddress?> TryResolveRealTargetIpAsync(string host, CancellationToken cancellationToken)
        {
            if (IPAddress.TryParse(host, out IPAddress? literalIp))
            {
                return IsLoopbackOrLocalAddress(literalIp) ? null : literalIp;
            }

            // 1. System DNS (fast path when not hijacked by Clash Fake-IP).
            try
            {
                IPAddress[] resolved = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
                IPAddress? publicV4 = resolved.FirstOrDefault(ip =>
                    ip.AddressFamily == AddressFamily.InterNetwork && !IsLoopbackOrLocalAddress(ip));
                if (publicV4 != null)
                {
                    return publicV4;
                }

                IPAddress? publicV6 = resolved.FirstOrDefault(ip =>
                    ip.AddressFamily == AddressFamily.InterNetworkV6 && !IsLoopbackOrLocalAddress(ip));
                if (publicV6 != null)
                {
                    return publicV6;
                }
            }
            catch
            {
                // Fall through to physical-NIC / DoH resolution.
            }

            // 2. Physical NIC UDP DNS (bypasses Clash TUN Fake-IP).
            try
            {
                IPAddress? nicIp = await DirectNetworkConnector.TryResolvePublicIpOverPhysicalNicAsync(host, cancellationToken).ConfigureAwait(false);
                if (nicIp != null && !IsLoopbackOrLocalAddress(nicIp))
                {
                    return nicIp;
                }
            }
            catch
            {
                // Fall through to DoH.
            }

            // 3. DNS-over-HTTPS (works even when UDP 53 is blocked or hijacked).
            return await TryResolveViaDoHAsync(host, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<IPAddress?> TryResolveViaDoHAsync(string host, CancellationToken cancellationToken)
        {
            string encoded = Uri.EscapeDataString(host);
            using var dohCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var tasks = new List<Task<IPAddress?>>(2)
            {
                QuerySingleDoHAsync(DirectNoProxyHttpClient, $"https://dns.alidns.com/resolve?name={encoded}&type=A", dohCts.Token),
                QuerySingleDoHAsync(SharedHttpClient, $"https://cloudflare-dns.com/dns-query?name={encoded}&type=A", dohCts.Token)
            };

            while (tasks.Count > 0)
            {
                Task<IPAddress?> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(finished);
                if (finished.IsCompletedSuccessfully && finished.Result != null)
                {
                    try
                    {
                        await dohCts.CancelAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore cancellation race.
                    }

                    return finished.Result;
                }
            }

            return null;
        }

        private static async Task<IPAddress?> QuerySingleDoHAsync(HttpClient client, string endpoint, CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
                request.Headers.TryAddWithoutValidation("User-Agent", "SuperDownload/1.0");

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (doc.RootElement.TryGetProperty("Answer", out JsonElement answers) &&
                    answers.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement ans in answers.EnumerateArray())
                    {
                        if (ans.TryGetProperty("type", out JsonElement typeProp) &&
                            typeProp.ValueKind == JsonValueKind.Number &&
                            typeProp.GetInt32() == 1 &&
                            ans.TryGetProperty("data", out JsonElement dataProp) &&
                            dataProp.ValueKind == JsonValueKind.String &&
                            IPAddress.TryParse(dataProp.GetString(), out IPAddress? parsedIp) &&
                            !IsLoopbackOrLocalAddress(parsedIp))
                        {
                            return parsedIp;
                        }
                    }
                }
            }
            catch
            {
                // Ignore individual DoH failure.
            }

            return null;
        }

        private static async Task<string?> FirstNonEmptyResultAsync(List<Task<string?>> tasks, CancellationTokenSource cancelOthersCts)
        {
            while (tasks.Count > 0)
            {
                Task<string?> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(finished);

                if (finished.IsCompletedSuccessfully)
                {
                    string? result = finished.Result;
                    if (!string.IsNullOrWhiteSpace(result))
                    {
                        try
                        {
                            await cancelOthersCts.CancelAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore cancellation race.
                        }

                        return result;
                    }
                }
            }

            return null;
        }

        private static async Task<string?> TryQueryIpWhoIsAsync(HttpClient client, string ipKey, CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://ipwho.is/{Uri.EscapeDataString(ipKey)}");
                request.Headers.TryAddWithoutValidation("User-Agent", "SuperDownload/1.0");
                request.Headers.TryAddWithoutValidation("Accept", "application/json");

                using var response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("success", out JsonElement successProp) &&
                    successProp.ValueKind == JsonValueKind.False)
                {
                    return null;
                }

                string? city = TryReadString(root, "city");
                string? region = TryReadString(root, "region");
                string? country = TryReadString(root, "country");
                return FormatLocation(city, region, country);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string?> TryQueryIpApiAsync(HttpClient client, string targetHostOrIp, CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"http://ip-api.com/json/{Uri.EscapeDataString(targetHostOrIp)}?fields=status,country,regionName,city");
                request.Headers.TryAddWithoutValidation("User-Agent", "SuperDownload/1.0");
                request.Headers.TryAddWithoutValidation("Accept", "application/json");

                using var response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                JsonElement root = doc.RootElement;

                string? status = TryReadString(root, "status");
                if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                string? city = TryReadString(root, "city");
                string? region = TryReadString(root, "regionName");
                string? country = TryReadString(root, "country");
                return FormatLocation(city, region, country);
            }
            catch
            {
                return null;
            }
        }

        internal static string EnsureParentheses(string location)
        {
            string trimmed = location.Trim();
            if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
            {
                return trimmed;
            }

            return $"({trimmed})";
        }

        internal static string? FormatLocation(string? city, string? region, string? country)
        {
            var parts = new List<string>(3);
            AppendUniquePart(parts, StripCityPrefix(city));
            AppendUniquePart(parts, region);
            AppendUniquePart(parts, country);
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        private static string? StripCityPrefix(string? city)
        {
            if (string.IsNullOrWhiteSpace(city))
            {
                return null;
            }

            string trimmed = city.Trim();
            if (trimmed.StartsWith("City of ", StringComparison.OrdinalIgnoreCase))
            {
                string stripped = trimmed["City of ".Length..].Trim();
                if (stripped.Length > 0)
                {
                    return stripped;
                }
            }

            return trimmed;
        }

        private static void AppendUniquePart(List<string> parts, string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            string trimmed = raw.Trim();
            for (int i = 0; i < parts.Count; i++)
            {
                if (string.Equals(parts[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            parts.Add(trimmed);
        }

        private static string? TryReadString(JsonElement root, string propertyName)
        {
            if (root.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }

            return null;
        }

        private static bool IsLoopbackOrLocalAddress(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                Span<byte> b = stackalloc byte[4];
                if (ip.TryWriteBytes(b, out _))
                {
                    if (b[0] == 10 || b[0] == 127) return true;
                    if (b[0] == 172 && b[1] is >= 16 and <= 31) return true;
                    if (b[0] == 192 && b[1] == 168) return true;
                    if (b[0] == 169 && b[1] == 254) return true;
                    if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return true; // Clash/TUN Fake-IP
                }
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                {
                    return true;
                }

                Span<byte> b = stackalloc byte[16];
                if (ip.TryWriteBytes(b, out _) && (b[0] & 0xFE) == 0xFC) // Unique local fc00::/7
                {
                    return true;
                }
            }

            return false;
        }
    }
}
