using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public record ParsedEndpointInfo(
    bool IsValid,
    string Transport,
    string IpVersion,
    string NormalizedAddress,
    string Host,
    int Port,
    string Label);

public class DnsRepositoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _appDataDir;
    private readonly string _customNodesPath;

    public DnsRepositoryService()
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZhenDeDnsBench");
        Directory.CreateDirectory(_appDataDir);
        _customNodesPath = Path.Combine(_appDataDir, "custom_dns.json");
    }

    public static ParsedEndpointInfo ParseEndpointInput(string rawInput)
    {
        var s = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(s))
            return new ParsedEndpointInfo(false, "UDP", "IPv4", "", "", 53, "空地址");

        // 1. Plain IPv4 / IPv6
        if (IPAddress.TryParse(s, out var ip))
        {
            string ver = ip.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            return new ParsedEndpointInfo(true, "UDP", ver, ip.ToString(), ip.ToString(), 53, $"有效 {ver}");
        }

        // 2. DoH (https://...)
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                string ver = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var hip) && hip.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
                return new ParsedEndpointInfo(true, "DoH", ver, uri.AbsoluteUri, uri.Host, uri.IsDefaultPort ? 443 : uri.Port, "有效 DoH (HTTPS)");
            }
            return new ParsedEndpointInfo(false, "DoH", "IPv4", s, "", 443, "DoH URL 格式无效");
        }

        // 3. DoT (tls://host[:port])
        if (s.StartsWith("tls://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                int port = uri.Port > 0 ? uri.Port : 853;
                string normalized = $"tls://{uri.Host}:{port}";
                string ver = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var hip) && hip.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
                return new ParsedEndpointInfo(true, "DoT", ver, normalized, uri.Host, port, "有效 DoT (TLS)");
            }
            return new ParsedEndpointInfo(false, "DoT", "IPv4", s, "", 853, "DoT 地址格式无效");
        }

        // 4. DoQ (quic://host[:port])
        if (s.StartsWith("quic://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                int port = uri.Port > 0 ? uri.Port : 853;
                string normalized = $"quic://{uri.Host}:{port}";
                string ver = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var hip) && hip.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
                return new ParsedEndpointInfo(true, "DoQ", ver, normalized, uri.Host, port, "有效 DoQ (QUIC)");
            }
            return new ParsedEndpointInfo(false, "DoQ", "IPv4", s, "", 853, "DoQ 地址格式无效");
        }

        // 5. Explicit TCP (tcp://ip[:port])
        if (s.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && IPAddress.TryParse(uri.Host.Trim('[', ']'), out var tcpIp))
            {
                int port = uri.Port > 0 ? uri.Port : 53;
                string ver = tcpIp.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
                string normalized = port == 53 ? tcpIp.ToString() : $"tcp://{(ver == "IPv6" ? $"[{tcpIp}]" : tcpIp.ToString())}:{port}";
                return new ParsedEndpointInfo(true, "TCP", ver, normalized, tcpIp.ToString(), port, $"有效 {ver} TCP:{port}");
            }
            return new ParsedEndpointInfo(false, "TCP", "IPv4", s, "", 53, "TCP 地址格式无效");
        }

        return new ParsedEndpointInfo(false, "UDP", "IPv4", s, "", 53, "格式无效（支持 IP / https:// / tls:// / quic:// / tcp://）");
    }

    public List<DnsNodeItem> LoadAllNodes()
    {
        var result = new List<DnsNodeItem>();
        result.AddRange(LoadBuiltinNodes());
        result.AddRange(LoadBuiltinEncryptedNodes());
        result.AddRange(LoadCustomNodes());
        return result;
    }

    public List<DnsNodeItem> LoadBuiltinNodes()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("builtin_dns.json", StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
            return new List<DnsNodeItem>();

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return new List<DnsNodeItem>();

        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        var items = JsonSerializer.Deserialize<List<DnsNodeItem>>(json, JsonOptions) ?? new List<DnsNodeItem>();
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Transport))
                item.Transport = "UDP";
        }
        return items;
    }

    public List<DnsNodeItem> LoadBuiltinEncryptedNodes()
    {
        var list = new List<DnsNodeItem>();
        int idx = 1;

        void AddEnc(string name, string transport, string endpoint, string region, string isp)
        {
            list.Add(new DnsNodeItem
            {
                Id = $"enc-{idx++:000}",
                Name = name,
                GroupName = name,
                Ip = endpoint,
                Endpoint = endpoint,
                IpVersion = "IPv4",
                Transport = transport,
                Category = "加密DNS",
                Province = region,
                Isp = isp,
                Role = transport,
                IsCustom = false
            });
        }

        // Domestic Encrypted DNS (DoH / DoT / DoQ)
        AddEnc("阿里云 DNS (DoH)", "DoH", "https://dns.alidns.com/dns-query", "国内", "公共");
        AddEnc("阿里云 DNS IP直连 (DoH)", "DoH", "https://223.5.5.5/dns-query", "国内", "公共");
        AddEnc("阿里云 DNS (DoT)", "DoT", "tls://dns.alidns.com:853", "国内", "公共");
        AddEnc("阿里云 DNS (DoQ)", "DoQ", "quic://dns.alidns.com:853", "国内", "公共");

        AddEnc("腾讯云 DNSPod (DoH)", "DoH", "https://doh.pub/dns-query", "国内", "公共");
        AddEnc("腾讯云 DNSPod (DoT)", "DoT", "tls://dot.pub:853", "国内", "公共");

        AddEnc("360 安全 DNS (DoH)", "DoH", "https://doh.360.cn/dns-query", "国内", "公共");
        AddEnc("360 安全 DNS (DoT)", "DoT", "tls://dot.360.cn:853", "国内", "公共");

        AddEnc("RubyFish 红鱼 DNS (DoH)", "DoH", "https://rubyfish.cn/dns-query", "国内", "公共");

        // Global Encrypted DNS (DoH / DoT / DoQ)
        AddEnc("Cloudflare DNS (DoH)", "DoH", "https://cloudflare-dns.com/dns-query", "海外", "海外");
        AddEnc("Cloudflare IP直连 (DoH)", "DoH", "https://1.0.0.1/dns-query", "海外", "海外");
        AddEnc("Cloudflare DNS (DoT)", "DoT", "tls://one.one.one.one:853", "海外", "海外");

        AddEnc("Google DNS (DoH)", "DoH", "https://dns.google/dns-query", "海外", "海外");
        AddEnc("Google DNS (DoT)", "DoT", "tls://dns.google:853", "海外", "海外");

        AddEnc("Quad9 DNS (DoH)", "DoH", "https://dns.quad9.net/dns-query", "海外", "海外");
        AddEnc("Quad9 DNS (DoT)", "DoT", "tls://dns.quad9.net:853", "海外", "海外");

        AddEnc("AdGuard DNS (DoH)", "DoH", "https://dns.adguard-dns.com/dns-query", "海外", "海外");
        AddEnc("AdGuard DNS (DoT)", "DoT", "tls://dns.adguard-dns.com:853", "海外", "海外");
        AddEnc("AdGuard DNS (DoQ)", "DoQ", "quic://dns.adguard-dns.com:853", "海外", "海外");
        AddEnc("AdGuard 无过滤 (DoQ)", "DoQ", "quic://unfiltered.adguard-dns.com:853", "海外", "海外");

        AddEnc("NextDNS (DoH)", "DoH", "https://dns.nextdns.io/dns-query", "海外", "海外");
        AddEnc("NextDNS (DoT)", "DoT", "tls://dns.nextdns.io:853", "海外", "海外");
        AddEnc("NextDNS (DoQ)", "DoQ", "quic://dns.nextdns.io:853", "海外", "海外");

        AddEnc("ControlD 免费 DNS (DoH)", "DoH", "https://freedns.controld.com/p0", "海外", "海外");
        AddEnc("ControlD 免费 DNS (DoT)", "DoT", "tls://p0.freedns.controld.com:853", "海外", "海外");
        AddEnc("ControlD 免费 DNS (DoQ)", "DoQ", "quic://p0.freedns.controld.com:853", "海外", "海外");

        AddEnc("Mullvad DNS (DoH)", "DoH", "https://dns.mullvad.net/dns-query", "海外", "海外");
        AddEnc("Mullvad DNS (DoT)", "DoT", "tls://dns.mullvad.net:853", "海外", "海外");
        AddEnc("Mullvad DNS (DoQ)", "DoQ", "quic://dns.mullvad.net:853", "海外", "海外");

        AddEnc("OpenDNS (DoH)", "DoH", "https://doh.opendns.com/dns-query", "海外", "海外");

        return list;
    }

    public List<DnsNodeItem> LoadCustomNodes()
    {
        if (!File.Exists(_customNodesPath))
            return new List<DnsNodeItem>();

        try
        {
            var json = File.ReadAllText(_customNodesPath);
            var list = JsonSerializer.Deserialize<List<DnsNodeItem>>(json, JsonOptions) ?? new List<DnsNodeItem>();
            foreach (var item in list)
            {
                item.IsCustom = true;
                if (string.IsNullOrWhiteSpace(item.Category))
                    item.Category = "自定义";
                if (string.IsNullOrWhiteSpace(item.Transport))
                {
                    var parsed = ParseEndpointInput(item.DisplayAddress);
                    item.Transport = parsed.IsValid ? parsed.Transport : "UDP";
                }
            }
            return list;
        }
        catch
        {
            return new List<DnsNodeItem>();
        }
    }

    public void SaveCustomNodes(IEnumerable<DnsNodeItem> allNodes)
    {
        var customOnly = allNodes.Where(n => n.IsCustom).ToList();
        var json = JsonSerializer.Serialize(customOnly, JsonOptions);
        string tmp = _customNodesPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _customNodesPath, overwrite: true);
    }

    public void ExportNodesToFile(string filePath, IEnumerable<DnsNodeItem> nodes)
    {
        var json = JsonSerializer.Serialize(nodes.ToList(), JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public List<DnsNodeItem> ImportNodesFromFile(string filePath)
    {
        var json = File.ReadAllText(filePath);
        var raw = JsonSerializer.Deserialize<List<DnsNodeItem>>(json, JsonOptions) ?? new List<DnsNodeItem>();
        var valid = new List<DnsNodeItem>();

        foreach (var item in raw)
        {
            var rawAddr = !string.IsNullOrWhiteSpace(item.Endpoint) ? item.Endpoint : item.Ip;
            var parsed = ParseEndpointInput(rawAddr);
            if (!parsed.IsValid) continue;

            valid.Add(new DnsNodeItem
            {
                Id = $"custom-{Guid.NewGuid():N}",
                Name = string.IsNullOrWhiteSpace(item.Name) ? $"自定义 {parsed.Transport} ({parsed.Host})" : item.Name.Trim(),
                GroupName = string.IsNullOrWhiteSpace(item.GroupName) ? item.Name.Trim() : item.GroupName.Trim(),
                Ip = parsed.Host,
                Endpoint = (parsed.Transport is "DoH" or "DoT" or "DoQ" || parsed.Port != 53) ? parsed.NormalizedAddress : string.Empty,
                IpVersion = parsed.IpVersion,
                Transport = parsed.Transport,
                Category = "自定义",
                Isp = string.IsNullOrWhiteSpace(item.Isp) ? "自定义" : item.Isp.Trim(),
                Province = string.IsNullOrWhiteSpace(item.Province) ? "自定义" : item.Province.Trim(),
                Role = string.IsNullOrWhiteSpace(item.Role) ? "首选" : item.Role.Trim(),
                IsCustom = true
            });
        }

        return valid;
    }
}
