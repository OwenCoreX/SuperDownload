using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SuperDownload.Core.Requests
{
    /// <summary>
    /// Custom socket connector for <see cref="Models.ProxyMode.Direct"/> that bypasses both OS system proxies
    /// and Windows TUN virtual adapters (e.g. Clash / Mihomo / sing-box TUN + Fake-IP DNS) by binding sockets
    /// directly to the active physical NIC via IP_UNICAST_IF and resolving real IPs over the physical NIC when needed.
    /// 用于 <see cref="Models.ProxyMode.Direct"/> 模式的直连 Socket 连接器：
    /// 在 Windows 上通过 IP_UNICAST_IF 绑定物理网卡，并在检测到 Fake-IP（198.18.0.0/15）时通过物理网卡直连 DNS 解析真实 IP，
    /// 从而彻底绕过 Clash 系统代理与 TUN 虚拟网卡模式。
    /// </summary>
    internal sealed class DirectNetworkConnector
    {
        // Winsock IP_UNICAST_IF = 31 (forces outbound IPv4 traffic onto a specific interface index, bypassing TUN default routes).
        // Winsock IP_UNICAST_IF = 31（强制将 IPv4 出站流量绑定到指定物理网卡索引，绕过 TUN 默认路由）。
        private const int IpUnicastIfOption = 31;

        private static readonly IPAddress[] FallbackPublicDnsServers =
        [
            IPAddress.Parse("223.5.5.5"),
            IPAddress.Parse("119.29.29.29"),
            IPAddress.Parse("1.1.1.1"),
            IPAddress.Parse("8.8.8.8")
        ];

        private static readonly string[] VirtualAdapterSubstrings =
        [
            "wintun", "clash", "mihomo", "sing-box", "singbox", "tap-windows",
            "wireguard", "tailscale", "zerotier", "vethernet", "hyper-v",
            "vmware", "virtualbox", "openvpn", "nordlynx", "cloudflare",
            "nekoray", "v2ray", "npcap", "loopback", "pseudo", "teredo", "isatap"
        ];

        private sealed record PhysicalNicInfo(
            string Name,
            int InterfaceIndex,
            IPAddress LocalIPv4,
            IPAddress[] DnsServers);

        private sealed record CachedDnsEntry(IPAddress[] Addresses, DateTimeOffset ExpiresAtUtc);

        private readonly ILogger _logger;
        private readonly HappyEyeballsConnector _happyEyeballs;
        private readonly ConcurrentDictionary<string, CachedDnsEntry> _directDnsCache = new(StringComparer.OrdinalIgnoreCase);

        public DirectNetworkConnector(ILogger logger)
        {
            _logger = logger;
            _happyEyeballs = new HappyEyeballsConnector(logger);
        }

        public void ReportSlowIp(string? host, string? ipText, double observedBps = 0)
        {
            _happyEyeballs.ReportSlowIp(host, ipText, observedBps);
        }

        /// <summary>
        /// Resolves a real public IPv4 address for <paramref name="host"/> directly via the physical NIC's DNS,
        /// bypassing Clash/TUN Fake-IP DNS hijacking when needed for GeoIP lookup under proxy mode.
        /// 通过物理网卡直连 DNS 解析目标域名的真实公网 IPv4（用于在代理/Fake-IP 模式下准确查询目标服务器归属地）。
        /// </summary>
        internal static async Task<IPAddress?> TryResolvePublicIpOverPhysicalNicAsync(
            string host,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(host) || !OperatingSystem.IsWindows())
            {
                return null;
            }

            PhysicalNicInfo? nic = FindPhysicalInterface();
            if (nic == null)
            {
                return null;
            }

            IPAddress[] ips = await QueryDnsARecordsOverPhysicalNicAsync(host.Trim(), nic, cancellationToken).ConfigureAwait(false);
            return ips.FirstOrDefault(ip => !IsFakeIp(ip) && !IPAddress.IsLoopback(ip) && !IsLinkLocalIPv4(ip));
        }

        public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            string host = context.DnsEndPoint.Host;
            int port = context.DnsEndPoint.Port;

            // Loopback / local addresses should connect directly without physical gateway binding.
            // 回环地址直接正常连接，无需绑定物理外网网卡。
            if (IsLoopbackHost(host))
            {
                return await ConnectStandardAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            PhysicalNicInfo? physicalNic = OperatingSystem.IsWindows() ? FindPhysicalInterface() : null;
            if (physicalNic == null)
            {
                return await _happyEyeballs.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            IPAddress[] targets = await ResolveDirectIPv4Async(host, physicalNic, cancellationToken).ConfigureAwait(false);
            IPAddress[] realTargets = targets.Where(ip => !IsFakeIp(ip)).ToArray();
            if (realTargets.Length == 0)
            {
                return await _happyEyeballs.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            return await _happyEyeballs.RaceTargetsAsync(
                host,
                realTargets,
                port,
                socket => BindSocketToPhysicalNic(socket, physicalNic),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task<IPAddress[]> ResolveDirectIPv4Async(
            string host,
            PhysicalNicInfo nic,
            CancellationToken cancellationToken)
        {
            if (IPAddress.TryParse(host, out IPAddress? literalIp))
            {
                if (literalIp.AddressFamily == AddressFamily.InterNetwork && !IsFakeIp(literalIp))
                {
                    return [literalIp];
                }

                return [];
            }

            if (_directDnsCache.TryGetValue(host, out CachedDnsEntry? cached) &&
                cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                return cached.Addresses;
            }

            // First try system DNS; if it returns real non-Fake-IP IPv4 addresses, use them directly.
            // 先尝试系统 DNS；若返回真实非 Fake-IP 的 IPv4 地址则直接使用。
            IPAddress[] systemIps = [];
            try
            {
                IPAddress[] all = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
                systemIps = all
                    .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IsFakeIp(ip))
                    .ToArray();
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "System DNS lookup failed for {Host}; falling back to physical NIC direct DNS.", host);
            }

            if (systemIps.Length > 0)
            {
                CacheAddresses(host, systemIps);
                return systemIps;
            }

            // Fake-IP (198.18.0.0/15) or TUN DNS hijack detected: query DNS directly via the physical NIC.
            // 检测到 Fake-IP（198.18.0.0/15）或 TUN DNS 劫持：通过物理网卡直连发送 UDP DNS A 记录查询。
            _logger.LogInformation(
                "Direct mode detected Fake-IP / TUN DNS for {Host}; resolving directly via physical NIC '{NicName}'.",
                host,
                nic.Name);

            IPAddress[] directIps = await QueryDnsARecordsOverPhysicalNicAsync(host, nic, cancellationToken).ConfigureAwait(false);
            if (directIps.Length > 0)
            {
                CacheAddresses(host, directIps);
            }

            return directIps;
        }

        private void CacheAddresses(string host, IPAddress[] addresses)
        {
            _directDnsCache[host] = new CachedDnsEntry(addresses, DateTimeOffset.UtcNow.AddSeconds(60));
        }

        private static async Task<Stream> ConnectStandardAsync(string host, int port, CancellationToken cancellationToken)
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

        private static void BindSocketToPhysicalNic(Socket socket, PhysicalNicInfo nic)
        {
            if (OperatingSystem.IsWindows())
            {
                // IP_UNICAST_IF expects the interface index in network byte order (big-endian).
                // Winsock 规范要求 IP_UNICAST_IF 传入大端序（网络字节序）的网卡索引。
                int networkOrderIndex = IPAddress.HostToNetworkOrder(nic.InterfaceIndex);
                socket.SetSocketOption(
                    SocketOptionLevel.IP,
                    (SocketOptionName)IpUnicastIfOption,
                    BitConverter.GetBytes(networkOrderIndex));
            }

            socket.Bind(new IPEndPoint(nic.LocalIPv4, 0));
        }

        private static PhysicalNicInfo? FindPhysicalInterface()
        {
            PhysicalNicInfo? best = null;
            int bestScore = int.MaxValue;

            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                if (IsVirtualOrTunAdapter(nic.Name, nic.Description))
                {
                    continue;
                }

                IPInterfaceProperties ipProps;
                IPv4InterfaceProperties? ipv4Props;
                try
                {
                    ipProps = nic.GetIPProperties();
                    ipv4Props = ipProps.GetIPv4Properties();
                }
                catch
                {
                    continue;
                }

                if (ipv4Props == null)
                {
                    continue;
                }

                bool hasIPv4Gateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address) &&
                    !IsFakeIp(g.Address));
                if (!hasIPv4Gateway)
                {
                    continue;
                }

                IPAddress? localIpv4 = ipProps.UnicastAddresses
                    .Select(u => u.Address)
                    .FirstOrDefault(ip =>
                        ip.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ip) &&
                        !IsLinkLocalIPv4(ip) &&
                        !IsFakeIp(ip));

                if (localIpv4 == null)
                {
                    continue;
                }

                IPAddress[] nicDns = ipProps.DnsAddresses
                    .Where(ip =>
                        ip.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ip) &&
                        !IPAddress.Any.Equals(ip) &&
                        !IsFakeIp(ip))
                    .ToArray();

                // Prefer Ethernet over Wi-Fi over other physical types.
                int typeRank = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => 0,
                    NetworkInterfaceType.Wireless80211 => 10,
                    _ => 20
                };

                int score = typeRank * 1000 + ipv4Props.Index;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = new PhysicalNicInfo(nic.Name, ipv4Props.Index, localIpv4, nicDns);
                }
            }

            return best;
        }

        private static bool IsVirtualOrTunAdapter(string name, string description)
        {
            string combined = $"{name} {description}".ToLowerInvariant();
            foreach (string keyword in VirtualAdapterSubstrings)
            {
                if (combined.Contains(keyword, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            string trimmedName = name.Trim();
            if (trimmedName.Equals("Meta", StringComparison.OrdinalIgnoreCase) ||
                trimmedName.Equals("TUN", StringComparison.OrdinalIgnoreCase) ||
                trimmedName.StartsWith("utun", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool IsLoopbackHost(string host)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host, out IPAddress? ip) && IPAddress.IsLoopback(ip);
        }

        internal static bool IsFakeIp(IPAddress ip)
        {
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                Span<byte> bytes = stackalloc byte[4];
                if (ip.TryWriteBytes(bytes, out _))
                {
                    // RFC 2544 benchmark range 198.18.0.0/15 used by Clash / Mihomo / sing-box Fake-IP.
                    // Clash / Mihomo / sing-box Fake-IP 使用的 198.18.0.0/15 网段。
                    return bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19);
                }
            }

            return false;
        }

        private static bool IsLinkLocalIPv4(IPAddress ip)
        {
            Span<byte> bytes = stackalloc byte[4];
            return ip.TryWriteBytes(bytes, out _) && bytes[0] == 169 && bytes[1] == 254;
        }

        private static async Task<IPAddress[]> QueryDnsARecordsOverPhysicalNicAsync(
            string host,
            PhysicalNicInfo nic,
            CancellationToken cancellationToken)
        {
            IEnumerable<IPAddress> dnsServers = nic.DnsServers.Concat(FallbackPublicDnsServers).Distinct();

            foreach (IPAddress dnsServer in dnsServers)
            {
                try
                {
                    IPAddress[] result = await QuerySingleDnsServerAsync(host, dnsServer, nic, cancellationToken).ConfigureAwait(false);
                    if (result.Length > 0)
                    {
                        return result;
                    }
                }
                catch when (!cancellationToken.IsCancellationRequested)
                {
                    // Try next DNS server.
                }
            }

            return [];
        }

        private static async Task<IPAddress[]> QuerySingleDnsServerAsync(
            string host,
            IPAddress dnsServer,
            PhysicalNicInfo nic,
            CancellationToken cancellationToken)
        {
            ushort txId = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            byte[] query = BuildDnsAQueryPacket(host, txId);
            byte[] responseBuffer = new byte[512];

            using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            BindSocketToPhysicalNic(udp, nic);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2.5));

            var endpoint = new IPEndPoint(dnsServer, 53);
            await udp.SendToAsync(query, SocketFlags.None, endpoint, timeoutCts.Token).ConfigureAwait(false);

            SocketReceiveFromResult received = await udp.ReceiveFromAsync(
                responseBuffer,
                SocketFlags.None,
                new IPEndPoint(IPAddress.Any, 0),
                timeoutCts.Token).ConfigureAwait(false);

            return ParseDnsAResponse(responseBuffer.AsSpan(0, received.ReceivedBytes), txId);
        }

        private static byte[] BuildDnsAQueryPacket(string host, ushort txId)
        {
            string[] labels = host.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
            int qnameLen = labels.Sum(l => 1 + Encoding.ASCII.GetByteCount(l)) + 1;
            byte[] packet = new byte[12 + qnameLen + 4];

            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), txId);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), 0x0100); // Standard query, RD=1
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4, 2), 1);      // QDCOUNT=1

            int pos = 12;
            foreach (string label in labels)
            {
                byte[] labelBytes = Encoding.ASCII.GetBytes(label);
                packet[pos++] = (byte)labelBytes.Length;
                labelBytes.CopyTo(packet, pos);
                pos += labelBytes.Length;
            }

            packet[pos++] = 0; // Root label
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(pos, 2), 1);     // QTYPE=A
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(pos + 2, 2), 1); // QCLASS=IN
            return packet;
        }

        private static IPAddress[] ParseDnsAResponse(ReadOnlySpan<byte> data, ushort expectedTxId)
        {
            if (data.Length < 12)
            {
                return [];
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0, 2)) != expectedTxId)
            {
                return [];
            }

            ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(4, 2));
            ushort anCount = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(6, 2));
            if (anCount == 0)
            {
                return [];
            }

            int pos = 12;

            // Skip question section.
            for (int i = 0; i < qdCount; i++)
            {
                pos = SkipDnsName(data, pos);
                if (pos < 0 || pos + 4 > data.Length)
                {
                    return [];
                }

                pos += 4; // QTYPE + QCLASS
            }

            var ips = new List<IPAddress>(anCount);
            for (int i = 0; i < anCount; i++)
            {
                pos = SkipDnsName(data, pos);
                if (pos < 0 || pos + 10 > data.Length)
                {
                    break;
                }

                ushort rrType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
                ushort rrClass = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 2, 2));
                ushort rdLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 8, 2));
                pos += 10;

                if (pos + rdLength > data.Length)
                {
                    break;
                }

                if (rrType == 1 && rrClass == 1 && rdLength == 4)
                {
                    var ip = new IPAddress(data.Slice(pos, 4));
                    if (!IsFakeIp(ip))
                    {
                        ips.Add(ip);
                    }
                }

                pos += rdLength;
            }

            return ips.ToArray();
        }

        private static int SkipDnsName(ReadOnlySpan<byte> data, int pos)
        {
            while (pos < data.Length)
            {
                byte len = data[pos];
                if (len == 0)
                {
                    return pos + 1;
                }

                // Compression pointer (top two bits = 11).
                if ((len & 0xC0) == 0xC0)
                {
                    return pos + 2 <= data.Length ? pos + 2 : -1;
                }

                pos += 1 + len;
            }

            return -1;
        }
    }
}
