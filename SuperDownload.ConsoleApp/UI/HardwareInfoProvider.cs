using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Represents a hardware device (GPU/NIC) along with whether it is currently active.
    /// 表示硬件设备（显卡/网卡）及其当前是否处于使用状态。
    /// </summary>
    public sealed record HardwareDeviceEntry(string Name, bool IsActive);

    /// <summary>
    /// Snapshot of physical memory specifications parsed from SMBIOS and OS APIs.
    /// 从 SMBIOS 与操作系统 API 解析出的物理内存规格快照。
    /// </summary>
    public sealed record MemorySpecInfo(
        long TotalBytes,
        long UsableBytes,
        int? FrequencyMhz,
        string? Generation,
        int? PopulatedSlots,
        int? TotalSlots)
    {
        public string FormatDisplay(string unknownText)
        {
            string? totalText = TotalBytes > 0 ? FormatGigabytes(TotalBytes) : null;
            string? usableText = UsableBytes > 0 ? FormatGigabytes(UsableBytes) : null;

            var details = new List<string>(4);
            if (!string.IsNullOrEmpty(usableText) && totalText != null)
            {
                details.Add(usableText);
            }

            if (FrequencyMhz is > 0)
            {
                details.Add($"{FrequencyMhz.Value}MT/s");
            }

            if (!string.IsNullOrWhiteSpace(Generation))
            {
                details.Add(Generation);
            }

            if (PopulatedSlots.HasValue && TotalSlots is > 0)
            {
                details.Add($"{PopulatedSlots.Value}/{TotalSlots.Value}");
            }
            else if (PopulatedSlots is > 0)
            {
                details.Add(PopulatedSlots.Value.ToString(CultureInfo.InvariantCulture));
            }

            string? head = totalText ?? usableText;
            if (head == null)
            {
                return unknownText;
            }

            return details.Count > 0
                ? $"{head}({string.Join(", ", details)})"
                : head;
        }

        private static string FormatGigabytes(long bytes)
        {
            double gib = bytes / (1024.0 * 1024.0 * 1024.0);
            return Math.Abs(gib - Math.Round(gib)) < 0.05
                ? $"{Math.Round(gib):0}GB"
                : $"{gib.ToString("0.0", CultureInfo.InvariantCulture)}GB";
        }
    }

    /// <summary>
    /// Snapshot of host hardware specs displayed in the ConsoleApp About screen.
    /// ConsoleApp「关于」页面展示的宿主机硬件配置快照。
    /// </summary>
    public sealed record HardwareInfoSnapshot(
        IReadOnlyList<string> CpuNames,
        MemorySpecInfo Memory,
        IReadOnlyList<HardwareDeviceEntry> GpuDevices,
        IReadOnlyList<HardwareDeviceEntry> NicDevices);

    /// <summary>
    /// Zero-dependency hardware inspector using native Win32/Registry/SMBIOS and .NET networking APIs.
    /// 零依赖的硬件信息采集器，使用原生 Win32/注册表/SMBIOS 与 .NET 网络 API，保持瞬时响应且不污染 Core。
    /// </summary>
    public static partial class HardwareInfoProvider
    {
        private const uint RsmbSignature = 0x52534D42; // 'RSMB'
        private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
        private const uint DisplayDevicePrimaryDevice = 0x00000004;
        private const string DisplayAdapterClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        private const string CentralProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor";

        public static HardwareInfoSnapshot Collect()
        {
            if (OperatingSystem.IsWindows())
            {
                return new HardwareInfoSnapshot(
                    CpuNames: ReadCpuNamesWindows(),
                    Memory: ReadMemoryInfoWindows(),
                    GpuDevices: ReadGpuDevicesWindows(),
                    NicDevices: ReadNicDevices());
            }

            return new HardwareInfoSnapshot(
                CpuNames: Array.Empty<string>(),
                Memory: new MemorySpecInfo(0, 0, null, null, null, null),
                GpuDevices: Array.Empty<HardwareDeviceEntry>(),
                NicDevices: ReadNicDevices());
        }

        [SupportedOSPlatform("windows")]
        private static IReadOnlyList<string> ReadCpuNamesWindows()
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(CentralProcessorKey);
                if (baseKey == null)
                {
                    return names;
                }

                foreach (string subName in baseKey.GetSubKeyNames().OrderBy(n => n, StringComparer.Ordinal))
                {
                    using RegistryKey? cpuKey = baseKey.OpenSubKey(subName);
                    string? rawName = cpuKey?.GetValue("ProcessorNameString") as string;
                    string? cleaned = CleanHardwareName(rawName);
                    if (!string.IsNullOrEmpty(cleaned) && seen.Add(cleaned))
                    {
                        names.Add(cleaned);
                    }
                }
            }
            catch
            {
                // Ignore registry read failures.
            }

            return names;
        }

        [SupportedOSPlatform("windows")]
        private static IReadOnlyList<HardwareDeviceEntry> ReadGpuDevicesWindows()
        {
            var activeGpuNames = ReadActiveGpuNamesWindows();
            var entries = new List<HardwareDeviceEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(DisplayAdapterClassKey);
                if (classKey != null)
                {
                    foreach (string subName in classKey.GetSubKeyNames().OrderBy(n => n, StringComparer.Ordinal))
                    {
                        if (subName.Length != 4 || !subName.All(char.IsDigit))
                        {
                            continue;
                        }

                        using RegistryKey? adapterKey = classKey.OpenSubKey(subName);
                        string? rawDesc = adapterKey?.GetValue("DriverDesc") as string;
                        string? cleaned = CleanHardwareName(rawDesc);
                        if (!string.IsNullOrEmpty(cleaned) && seen.Add(cleaned))
                        {
                            entries.Add(new HardwareDeviceEntry(cleaned, activeGpuNames.Contains(cleaned)));
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry read failures.
            }

            foreach (string activeName in activeGpuNames)
            {
                if (seen.Add(activeName))
                {
                    entries.Add(new HardwareDeviceEntry(activeName, IsActive: true));
                }
            }

            return entries;
        }

        [SupportedOSPlatform("windows")]
        private static HashSet<string> ReadActiveGpuNamesWindows()
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var device = new DisplayDevice();
                device.cb = Marshal.SizeOf<DisplayDevice>();

                for (uint i = 0; EnumDisplayDevicesW(null, i, ref device, 0); i++)
                {
                    bool isAttached = (device.StateFlags & (DisplayDeviceAttachedToDesktop | DisplayDevicePrimaryDevice)) != 0;
                    if (isAttached)
                    {
                        string? cleaned;
                        unsafe
                        {
                            cleaned = CleanHardwareName(new string(device.DeviceString));
                        }
                        if (!string.IsNullOrEmpty(cleaned))
                        {
                            active.Add(cleaned);
                        }
                    }

                    device.cb = Marshal.SizeOf<DisplayDevice>();
                }
            }
            catch
            {
                // Ignore display enumeration failures.
            }

            return active;
        }

        private static IReadOnlyList<HardwareDeviceEntry> ReadNicDevices()
        {
            var entriesByKey = new Dictionary<string, HardwareDeviceEntry>(StringComparer.OrdinalIgnoreCase);
            var orderedKeys = new List<string>();

            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }

                    string? desc = CleanHardwareName(nic.Description);
                    if (string.IsNullOrEmpty(desc) || IsNoiseVirtualAdapter(desc))
                    {
                        continue;
                    }

                    bool isActive = IsNicActivelyUsed(nic);
                    string normalizedKey = NormalizeWifiCloneKey(desc);
                    string displayName = StripTrailingInstanceSuffix(desc, normalizedKey);

                    if (entriesByKey.TryGetValue(normalizedKey, out HardwareDeviceEntry? existing))
                    {
                        if (isActive && !existing.IsActive)
                        {
                            entriesByKey[normalizedKey] = existing with { IsActive = true };
                        }
                    }
                    else
                    {
                        entriesByKey[normalizedKey] = new HardwareDeviceEntry(displayName, isActive);
                        orderedKeys.Add(normalizedKey);
                    }
                }
            }
            catch
            {
                // Ignore network enumeration failures.
            }

            var result = new List<HardwareDeviceEntry>(orderedKeys.Count);
            foreach (string key in orderedKeys)
            {
                result.Add(entriesByKey[key]);
            }

            return result;
        }

        private static bool IsNicActivelyUsed(NetworkInterface nic)
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                return false;
            }

            try
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                if (props.GatewayAddresses.Any(g => g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore IP properties read failures.
            }

            return false;
        }

        private static string NormalizeWifiCloneKey(string description)
        {
            if (!description.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) &&
                !description.Contains("Wireless", StringComparison.OrdinalIgnoreCase) &&
                !description.Contains("WLAN", StringComparison.OrdinalIgnoreCase))
            {
                return description;
            }

            int hashIdx = description.LastIndexOf(" #", StringComparison.Ordinal);
            if (hashIdx > 0 && hashIdx + 2 < description.Length)
            {
                bool allDigits = true;
                for (int i = hashIdx + 2; i < description.Length; i++)
                {
                    if (!char.IsDigit(description[i]))
                    {
                        allDigits = false;
                        break;
                    }
                }

                if (allDigits)
                {
                    return description[..hashIdx].TrimEnd();
                }
            }

            return description;
        }

        private static string StripTrailingInstanceSuffix(string original, string normalizedKey)
        {
            return normalizedKey.Length < original.Length ? normalizedKey : original;
        }

        private static bool IsNoiseVirtualAdapter(string description)
        {
            return description.StartsWith("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
                   description.StartsWith("Microsoft Kernel Debug", StringComparison.OrdinalIgnoreCase) ||
                   description.StartsWith("Microsoft Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase) ||
                   description.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase) ||
                   description.Contains("WFP ", StringComparison.OrdinalIgnoreCase) ||
                   description.Contains("Filter Driver", StringComparison.OrdinalIgnoreCase) ||
                   description.Contains("NDIS Virtual Network Adapter Enumerator", StringComparison.OrdinalIgnoreCase);
        }

        [SupportedOSPlatform("windows")]
        private static MemorySpecInfo ReadMemoryInfoWindows()
        {
            long usableBytes = ReadTotalPhysicalMemoryFallback();
            if (TryReadSmbiosMemory(usableBytes, out MemorySpecInfo smbiosInfo) && smbiosInfo.TotalBytes > 0)
            {
                return smbiosInfo;
            }

            return new MemorySpecInfo(0, usableBytes, null, null, null, null);
        }

        [SupportedOSPlatform("windows")]
        private static bool TryReadSmbiosMemory(long usableBytes, out MemorySpecInfo info)
        {
            info = new MemorySpecInfo(0, usableBytes, null, null, null, null);

            try
            {
                uint size = GetSystemFirmwareTable(RsmbSignature, 0, IntPtr.Zero, 0);
                if (size < 8)
                {
                    return false;
                }

                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    uint written = GetSystemFirmwareTable(RsmbSignature, 0, buffer, size);
                    if (written < 8)
                    {
                        return false;
                    }

                    byte[] raw = new byte[written];
                    Marshal.Copy(buffer, raw, 0, (int)written);

                    int tableLength = BitConverter.ToInt32(raw, 4);
                    int pos = 8;
                    int end = Math.Min(raw.Length, 8 + Math.Max(0, tableLength));

                    int totalSlotsAll = 0;
                    int totalSlotsSystemBoard = 0;
                    var systemBoardHandles = new HashSet<ushort>();

                    long totalBytes = 0;
                    int populatedSlots = 0;
                    int? configuredSpeed = null;
                    int? nominalSpeed = null;
                    string? generation = null;

                    while (pos + 4 <= end)
                    {
                        byte type = raw[pos];
                        byte length = raw[pos + 1];
                        ushort handle = BitConverter.ToUInt16(raw, pos + 2);

                        if (length < 4 || pos + length > end)
                        {
                            break;
                        }

                        if (type == 16 && length >= 0x0F)
                        {
                            byte location = raw[pos + 0x04];
                            byte use = raw[pos + 0x05];
                            ushort deviceCount = BitConverter.ToUInt16(raw, pos + 0x0D);
                            totalSlotsAll += deviceCount;

                            if (location == 0x03 && use == 0x03)
                            {
                                totalSlotsSystemBoard += deviceCount;
                                systemBoardHandles.Add(handle);
                            }
                        }
                        else if (type == 17 && length >= 0x15)
                        {
                            ushort arrayHandle = BitConverter.ToUInt16(raw, pos + 0x04);
                            bool isSystemBoardDevice = systemBoardHandles.Count == 0 || systemBoardHandles.Contains(arrayHandle);

                            ushort rawSize = BitConverter.ToUInt16(raw, pos + 0x0C);
                            long dimmBytes = 0;
                            if (rawSize != 0 && rawSize != 0xFFFF)
                            {
                                if (rawSize == 0x7FFF && length >= 0x20)
                                {
                                    uint extendedMb = BitConverter.ToUInt32(raw, pos + 0x1C) & 0x7FFFFFFFu;
                                    dimmBytes = (long)extendedMb * 1024L * 1024L;
                                }
                                else if ((rawSize & 0x8000) != 0)
                                {
                                    dimmBytes = (rawSize & 0x7FFF) * 1024L;
                                }
                                else
                                {
                                    dimmBytes = rawSize * 1024L * 1024L;
                                }
                            }

                            if (dimmBytes > 0 && isSystemBoardDevice)
                            {
                                populatedSlots++;
                                totalBytes += dimmBytes;

                                if (generation == null)
                                {
                                    byte memType = raw[pos + 0x12];
                                    generation = MapSmbiosMemoryType(memType);
                                }

                                if (length >= 0x17)
                                {
                                    ushort speed = BitConverter.ToUInt16(raw, pos + 0x15);
                                    if (speed is > 0 and < 0xFFFF)
                                    {
                                        nominalSpeed ??= speed;
                                    }
                                    else if (speed == 0xFFFF && length >= 0x58)
                                    {
                                        uint extSpeed = BitConverter.ToUInt32(raw, pos + 0x54);
                                        if (extSpeed > 0 && extSpeed < int.MaxValue)
                                        {
                                            nominalSpeed ??= (int)extSpeed;
                                        }
                                    }
                                }

                                if (length >= 0x22)
                                {
                                    ushort cfgSpeed = BitConverter.ToUInt16(raw, pos + 0x20);
                                    if (cfgSpeed is > 0 and < 0xFFFF)
                                    {
                                        configuredSpeed ??= cfgSpeed;
                                    }
                                    else if (cfgSpeed == 0xFFFF && length >= 0x5C)
                                    {
                                        uint extCfgSpeed = BitConverter.ToUInt32(raw, pos + 0x58);
                                        if (extCfgSpeed > 0 && extCfgSpeed < int.MaxValue)
                                        {
                                            configuredSpeed ??= (int)extCfgSpeed;
                                        }
                                    }
                                }
                            }
                        }

                        int next = pos + length;
                        while (next + 1 < end && !(raw[next] == 0 && raw[next + 1] == 0))
                        {
                            next++;
                        }

                        pos = next + 2;
                        if (type == 127)
                        {
                            break;
                        }
                    }

                    int? totalSlots = totalSlotsSystemBoard > 0
                        ? totalSlotsSystemBoard
                        : totalSlotsAll > 0
                            ? totalSlotsAll
                            : null;

                    info = new MemorySpecInfo(
                        TotalBytes: totalBytes,
                        UsableBytes: usableBytes,
                        FrequencyMhz: configuredSpeed ?? nominalSpeed,
                        Generation: generation,
                        PopulatedSlots: populatedSlots > 0 ? populatedSlots : null,
                        TotalSlots: totalSlots);

                    return totalBytes > 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                return false;
            }
        }

        private static string? MapSmbiosMemoryType(byte memType) => memType switch
        {
            0x12 => "DDR",
            0x13 => "DDR2",
            0x14 => "DDR2 FB-DIMM",
            0x18 => "DDR3",
            0x1A => "DDR4",
            0x1B => "LPDDR",
            0x1C => "LPDDR2",
            0x1D => "LPDDR3",
            0x1E => "LPDDR4",
            0x22 => "DDR5",
            0x23 => "LPDDR5",
            _ => null
        };

        [SupportedOSPlatform("windows")]
        private static long ReadTotalPhysicalMemoryFallback()
        {
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status))
                {
                    return (long)status.ullTotalPhys;
                }
            }
            catch
            {
                // Ignore fallback failure.
            }

            return 0;
        }

        private static string? CleanHardwareName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            return string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private unsafe struct DisplayDevice
        {
            public int cb;
            public fixed char DeviceName[32];
            public fixed char DeviceString[128];
            public uint StateFlags;
            public fixed char DeviceID[128];
            public fixed char DeviceKey[128];
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EnumDisplayDevicesW(
            string? lpDevice,
            uint iDevNum,
            ref DisplayDevice lpDisplayDevice,
            uint dwFlags);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial uint GetSystemFirmwareTable(
            uint firmwareTableProviderSignature,
            uint firmwareTableId,
            IntPtr pFirmwareTableBuffer,
            uint bufferSize);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
    }
}
