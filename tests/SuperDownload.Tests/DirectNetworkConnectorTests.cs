using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Requests;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DirectNetworkConnectorTests
{
    [TestMethod]
    public void GetBindingPlatform_MatchesOsSupportMatrix()
    {
        Assert.AreEqual(
            DirectNetworkConnector.PhysicalBindingPlatform.WindowsIpUnicastIf,
            DirectNetworkConnector.GetBindingPlatform(isWindows: true, isMacOs: false));

        Assert.AreEqual(
            DirectNetworkConnector.PhysicalBindingPlatform.MacOsIpBoundIf,
            DirectNetworkConnector.GetBindingPlatform(isWindows: false, isMacOs: true));

        Assert.AreEqual(
            DirectNetworkConnector.PhysicalBindingPlatform.Unsupported,
            DirectNetworkConnector.GetBindingPlatform(isWindows: false, isMacOs: false));
    }

    [TestMethod]
    public void WriteInterfaceIndexOptionBytes_WindowsUsesBigEndian_MacOsUsesHostByteOrder()
    {
        const int interfaceIndex = 0x01020304;
        Span<byte> windowsBytes = stackalloc byte[sizeof(int)];
        Span<byte> macOsBytes = stackalloc byte[sizeof(int)];
        Span<byte> unsupportedBytes = stackalloc byte[sizeof(int)];

        int winWritten = DirectNetworkConnector.WriteInterfaceIndexOptionBytes(
            interfaceIndex,
            DirectNetworkConnector.PhysicalBindingPlatform.WindowsIpUnicastIf,
            windowsBytes);
        Assert.AreEqual(sizeof(int), winWritten);
        Assert.AreEqual(interfaceIndex, BinaryPrimitives.ReadInt32BigEndian(windowsBytes));

        int macWritten = DirectNetworkConnector.WriteInterfaceIndexOptionBytes(
            interfaceIndex,
            DirectNetworkConnector.PhysicalBindingPlatform.MacOsIpBoundIf,
            macOsBytes);
        Assert.AreEqual(sizeof(int), macWritten);
        CollectionAssert.AreEqual(BitConverter.GetBytes(interfaceIndex), macOsBytes.ToArray());

        int unsupportedWritten = DirectNetworkConnector.WriteInterfaceIndexOptionBytes(
            interfaceIndex,
            DirectNetworkConnector.PhysicalBindingPlatform.Unsupported,
            unsupportedBytes);
        Assert.AreEqual(0, unsupportedWritten);
    }

    [TestMethod]
    [DataRow("utun4", "utun4", true)]
    [DataRow("tun0", "tun0", true)]
    [DataRow("tap0", "tap0", true)]
    [DataRow("awdl0", "awdl0", true)]
    [DataRow("llw0", "llw0", true)]
    [DataRow("anpi0", "anpi0", true)]
    [DataRow("bridge0", "bridge0", true)]
    [DataRow("vmnet8", "vmnet8", true)]
    [DataRow("vnic0", "vnic0", true)]
    [DataRow("gif0", "gif0", true)]
    [DataRow("stf0", "stf0", true)]
    [DataRow("feth0", "feth0", true)]
    [DataRow("Meta", "Clash Meta Tunnel", true)]
    [DataRow("TUN", "sing-box TUN", true)]
    [DataRow("Ethernet 2", "Wintun Userspace Tunnel", true)]
    [DataRow("en0", "en0", false)]
    [DataRow("en1", "en1", false)]
    [DataRow("en12", "USB 10/100/1000 LAN", false)]
    [DataRow("eth0", "eth0", false)]
    [DataRow("Wi-Fi", "Intel(R) Wi-Fi 6E AX211", false)]
    [DataRow("以太网", "Realtek PCIe GbE Family Controller", false)]
    public void IsVirtualOrTunAdapter_FiltersVirtualInterfacesAndPreservesPhysicalOnes(
        string name,
        string description,
        bool expectedVirtual)
    {
        Assert.AreEqual(expectedVirtual, DirectNetworkConnector.IsVirtualOrTunAdapter(name, description));
    }

    [TestMethod]
    [DataRow("en0", true)]
    [DataRow("en1", true)]
    [DataRow("en12", true)]
    [DataRow("EN5", true)]
    [DataRow("en", false)]
    [DataRow("eno1", false)]
    [DataRow("enp3s0", false)]
    [DataRow("eth0", false)]
    [DataRow("utun0", false)]
    public void IsMacOsPhysicalEnName_RecognizesEnPlusDigitsOnly(string name, bool expected)
    {
        Assert.AreEqual(expected, DirectNetworkConnector.IsMacOsPhysicalEnName(name));
    }

    [TestMethod]
    public void SelectBestPhysicalInterface_PrefersEthernetWithGatewayAndSkipsVirtualOrFakeIp()
    {
        var candidates = new[]
        {
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "utun4",
                Description: "utun4",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Ethernet,
                InterfaceIndex: 2,
                UnicastIPv4Addresses: [IPAddress.Parse("198.18.0.1")],
                GatewayIPv4Addresses: [IPAddress.Parse("198.18.0.1")],
                DnsIPv4Addresses: [IPAddress.Parse("198.18.0.2")]),
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "en0",
                Description: "en0",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Wireless80211,
                InterfaceIndex: 4,
                UnicastIPv4Addresses: [IPAddress.Parse("192.168.1.20")],
                GatewayIPv4Addresses: [IPAddress.Parse("192.168.1.1")],
                DnsIPv4Addresses: [IPAddress.Parse("198.18.0.2"), IPAddress.Parse("223.5.5.5")]),
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "en5",
                Description: "en5",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Ethernet,
                InterfaceIndex: 9,
                UnicastIPv4Addresses: [IPAddress.Parse("192.168.1.10")],
                GatewayIPv4Addresses: [IPAddress.Parse("192.168.1.1")],
                DnsIPv4Addresses: [IPAddress.Parse("192.168.1.1")])
        };

        var selected = DirectNetworkConnector.SelectBestPhysicalInterface(candidates, isMacOs: true);

        Assert.IsNotNull(selected);
        Assert.AreEqual("en5", selected.Name);
        Assert.AreEqual(9, selected.InterfaceIndex);
        Assert.AreEqual(IPAddress.Parse("192.168.1.10"), selected.LocalIPv4);
    }

    [TestMethod]
    public void SelectBestPhysicalInterface_OnMacOs_FallsBackToPhysicalEnWhenGatewayAbsent()
    {
        var candidates = new[]
        {
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "bridge0",
                Description: "bridge0",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Ethernet,
                InterfaceIndex: 3,
                UnicastIPv4Addresses: [IPAddress.Parse("192.168.64.1")],
                GatewayIPv4Addresses: [],
                DnsIPv4Addresses: []),
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "en0",
                Description: "en0",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Wireless80211,
                InterfaceIndex: 6,
                UnicastIPv4Addresses: [IPAddress.Parse("192.168.31.88")],
                GatewayIPv4Addresses: [],
                DnsIPv4Addresses: [IPAddress.Parse("192.168.31.1")])
        };

        var macSelected = DirectNetworkConnector.SelectBestPhysicalInterface(candidates, isMacOs: true);
        Assert.IsNotNull(macSelected);
        Assert.AreEqual("en0", macSelected.Name);
        Assert.AreEqual(6, macSelected.InterfaceIndex);
        Assert.AreEqual(IPAddress.Parse("192.168.31.88"), macSelected.LocalIPv4);

        var nonMacSelected = DirectNetworkConnector.SelectBestPhysicalInterface(candidates, isMacOs: false);
        Assert.IsNull(nonMacSelected);
    }

    [TestMethod]
    public void SelectBestPhysicalInterface_IgnoresLinkLocalAndFakeIpAddresses()
    {
        var candidates = new[]
        {
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "en0",
                Description: "en0",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Ethernet,
                InterfaceIndex: 4,
                UnicastIPv4Addresses: [IPAddress.Parse("169.254.10.5"), IPAddress.Parse("198.19.1.2")],
                GatewayIPv4Addresses: [IPAddress.Parse("192.168.1.1")],
                DnsIPv4Addresses: []),
            new DirectNetworkConnector.PhysicalNicCandidate(
                Name: "en1",
                Description: "en1",
                OperationalStatus: OperationalStatus.Up,
                NetworkInterfaceType: NetworkInterfaceType.Ethernet,
                InterfaceIndex: 5,
                UnicastIPv4Addresses: [IPAddress.Parse("10.0.0.15")],
                GatewayIPv4Addresses: [IPAddress.Parse("198.18.0.1")],
                DnsIPv4Addresses: [])
        };

        var selected = DirectNetworkConnector.SelectBestPhysicalInterface(candidates, isMacOs: false);
        Assert.IsNull(selected);
    }

    [TestMethod]
    [DataRow("198.18.0.1", true)]
    [DataRow("198.19.255.254", true)]
    [DataRow("198.17.255.254", false)]
    [DataRow("198.20.0.1", false)]
    [DataRow("1.1.1.1", false)]
    [DataRow("192.168.1.1", false)]
    public void IsFakeIp_DetectsRfc2544BenchmarkRange(string ipText, bool expected)
    {
        Assert.AreEqual(expected, DirectNetworkConnector.IsFakeIp(IPAddress.Parse(ipText)));
    }

    [TestMethod]
    public void DescribeDirectModeBehavior_MatchesCurrentOperatingSystem()
    {
        string description = DirectNetworkConnector.DescribeDirectModeBehavior();
        Assert.IsFalse(string.IsNullOrWhiteSpace(description));

        if (OperatingSystem.IsWindows())
        {
            StringAssert.Contains(description, "IP_UNICAST_IF");
        }
        else if (OperatingSystem.IsMacOS())
        {
            StringAssert.Contains(description, "IP_BOUND_IF");
        }
        else if (OperatingSystem.IsLinux())
        {
            StringAssert.Contains(description, "SO_BINDTODEVICE");
        }
    }

    [TestMethod]
    public async Task ConnectAsync_LoopbackHost_ConnectsSuccessfully()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
        var connector = new DirectNetworkConnector(NullLogger.Instance);

        using Stream clientStream = await connector.ConnectAsync("127.0.0.1", port, CancellationToken.None);
        using TcpClient serverClient = await acceptTask;

        Assert.IsTrue(clientStream.CanRead);
        Assert.IsTrue(clientStream.CanWrite);
        Assert.IsTrue(serverClient.Connected);
    }

    [TestMethod]
    public void SetRawSocketOption_IpBoundIf_OnMacOsDoesNotThrow()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        int? activeIndex = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Select(n =>
            {
                try
                {
                    return (int?)n.GetIPProperties().GetIPv4Properties()?.Index;
                }
                catch
                {
                    return null;
                }
            })
            .FirstOrDefault(i => i is > 0);

        if (activeIndex is not > 0)
        {
            return;
        }

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Span<byte> optionBytes = stackalloc byte[sizeof(int)];
        DirectNetworkConnector.WriteInterfaceIndexOptionBytes(
            activeIndex.Value,
            DirectNetworkConnector.PhysicalBindingPlatform.MacOsIpBoundIf,
            optionBytes);

        socket.SetRawSocketOption(
            DirectNetworkConnector.MacOsIpProtoIp,
            DirectNetworkConnector.MacOsIpBoundIfOption,
            optionBytes);
    }
}
