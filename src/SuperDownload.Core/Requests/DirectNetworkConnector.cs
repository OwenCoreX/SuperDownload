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
    /// and TUN virtual adapters (e.g. Clash / Mihomo / sing-box TUN + Fake-IP DNS) on Windows (via Winsock
    /// <c>IP_UNICAST_IF</c>) and macOS (via Darwin <c>IP_BOUND_IF</c>) by binding sockets directly to the active
    /// physical NIC and resolving real IPs over the physical NIC when needed. On Linux, <c>SO_BINDTODEVICE</c>
    /// requires <c>root</c> privileges (<c>CAP_NET_RAW</c>) and is not implemented, so <see cref="Models.ProxyMode.Direct"/>
    /// disables the system proxy and silently falls back to a standard connection.
    /// 用于 <see cref="Models.ProxyMode.Direct"/> 模式的直连 Socket 连接器：
    /// 在 Windows 上通过 Winsock <c>IP_UNICAST_IF</c>、在 macOS 上通过 Darwin <c>IP_BOUND_IF</c> 绑定物理网卡，
    /// 并在检测到 Fake-IP（198.18.0.0/15）时通过物理网卡直连 DNS 解析真实 IP，从而绕过 Clash 系统代理与 TUN 虚拟网卡；
    /// 在 Linux 上由于 <c>SO_BINDTODEVICE</c> 需要 <c>root</c> 权限，暂不实现，将禁用系统代理并静默降级为普通连接。
    /// </summary>
    internal sealed class DirectNetworkConnector
    {
        // Winsock IP_UNICAST_IF = 31 (forces outbound IPv4 traffic onto a specific interface index, bypassing TUN default routes).
        // Winsock IP_UNICAST_IF = 31（强制将 IPv4 出站流量绑定到指定物理网卡索引，绕过 TUN 默认路由）。
        internal const int WindowsIpUnicastIfOption = 31;

        // Darwin/macOS IPPROTO_IP = 0, IP_BOUND_IF = 25 (binds an IPv4 socket to a specific interface index in host byte order).
        // macOS/Darwin IPPROTO_IP = 0, IP_BOUND_IF = 25（将 IPv4 套接字绑定到指定物理网卡索引，需使用主机字节序）。
        internal const int MacOsIpProtoIp = 0;
        internal const int MacOsIpBoundIfOption = 25;

        internal enum PhysicalBindingPlatform
        {
            Unsupported = 0,
            WindowsIpUnicastIf = 1,
            MacOsIpBoundIf = 2
        }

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

        private static readonly string[] VirtualAdapterNamePrefixes =
        [
            "utun", "tun", "tap", "ipsec", "awdl", "llw",
            "anpi", "gif", "stf", "bridge", "vmnet", "vnic", "feth"
        ];

        internal sealed record PhysicalNicCandidate(
            string Name,
            string Description,
            OperationalStatus OperationalStatus,
            NetworkInterfaceType NetworkInterfaceType,
            int InterfaceIndex,
            IPAddress[] UnicastIPv4Addresses,
            IPAddress[] GatewayIPv4Addresses,
            IPAddress[] DnsIPv4Addresses);

        internal sealed record PhysicalNicInfo(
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

        internal static PhysicalBindingPlatform GetBindingPlatform(bool isWindows, bool isMacOs)
        {
            if (isWindows)
            {
                return PhysicalBindingPlatform.WindowsIpUnicastIf;
            }

            if (isMacOs)
            {
                return PhysicalBindingPlatform.MacOsIpBoundIf;
            }

            return PhysicalBindingPlatform.Unsupported;
        }

        internal static PhysicalBindingPlatform CurrentBindingPlatform =>
            GetBindingPlatform(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());

        internal static bool IsPhysicalBindingSupported() =>
            CurrentBindingPlatform != PhysicalBindingPlatform.Unsupported;

        internal static string DescribeDirectModeBehavior()
        {
            return CurrentBindingPlatform switch
            {
                PhysicalBindingPlatform.WindowsIpUnicastIf =>
                    "HTTP proxy mode: Direct (system proxy disabled; Windows IP_UNICAST_IF physical NIC / TUN bypass enabled).",
                PhysicalBindingPlatform.MacOsIpBoundIf =>
                    "HTTP proxy mode: Direct (system proxy disabled; macOS IP_BOUND_IF physical NIC / TUN bypass enabled).",
                _ when OperatingSystem.IsLinux() =>
                    "HTTP proxy mode: Direct (system proxy disabled; Linux SO_BINDTODEVICE requires root privileges and is not implemented, falling back to standard connection).",
                _ =>
                    "HTTP proxy mode: Direct (system proxy disabled; physical NIC binding unavailable on this OS, falling back to standard connection)."
            };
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
            if (string.IsNullOrWhiteSpace(host) || !IsPhysicalBindingSupported())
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

        public ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            return ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
        }

        internal async ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken cancellationToken)
        {

            // Loopback / local addresses should connect directly without physical gateway binding.
            // 回环地址直接正常连接，无需绑定物理外网网卡。
            if (IsLoopbackHost(host))
            {
                return await ConnectStandardAsync(host, port, cancellationToken).ConfigureAwait(false);
            }

            PhysicalNicInfo? physicalNic = IsPhysicalBindingSupported() ? FindPhysicalInterface() : null;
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

        internal static int WriteInterfaceIndexOptionBytes(
            int interfaceIndex,
            PhysicalBindingPlatform platform,
            Span<byte> destination)
        {
            if (destination.Length < sizeof(int))
            {
                throw new ArgumentException("Destination span must be at least 4 bytes.", nameof(destination));
            }

            switch (platform)
            {
                case PhysicalBindingPlatform.WindowsIpUnicastIf:
                    // Winsock IP_UNICAST_IF expects the interface index in network byte order (big-endian).
                    // Winsock 规范要求 IP_UNICAST_IF 传入大端序（网络字节序）的网卡索引。
                    BinaryPrimitives.WriteInt32BigEndian(destination, interfaceIndex);
                    return sizeof(int);

                case PhysicalBindingPlatform.MacOsIpBoundIf:
                    // Darwin IP_BOUND_IF expects a native host-byte-order int interface index.
                    // macOS Darwin IP_BOUND_IF 要求传入主机字节序（host byte order）的网卡索引。
                    BitConverter.TryWriteBytes(destination, interfaceIndex);
                    return sizeof(int);

                default:
                    return 0;
            }
        }

        private static void BindSocketToPhysicalNic(Socket socket, PhysicalNicInfo nic)
        {
            Span<byte> optionBytes = stackalloc byte[sizeof(int)];
            PhysicalBindingPlatform platform = CurrentBindingPlatform;
            int written = WriteInterfaceIndexOptionBytes(nic.InterfaceIndex, platform, optionBytes);
            if (written > 0)
            {
                if (platform == PhysicalBindingPlatform.WindowsIpUnicastIf)
                {
                    socket.SetSocketOption(
                        SocketOptionLevel.IP,
                        (SocketOptionName)WindowsIpUnicastIfOption,
                        optionBytes[..written].ToArray());
                }
                else if (platform == PhysicalBindingPlatform.MacOsIpBoundIf)
                {
                    socket.SetRawSocketOption(MacOsIpProtoIp, MacOsIpBoundIfOption, optionBytes[..written]);
                }
            }

            socket.Bind(new IPEndPoint(nic.LocalIPv4, 0));
        }

        private static PhysicalNicInfo? FindPhysicalInterface()
        {
            var candidates = new List<PhysicalNicCandidate>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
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

                if (ipv4Props == null || ipv4Props.Index <= 0)
                {
                    continue;
                }

                candidates.Add(new PhysicalNicCandidate(
                    Name: nic.Name,
                    Description: nic.Description,
                    OperationalStatus: nic.OperationalStatus,
                    NetworkInterfaceType: nic.NetworkInterfaceType,
                    InterfaceIndex: ipv4Props.Index,
                    UnicastIPv4Addresses: ipProps.UnicastAddresses.Select(u => u.Address).ToArray(),
                    GatewayIPv4Addresses: ipProps.GatewayAddresses.Select(g => g.Address).ToArray(),
                    DnsIPv4Addresses: ipProps.DnsAddresses.ToArray()));
            }

            return SelectBestPhysicalInterface(candidates, OperatingSystem.IsMacOS());
        }

        internal static PhysicalNicInfo? SelectBestPhysicalInterface(
            IEnumerable<PhysicalNicCandidate> candidates,
            bool isMacOs)
        {
            PhysicalNicInfo? bestWithGateway = null;
            int bestGatewayScore = int.MaxValue;
            PhysicalNicInfo? bestMacOsEnFallback = null;
            int bestFallbackScore = int.MaxValue;

            foreach (PhysicalNicCandidate candidate in candidates)
            {
                if (candidate.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (candidate.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                if (candidate.InterfaceIndex <= 0)
                {
                    continue;
                }

                if (IsVirtualOrTunAdapter(candidate.Name, candidate.Description))
                {
                    continue;
                }

                IPAddress? localIpv4 = candidate.UnicastIPv4Addresses
                    .FirstOrDefault(ip =>
                        ip.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ip) &&
                        !IsLinkLocalIPv4(ip) &&
                        !IsFakeIp(ip));
                if (localIpv4 == null)
                {
                    continue;
                }

                IPAddress[] nicDns = candidate.DnsIPv4Addresses
                    .Where(ip =>
                        ip.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ip) &&
                        !IPAddress.Any.Equals(ip) &&
                        !IsFakeIp(ip))
                    .ToArray();

                // Prefer Ethernet over Wi-Fi over other physical types.
                int typeRank = candidate.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => 0,
                    NetworkInterfaceType.Wireless80211 => 10,
                    _ => 20
                };

                int score = typeRank * 1000 + candidate.InterfaceIndex;
                var info = new PhysicalNicInfo(candidate.Name, candidate.InterfaceIndex, localIpv4, nicDns);

                bool hasIPv4Gateway = candidate.GatewayIPv4Addresses.Any(g =>
                    g.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g) &&
                    !IsFakeIp(g));

                if (hasIPv4Gateway)
                {
                    if (score < bestGatewayScore)
                    {
                        bestGatewayScore = score;
                        bestWithGateway = info;
                    }
                }
                else if (isMacOs && IsMacOsPhysicalEnName(candidate.Name))
                {
                    // On macOS, some TUN/VPN setups replace the unscoped default route so en* may temporarily report
                    // no GatewayAddresses; allow active en<digits> physical NICs as a secondary fallback.
                    if (score < bestFallbackScore)
                    {
                        bestFallbackScore = score;
                        bestMacOsEnFallback = info;
                    }
                }
            }

            return bestWithGateway ?? bestMacOsEnFallback;
        }

        internal static bool IsVirtualOrTunAdapter(string name, string description)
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
                trimmedName.Equals("TUN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (string prefix in VirtualAdapterNamePrefixes)
            {
                if (HasPrefixWithBoundary(trimmedName, prefix))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasPrefixWithBoundary(string value, string prefix)
        {
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (value.Length == prefix.Length)
            {
                return true;
            }

            char next = value[prefix.Length];
            return char.IsDigit(next) || next is '-' or '_' or '.';
        }

        internal static bool IsMacOsPhysicalEnName(string name)
        {
            string trimmed = name.Trim();
            if (trimmed.Length < 3 ||
                !trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            for (int i = 2; i < trimmed.Length; i++)
            {
                if (!char.IsAsciiDigit(trimmed[i]))
                {
                    return false;
                }
            }

            return true;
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
