namespace ZhenDeDnsBench.Models;

public class DnsSnapshot
{
    public string AdapterId { get; set; } = string.Empty;
    public string AdapterName { get; set; } = string.Empty;
    public int InterfaceIndex { get; set; }
    public string IpVersion { get; set; } = "IPv4";
    public bool WasDhcp { get; set; }
    public string PrimaryDns { get; set; } = string.Empty;
    public string SecondaryDns { get; set; } = string.Empty;
    public DateTime SavedAt { get; set; } = DateTime.Now;

    public string Summary => WasDhcp
        ? $"自动获取 (DHCP) · 备份于 {SavedAt:MM-dd HH:mm:ss}"
        : $"手动: {PrimaryDns}{(string.IsNullOrWhiteSpace(SecondaryDns) ? "" : " / " + SecondaryDns)} · 备份于 {SavedAt:MM-dd HH:mm:ss}";
}

public class DnsApplyRequest
{
    public string Action { get; set; } = "set"; // "set" or "dhcp"
    public string AdapterName { get; set; } = string.Empty;
    public int InterfaceIndex { get; set; } = -1;
    public string IpVersion { get; set; } = "IPv4"; // "IPv4" or "IPv6"
    public string PrimaryDns { get; set; } = string.Empty;
    public string SecondaryDns { get; set; } = string.Empty;
    public bool FlushDns { get; set; } = true;
}

public class DnsApplyResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool CancelledByUser { get; set; }
}

public class BenchmarkOptions
{
    public List<string> TestDomains { get; set; } = new()
    {
        "www.baidu.com",
        "www.qq.com",
        "www.taobao.com"
    };

    public int RoundsPerNode { get; set; } = 3;
    public int Concurrency { get; set; } = 16;
    public int TimeoutMs { get; set; } = 1500;
    public bool EnablePing { get; set; } = false;
    public bool EnablePollutionCheck { get; set; } = false;

    /// <summary>
    /// Plain DNS transport mode for traditional IPv4/IPv6 nodes: "UDP" or "TCP".
    /// </summary>
    public string PlainDnsTransport { get; set; } = "UDP";

    /// <summary>
    /// Bootstrap DNS IPv4 servers used to resolve DoH / DoT / DoQ hostnames cleanly.
    /// </summary>
    public List<string> BootstrapDnsServers { get; set; } = new()
    {
        "223.5.5.5",
        "119.29.29.29"
    };

    public bool PreferAdapterDnsAsBootstrap { get; set; } = false;
}
