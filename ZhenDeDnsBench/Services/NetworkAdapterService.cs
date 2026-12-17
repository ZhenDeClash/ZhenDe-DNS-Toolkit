using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public class NetworkAdapterService
{
    private static readonly string[] VmVirtualKeywords =
    {
        "vmware", "virtualbox", "vbox", "hyper-v", "vethernet", "wsl", "docker",
        "npcap", "loopback", "teredo", "isatap", "6to4", "km-test", "microsoft wi-fi direct",
        "bluetooth", "miniport", "virtual adapter", "host-only", "sandbox"
    };

    private static readonly string[] VpnKeywords =
    {
        "wintun", "wireguard", "clash", "mihomo", "sing-box", "tun", "tap-windows",
        "openvpn", "tailscale", "zerotier", "cisco anyconnect", "fortinet", "globalprotect",
        "vpn", "proton", "mullvad", "nordlynx", "v2ray", "nekoray", "flclash", "verge"
    };

    public List<NetworkAdapterInfo> GetAdapters(bool includeHidden = false)
    {
        var bestIdxDomestic = GetBestInterfaceIndex("223.5.5.5");
        var bestIdxGlobal = GetBestInterfaceIndex("1.1.1.1");
        var wifiSsids = GetConnectedWifiSsids();

        var allInterfaces = NetworkInterface.GetAllNetworkInterfaces();
        var list = new List<NetworkAdapterInfo>();

        foreach (var nic in allInterfaces)
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var info = BuildAdapterInfo(nic, bestIdxDomestic, bestIdxGlobal, wifiSsids);
            list.Add(info);
        }

        // Determine the single best recommended active adapter
        var recommended = list
            .Where(a => a.IsUp && (a.PrimaryIpv4 != null || a.HasGlobalIpv6))
            .OrderByDescending(a => a.ActiveScore)
            .FirstOrDefault();

        if (recommended != null)
        {
            recommended.IsRecommendedActive = true;
            recommended.ActiveBadge = recommended.IsVpn ? "推荐 · 当前主用 (VPN)" : "推荐 · 当前主用";
        }

        // Sort: Recommended first -> Up physical -> Up VPN -> Up others -> Down
        list = list
            .OrderByDescending(a => a.IsRecommendedActive)
            .ThenByDescending(a => a.IsUp)
            .ThenByDescending(a => a.ActiveScore)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (!includeHidden)
        {
            var filtered = list.Where(a =>
                a.IsRecommendedActive ||
                (a.IsUp && (!a.IsVirtual || a.IsVpn))
            ).ToList();

            // Safety fallback: if somehow nothing is shown, show all non-loopback adapters without re-querying OS
            return filtered.Count > 0 ? filtered : list;
        }

        return list;
    }

    private NetworkAdapterInfo BuildAdapterInfo(
        NetworkInterface nic,
        int bestIdxDomestic,
        int bestIdxGlobal,
        Dictionary<Guid, string> wifiSsids)
    {
        var info = new NetworkAdapterInfo
        {
            Id = nic.Id,
            Name = nic.Name,
            Description = nic.Description,
            InterfaceType = nic.NetworkInterfaceType,
            OperationalStatus = nic.OperationalStatus,
            SpeedBitsPerSecond = nic.Speed,
            LinkSpeedDisplay = FormatSpeed(nic.Speed),
            MacAddress = FormatMac(nic.GetPhysicalAddress())
        };

        var combined = $"{nic.Name} {nic.Description}".ToLowerInvariant();
        info.IsVpn = VpnKeywords.Any(k => combined.Contains(k));
        info.IsVirtual = !info.IsVpn && VmVirtualKeywords.Any(k => combined.Contains(k));

        info.InterfaceTypeDisplay = info.IsVpn
            ? "VPN / 隧道"
            : info.IsVirtual
                ? "虚拟网卡"
                : nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "以太网",
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ppp => "宽带拨号 (PPPoE)",
                    NetworkInterfaceType.Tunnel => "隧道适配器",
                    _ => nic.NetworkInterfaceType.ToString()
                };

        if (Guid.TryParse(nic.Id, out var nicGuid) && wifiSsids.TryGetValue(nicGuid, out var ssid))
        {
            info.WifiSsid = ssid;
        }

        try
        {
            var props = nic.GetIPProperties();

            // IPv4 & IPv6 interface indices
            if (nic.Supports(NetworkInterfaceComponent.IPv4))
            {
                try
                {
                    var v4Props = props.GetIPv4Properties();
                    if (v4Props != null)
                    {
                        info.Ipv4InterfaceIndex = v4Props.Index;
                        info.IsDhcpEnabled = v4Props.IsDhcpEnabled;
                        info.Mtu = v4Props.Mtu;
                    }
                }
                catch { }
            }

            if (nic.Supports(NetworkInterfaceComponent.IPv6))
            {
                try
                {
                    var v6Props = props.GetIPv6Properties();
                    if (v6Props != null)
                    {
                        info.Ipv6InterfaceIndex = v6Props.Index;
                    }
                }
                catch { }
            }

            // Unicast addresses
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var ipStr = ua.Address.ToString();
                    if (!ipStr.StartsWith("169.254.")) // skip APIPA as primary unless nothing else
                    {
                        info.PrimaryIpv4 ??= ua.Address;
                        if (info.SubnetMask == "-" && ua.IPv4Mask != null)
                            info.SubnetMask = ua.IPv4Mask.ToString();
                    }
                    info.Ipv4Addresses.Add(ipStr);
                }
                else if (ua.Address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    var addr = ua.Address;
                    var isGlobal = !addr.IsIPv6LinkLocal && !addr.IsIPv6SiteLocal && !addr.IsIPv6Multicast && !IPAddress.IsLoopback(addr);
                    // Exclude unique-local fc00::/7 unless no public global exists
                    var bytes = addr.GetAddressBytes();
                    bool isPublicGlobal = isGlobal && (bytes[0] & 0xE0) == 0x20; // 2000::/3

                    if (isPublicGlobal)
                    {
                        info.HasGlobalIpv6 = true;
                        info.PrimaryIpv6 ??= addr;
                        info.Ipv6Addresses.Insert(0, addr.ToString());
                    }
                    else if (!addr.IsIPv6LinkLocal)
                    {
                        info.PrimaryIpv6 ??= addr;
                        info.Ipv6Addresses.Add(addr.ToString());
                    }
                }
            }

            if (info.PrimaryIpv4 == null && info.Ipv4Addresses.Count > 0 && IPAddress.TryParse(info.Ipv4Addresses[0], out var fallbackV4))
            {
                info.PrimaryIpv4 = fallbackV4;
            }

            // Gateways
            foreach (var gw in props.GatewayAddresses)
            {
                if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                    info.Ipv4Gateways.Add(gw.Address.ToString());
                else if (gw.Address.AddressFamily == AddressFamily.InterNetworkV6 && !gw.Address.Equals(IPAddress.IPv6Any))
                    info.Ipv6Gateways.Add(gw.Address.ToString());
            }

            // DNS Servers
            foreach (var dns in props.DnsAddresses)
            {
                if (dns.AddressFamily == AddressFamily.InterNetwork)
                    info.CurrentIpv4Dns.Add(dns.ToString());
                else if (dns.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    var s = dns.ToString();
                    // Ignore Windows default fec0:0:0:ffff::1..3 placeholder IPv6 DNS addresses
                    if (!s.StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase))
                        info.CurrentIpv6Dns.Add(s);
                }
            }

            // Check static vs DHCP DNS accurately from Windows registry
            info.IsIpv4DhcpDns = CheckIsDhcpDnsFromRegistry(nic.Id, isIpv6: false);
            info.IsIpv6DhcpDns = CheckIsDhcpDnsFromRegistry(nic.Id, isIpv6: true);
        }
        catch { }

        // Compute active priority score
        int score = 0;
        if (info.IsUp) score += 40;
        if (info.Ipv4InterfaceIndex > 0 && info.Ipv4InterfaceIndex == bestIdxDomestic) score += 110;
        if (info.Ipv4InterfaceIndex > 0 && info.Ipv4InterfaceIndex == bestIdxGlobal) score += 40;
        if (info.Ipv4Gateways.Count > 0) score += 30;
        if (info.Ipv6Gateways.Count > 0 && info.HasGlobalIpv6) score += 15;
        if (info.PrimaryIpv4 != null && !info.PrimaryIpv4.ToString().StartsWith("169.254.")) score += 15;
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
            score += 20;
        if (info.IsVirtual) score -= 70;
        if (info.IsVpn && info.IsUp) score += 10;

        try
        {
            var stats = nic.GetIPStatistics();
            if (stats.BytesReceived + stats.BytesSent > 1024)
                score += 10;
        }
        catch { }

        info.ActiveScore = score;
        info.ActiveBadge = info.IsUp
            ? (info.IsVpn ? "活跃 VPN" : "已连接")
            : "已断开";

        return info;
    }

    private static bool CheckIsDhcpDnsFromRegistry(string adapterId, bool isIpv6)
    {
        try
        {
            var basePath = isIpv6
                ? $@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{adapterId}"
                : $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{adapterId}";
            using var key = Registry.LocalMachine.OpenSubKey(basePath);
            if (key == null) return true;
            var staticNameServer = key.GetValue("NameServer") as string;
            return string.IsNullOrWhiteSpace(staticNameServer);
        }
        catch
        {
            return true;
        }
    }

    private static string FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 0) return "-";
        return string.Join("-", bytes.Select(b => b.ToString("X2")));
    }

    private static string FormatSpeed(long bps)
    {
        if (bps <= 0) return "未知速率";
        if (bps >= 1_000_000_000) return $"{bps / 1_000_000_000.0:0.##} Gbps";
        if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.#} Mbps";
        if (bps >= 1_000) return $"{bps / 1_000.0:0.#} Kbps";
        return $"{bps} bps";
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

    private static int GetBestInterfaceIndex(string targetIpv4)
    {
        try
        {
            if (!IPAddress.TryParse(targetIpv4, out var ip)) return -1;
            var bytes = ip.GetAddressBytes();
            uint destAddr = BitConverter.ToUInt32(bytes, 0);
            int res = GetBestInterface(destAddr, out uint bestIndex);
            return res == 0 ? (int)bestIndex : -1;
        }
        catch
        {
            return -1;
        }
    }

    #region Native Wi-Fi SSID Query (wlanapi.dll)

    private const int WlanIntfOpcodeCurrentConnection = 7;

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        int opCode,
        IntPtr pReserved,
        out uint pdwDataSize,
        out IntPtr ppData,
        IntPtr pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanInterfaceInfo
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string InterfaceDescription;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dot11Ssid
    {
        public uint SsidLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Ssid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanConnectionAttributes
    {
        public int State;
        public int WlanConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string ProfileName;
        public Dot11Ssid Dot11Ssid;
    }

    private static Dictionary<Guid, string> GetConnectedWifiSsids()
    {
        var result = new Dictionary<Guid, string>();
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;

        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0)
                return result;

            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
                return result;

            int count = Marshal.ReadInt32(listPtr);
            IntPtr itemPtr = IntPtr.Add(listPtr, 8);
            int itemSize = Marshal.SizeOf<WlanInterfaceInfo>();

            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WlanInterfaceInfo>(itemPtr);
                itemPtr = IntPtr.Add(itemPtr, itemSize);

                if (info.State != 1) // 1 == wlan_interface_state_connected
                    continue;

                var guid = info.InterfaceGuid;
                if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero, out _, out var connPtr, IntPtr.Zero) == 0 && connPtr != IntPtr.Zero)
                {
                    try
                    {
                        var conn = Marshal.PtrToStructure<WlanConnectionAttributes>(connPtr);
                        if (conn.Dot11Ssid.SsidLength > 0 && conn.Dot11Ssid.SsidLength <= 32)
                        {
                            var ssid = System.Text.Encoding.UTF8.GetString(conn.Dot11Ssid.Ssid, 0, (int)conn.Dot11Ssid.SsidLength);
                            if (!string.IsNullOrWhiteSpace(ssid))
                                result[guid] = ssid;
                        }
                        else if (!string.IsNullOrWhiteSpace(conn.ProfileName))
                        {
                            result[guid] = conn.ProfileName;
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(connPtr);
                    }
                }
            }
        }
        catch
        {
            // WLAN AutoConfig service may not be running on desktop machines; silently ignore.
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }

        return result;
    }

    #endregion
}
