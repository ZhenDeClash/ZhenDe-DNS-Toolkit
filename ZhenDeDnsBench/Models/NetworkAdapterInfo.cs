using System.Net;
using System.Net.NetworkInformation;

namespace ZhenDeDnsBench.Models;

public class NetworkAdapterInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public NetworkInterfaceType InterfaceType { get; set; }
    public string InterfaceTypeDisplay { get; set; } = "其他";
    public OperationalStatus OperationalStatus { get; set; }
    public bool IsUp => OperationalStatus == OperationalStatus.Up;
    public bool IsVirtual { get; set; }
    public bool IsVpn { get; set; }
    public bool IsRecommendedActive { get; set; }
    public int ActiveScore { get; set; }
    public string ActiveBadge { get; set; } = string.Empty;

    public int Ipv4InterfaceIndex { get; set; } = -1;
    public int Ipv6InterfaceIndex { get; set; } = -1;

    public IPAddress? PrimaryIpv4 { get; set; }
    public List<string> Ipv4Addresses { get; set; } = new();
    public string SubnetMask { get; set; } = "-";
    public List<string> Ipv4Gateways { get; set; } = new();

    public IPAddress? PrimaryIpv6 { get; set; }
    public List<string> Ipv6Addresses { get; set; } = new();
    public List<string> Ipv6Gateways { get; set; } = new();
    public bool HasGlobalIpv6 { get; set; }

    public string MacAddress { get; set; } = "-";
    public long SpeedBitsPerSecond { get; set; }
    public string LinkSpeedDisplay { get; set; } = "-";
    public string? WifiSsid { get; set; }

    public List<string> CurrentIpv4Dns { get; set; } = new();
    public List<string> CurrentIpv6Dns { get; set; } = new();
    public bool IsIpv4DhcpDns { get; set; } = true;
    public bool IsIpv6DhcpDns { get; set; } = true;
    public bool IsDhcpEnabled { get; set; }
    public int Mtu { get; set; }

    public string Ipv4Display => Ipv4Addresses.Count > 0 ? string.Join(" / ", Ipv4Addresses) : "未分配";
    public string Ipv4GatewayDisplay => Ipv4Gateways.Count > 0 ? string.Join(" / ", Ipv4Gateways) : "无";
    public string Ipv6Display => Ipv6Addresses.Count > 0 ? Ipv6Addresses[0] : "未启用 / 无";
    public string Ipv4DnsDisplay => CurrentIpv4Dns.Count > 0
        ? $"{string.Join(" , ", CurrentIpv4Dns)}  ({(IsIpv4DhcpDns ? "自动获取" : "手动指定")})"
        : (IsIpv4DhcpDns ? "自动获取 (未下发)" : "未设置");
    public string Ipv6DnsDisplay => CurrentIpv6Dns.Count > 0
        ? $"{string.Join(" , ", CurrentIpv6Dns)}  ({(IsIpv6DhcpDns ? "自动获取" : "手动指定")})"
        : (IsIpv6DhcpDns ? "自动获取" : "未设置");
    public string StatusDisplay => IsUp ? "已连接" : "已断开";
    public string ConnectionDetailDisplay => !string.IsNullOrWhiteSpace(WifiSsid)
        ? $"{InterfaceTypeDisplay} · {WifiSsid} · {LinkSpeedDisplay}"
        : $"{InterfaceTypeDisplay} · {LinkSpeedDisplay}";

    public string DisplayTitle
    {
        get
        {
            var prefix = IsRecommendedActive ? "★ [推荐·当前主用] " : (IsVpn ? "[VPN] " : (!IsUp ? "[已断开] " : ""));
            var ipSuffix = PrimaryIpv4 != null ? $" ({PrimaryIpv4})" : "";
            var wifiPart = !string.IsNullOrWhiteSpace(WifiSsid) ? $" · {WifiSsid}" : "";
            return $"{prefix}{Name}{wifiPart}{ipSuffix}";
        }
    }

    public override string ToString() => DisplayTitle;
}
