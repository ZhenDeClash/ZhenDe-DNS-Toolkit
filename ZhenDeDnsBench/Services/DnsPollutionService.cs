using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public enum PollutionLevel
{
    None,
    Clean,
    Warning,
    Danger
}

public record NodePollutionResult(
    string Label,
    string Detail,
    PollutionLevel Level);

public class DomainDiagnosisRow
{
    public string ProbeName { get; set; } = string.Empty;
    public string Protocol { get; set; } = "UDP/53";
    public string Endpoint { get; set; } = string.Empty;
    public string LatencyDisplay { get; set; } = "-";
    public string ResolvedIpsDisplay { get; set; } = "-";
    public string Verdict { get; set; } = "检测中";
    public string Detail { get; set; } = string.Empty;
    public PollutionLevel Level { get; set; } = PollutionLevel.None;
    public List<string> ResolvedIps { get; set; } = new();
    public bool HasRacePacket { get; set; }
}

public record DomainDiagnosisReport(
    string Domain,
    string SummaryTitle,
    string SummaryDetail,
    PollutionLevel OverallLevel,
    List<DomainDiagnosisRow> Rows);

public class DnsPollutionService
{
    private const int IP_UNICAST_IF = 31;
    private const int IPV6_UNICAST_IF = 31;

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    static DnsPollutionService()
    {
        SharedHttp.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/dns-json");
        SharedHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZhenDeDnsBench/1.3");
    }

    private record UdpMultiPacketResult(
        bool GotAny,
        int FirstRcode,
        double FirstRttMs,
        List<string> FirstIps,
        bool HasConflictingPacket,
        double SecondRttMs,
        List<string> SecondIps,
        string? Error);

    /// <summary>
    /// Fast, accurate 2-stage check for each benchmarked DNS node:
    /// 1) NXDOMAIN Ad/Typo Hijack test on random guaranteed-nonexistent .com domain
    /// 2) Cross-border UDP/53 multi-packet race + bogon/poison IP check on www.google.com
    /// </summary>
    public async Task<NodePollutionResult> CheckNodeAsync(
        IPAddress dnsServerIp,
        NetworkAdapterInfo adapter,
        int timeoutMs,
        CancellationToken ct)
    {
        bool isIpv6 = dnsServerIp.AddressFamily == AddressFamily.InterNetworkV6;
        string randomDomain = $"zd-nx-{Guid.NewGuid():N}"[..16] + ".com";

        // Stage 1: NXDOMAIN hijack check
        var nxRes = await QueryUdpWithRaceListenAsync(dnsServerIp, isIpv6, adapter, randomDomain, timeoutMs, listenExtraMs: 0, ct);
        if (nxRes.GotAny && nxRes.FirstRcode == 0 && nxRes.FirstIps.Count > 0)
        {
            return new NodePollutionResult(
                "广告劫持",
                $"查询不存在域名 {randomDomain} 竟返回伪造 IP: {string.Join(", ", nxRes.FirstIps)}（存在运营商广告/纠错劫持，不建议使用）",
                PollutionLevel.Danger);
        }

        // Stage 2: UDP/53 multi-packet race & bogon/poison detection using www.google.com
        var raceRes = await QueryUdpWithRaceListenAsync(dnsServerIp, isIpv6, adapter, "www.google.com", timeoutMs, listenExtraMs: 320, ct);

        if (raceRes.GotAny)
        {
            if (raceRes.FirstIps.Any(IsBogonOrPrivateIp))
            {
                return new NodePollutionResult(
                    "黑洞拦截",
                    $"解析 www.google.com 返回黑洞/私有地址: {string.Join(", ", raceRes.FirstIps)}",
                    PollutionLevel.Danger);
            }

            if (raceRes.HasConflictingPacket)
            {
                return new NodePollutionResult(
                    "抢答污染",
                    $"捕获到 UDP/53 多包抢答污染！伪造首包: {string.Join(",", raceRes.FirstIps)} ({raceRes.FirstRttMs:0}ms) ≠ 后续真实包: {string.Join(",", raceRes.SecondIps)} ({raceRes.SecondRttMs:0}ms)",
                    PollutionLevel.Warning);
            }

            if (raceRes.FirstIps.Count > 0 && !raceRes.FirstIps.All(IsKnownGoogleIpv4))
            {
                return new NodePollutionResult(
                    "无劫持(跨境污染)",
                    $"不存在域名检测纯净（无广告劫持）；但跨境查询 www.google.com 返回非常规 IP ({string.Join(", ", raceRes.FirstIps)})，存在国内直连常见跨境 UDP/53 污染",
                    PollutionLevel.Warning);
            }

            return new NodePollutionResult(
                "纯净",
                $"NXDOMAIN 无劫持，且 www.google.com 解析正常 ({string.Join(", ", raceRes.FirstIps)})，未捕获多包抢答",
                PollutionLevel.Clean);
        }

        if (nxRes.GotAny && nxRes.FirstRcode == 3)
        {
            return new NodePollutionResult(
                "无劫持",
                $"NXDOMAIN 检测通过（诚实返回无此域名）；跨境探测包超时",
                PollutionLevel.Clean);
        }

        return new NodePollutionResult(
            "待复核",
            "污染探测请求超时，未能完成完整校验",
            PollutionLevel.None);
    }

    /// <summary>
    /// Full single-domain diagnosis comparing current adapter DNS, encrypted DoH baselines (AliDNS & DNSPod),
    /// domestic UDP/53 resolvers, and overseas UDP/53 resolvers with multi-packet race capture.
    /// </summary>
    public async Task<DomainDiagnosisReport> DiagnoseDomainAsync(
        string rawDomain,
        NetworkAdapterInfo? adapter,
        CancellationToken ct)
    {
        string domain = CleanDomain(rawDomain);
        var tasks = new List<Task<DomainDiagnosisRow>>();

        // 1. Current Adapter Primary IPv4 DNS
        if (adapter != null && adapter.CurrentIpv4Dns.Count > 0 && IPAddress.TryParse(adapter.CurrentIpv4Dns[0], out var curDns))
        {
            tasks.Add(ProbeUdpAsync($"当前网卡 DNS ({adapter.Name})", curDns, adapter, domain, ct));
        }

        // 2. Encrypted DoH Baselines (Accessible reliably inside China over HTTPS)
        tasks.Add(ProbeDohJsonAsync("阿里云 DoH (加密基准)", "https://223.5.5.5/resolve", domain, ct));
        tasks.Add(ProbeDohJsonAsync("腾讯云 DNSPod DoH (加密基准)", "https://doh.pub/resolve", domain, ct));

        // 3. Domestic Public UDP/53
        tasks.Add(ProbeUdpAsync("阿里云 DNS", IPAddress.Parse("223.5.5.5"), adapter, domain, ct));
        tasks.Add(ProbeUdpAsync("DNSPod DNS", IPAddress.Parse("119.29.29.29"), adapter, domain, ct));
        tasks.Add(ProbeUdpAsync("字节跳动 DNS", IPAddress.Parse("180.184.1.1"), adapter, domain, ct));
        tasks.Add(ProbeUdpAsync("114DNS", IPAddress.Parse("114.114.114.114"), adapter, domain, ct));

        // 4. Overseas Public UDP/53 (Best for catching GFW multi-packet race!)
        tasks.Add(ProbeUdpAsync("Google DNS (海外)", IPAddress.Parse("8.8.8.8"), adapter, domain, ct));
        tasks.Add(ProbeUdpAsync("Cloudflare DNS (海外)", IPAddress.Parse("1.0.0.1"), adapter, domain, ct));
        tasks.Add(ProbeUdpAsync("Quad9 DNS (海外)", IPAddress.Parse("9.9.9.9"), adapter, domain, ct));

        var rows = (await Task.WhenAll(tasks)).ToList();

        // Cross-check UDP rows against DoH baseline prefixes & race captures
        var dohIps = rows
            .Where(r => r.Protocol.StartsWith("DoH") && r.ResolvedIps.Count > 0)
            .SelectMany(r => r.ResolvedIps)
            .Distinct()
            .ToList();

        bool anyRace = rows.Any(r => r.HasRacePacket);
        bool anyBogon = rows.Any(r => r.Level == PollutionLevel.Danger);
        bool looksLikeRandomNxTest = domain.StartsWith("zd-nx-", StringComparison.OrdinalIgnoreCase) || domain.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);

        if (looksLikeRandomNxTest)
        {
            var hijacked = rows.Where(r => r.ResolvedIps.Count > 0).ToList();
            if (hijacked.Count > 0)
            {
                foreach (var h in hijacked)
                {
                    h.Verdict = "广告劫持";
                    h.Level = PollutionLevel.Danger;
                    h.Detail = $"不存在的随机域名竟返回 IP：{h.ResolvedIpsDisplay}";
                }
                return new DomainDiagnosisReport(
                    domain,
                    $"检测到域名劫持（{hijacked.Count} 个节点异常返回 IP）",
                    "随机生成的不存在域名本应返回 NXDOMAIN，但部分节点强行返回了伪造地址，说明存在广告/纠错劫持。",
                    PollutionLevel.Danger,
                    rows);
            }
            return new DomainDiagnosisReport(
                domain,
                "NXDOMAIN 检测纯净（未发现广告劫持）",
                "所有响应节点均诚实返回 NXDOMAIN（无此域名），未发现本地运营商劫持行为。",
                PollutionLevel.Clean,
                rows);
        }

        // Cross-check UDP rows against encrypted DoH baseline whenever race pollution or domain mismatch is detected
        if (anyRace && dohIps.Count > 0)
        {
            var dohSlash12 = dohIps.Select(GetSlash12Prefix).ToHashSet();
            foreach (var r in rows.Where(r => !r.Protocol.StartsWith("DoH") && !r.HasRacePacket && r.ResolvedIps.Count > 0 && r.Level == PollutionLevel.Clean))
            {
                bool matchesDoh = r.ResolvedIps.Any(ip => dohSlash12.Contains(GetSlash12Prefix(ip)));
                if (!matchesDoh)
                {
                    r.Verdict = "疑似污染 IP";
                    r.Level = PollutionLevel.Warning;
                    r.Detail = $"返回 IP ({r.ResolvedIpsDisplay}) 与加密 DoH 基准 ({string.Join(", ", dohIps.Take(3))}) 网段不符，且同域名已捕获抢答污染。";
                }
            }
        }

        // Check consistency between current adapter DNS and DoH
        var adapterRow = rows.FirstOrDefault(r => r.ProbeName.StartsWith("当前网卡"));
        if (anyRace)
        {
            var raceCount = rows.Count(r => r.HasRacePacket);
            return new DomainDiagnosisReport(
                domain,
                $"实锤存在 UDP/53 抢答污染（{raceCount} 个探针捕获到冲突双包）",
                "同一 UDP 查询事务收到多个解析 IP 互不相同的响应包（先到的伪造包与后到的真实服务器响应冲突），说明网络路径对 53 端口存在明文 DNS 污染。",
                PollutionLevel.Danger,
                rows);
        }

        if (anyBogon)
        {
            return new DomainDiagnosisReport(
                domain,
                "检测到黑洞 / 私有 IP 劫持",
                "部分 DNS 返回了 0.0.0.0、127.x 或内网保留段 IP，该域名可能被本地规则、路由器或防火墙拦截/劫持。",
                PollutionLevel.Danger,
                rows);
        }

        // Check if overseas UDP returned completely different /16 compared to known Google ranges when querying google
        if (domain.Contains("google.com", StringComparison.OrdinalIgnoreCase))
        {
            var suspect = rows.Where(r => r.ResolvedIps.Count > 0 && !r.ResolvedIps.All(IsKnownGoogleIpv4)).ToList();
            if (suspect.Count > 0)
            {
                foreach (var s in suspect)
                {
                    if (s.Level == PollutionLevel.Clean)
                    {
                        s.Verdict = "疑似污染 IP";
                        s.Level = PollutionLevel.Warning;
                        s.Detail = $"返回的 IP ({s.ResolvedIpsDisplay}) 不属于 Google 常规官方网段，疑似被污染。";
                    }
                }
                return new DomainDiagnosisReport(
                    domain,
                    $"检测到疑似 DNS 污染（{suspect.Count} 个节点返回非常规 IP）",
                    "查询该域名返回的 IP 偏离目标服务商常规网段，建议对照下方加密 DoH 与各节点返回结果确认。",
                    PollutionLevel.Warning,
                    rows);
            }
        }

        // Compare distinct /8 or /16 divergence between UDP & DoH
        if (adapterRow != null && adapterRow.ResolvedIps.Count > 0 && dohIps.Count > 0)
        {
            var dohPrefixes = dohIps.Select(GetSlash16Prefix).ToHashSet();
            bool sharesPrefix = adapterRow.ResolvedIps.Any(ip => dohPrefixes.Contains(GetSlash16Prefix(ip)));
            if (!sharesPrefix)
            {
                return new DomainDiagnosisReport(
                    domain,
                    "解析正常（当前 DNS 与加密 DoH 命中不同 CDN 节点）",
                    "未检测到抢答污染或黑洞劫持；不同 DNS 可能会根据运营商线路调度至不同的合法 CDN 机房 IP，属正常现象。",
                    PollutionLevel.Clean,
                    rows);
            }
        }

        return new DomainDiagnosisReport(
            domain,
            "解析纯净：未检测到 DNS 污染或劫持",
            "UDP/53 各探针与加密 DoH 基准均未发现多包抢答、黑洞地址或异常劫持特征。",
            PollutionLevel.Clean,
            rows);
    }

    private async Task<DomainDiagnosisRow> ProbeUdpAsync(
        string name,
        IPAddress dnsIp,
        NetworkAdapterInfo? adapter,
        string domain,
        CancellationToken ct)
    {
        var row = new DomainDiagnosisRow
        {
            ProbeName = name,
            Protocol = "UDP/53",
            Endpoint = dnsIp.ToString()
        };

        var res = await QueryUdpWithRaceListenAsync(dnsIp, dnsIp.AddressFamily == AddressFamily.InterNetworkV6, adapter, domain, timeoutMs: 1800, listenExtraMs: 380, ct);

        if (!res.GotAny)
        {
            row.Verdict = "超时";
            row.Level = PollutionLevel.None;
            row.Detail = res.Error ?? "请求超时";
            return row;
        }

        row.LatencyDisplay = $"{res.FirstRttMs:0.0} ms";
        row.ResolvedIps = res.FirstIps;

        if (res.FirstRcode == 3)
        {
            row.ResolvedIpsDisplay = "(NXDOMAIN 无此域名)";
            row.Verdict = "NXDOMAIN";
            row.Level = PollutionLevel.Clean;
            row.Detail = "服务器返回 RCODE=3 (NXDOMAIN)";
            return row;
        }

        if (res.FirstRcode != 0)
        {
            row.ResolvedIpsDisplay = $"(RCODE={res.FirstRcode})";
            row.Verdict = "解析错误";
            row.Level = PollutionLevel.Warning;
            row.Detail = res.Error ?? $"DNS 返回错误码 {res.FirstRcode}";
            return row;
        }

        if (res.HasConflictingPacket)
        {
            row.HasRacePacket = true;
            row.ResolvedIpsDisplay = $"首包: {string.Join(", ", res.FirstIps)}  |  后续包: {string.Join(", ", res.SecondIps)}";
            row.Verdict = "多包抢答污染";
            row.Level = PollutionLevel.Danger;
            row.Detail = $"伪造首包 {res.FirstRttMs:0.0}ms ({string.Join(",", res.FirstIps)}) 与真实后续包 {res.SecondRttMs:0.0}ms ({string.Join(",", res.SecondIps)}) 冲突！";
            return row;
        }

        row.ResolvedIpsDisplay = res.FirstIps.Count > 0 ? string.Join(", ", res.FirstIps) : "(无 A 记录)";

        if (res.FirstIps.Any(IsBogonOrPrivateIp))
        {
            row.Verdict = "黑洞/私有IP";
            row.Level = PollutionLevel.Danger;
            row.Detail = "返回了 0.0.0.0 / 127.x / 局域网保留 IP，存在劫持或拦截。";
            return row;
        }

        row.Verdict = "正常";
        row.Level = PollutionLevel.Clean;
        row.Detail = $"单包干净响应，耗时 {res.FirstRttMs:0.0} ms";
        return row;
    }

    private async Task<DomainDiagnosisRow> ProbeDohJsonAsync(
        string name,
        string baseUrl,
        string domain,
        CancellationToken ct)
    {
        var row = new DomainDiagnosisRow
        {
            ProbeName = name,
            Protocol = "DoH (HTTPS)",
            Endpoint = baseUrl.Replace("https://", "")
        };

        try
        {
            var url = $"{baseUrl}?name={Uri.EscapeDataString(domain)}&type=A";
            var sw = Stopwatch.StartNew();
            using var resp = await SharedHttp.GetAsync(url, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            sw.Stop();

            row.LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms";

            if (!resp.IsSuccessStatusCode)
            {
                row.Verdict = $"HTTP {(int)resp.StatusCode}";
                row.Level = PollutionLevel.Warning;
                row.Detail = "DoH 接口响应异常";
                return row;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            int status = root.TryGetProperty("Status", out var stEl) ? stEl.GetInt32() : 0;

            var ips = new List<string>();
            if (root.TryGetProperty("Answer", out var ansEl) && ansEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ansEl.EnumerateArray())
                {
                    int type = item.TryGetProperty("type", out var tEl) ? tEl.GetInt32() : 0;
                    if (type == 1 && item.TryGetProperty("data", out var dEl))
                    {
                        var val = dEl.GetString();
                        if (!string.IsNullOrWhiteSpace(val) && IPAddress.TryParse(val, out _) && !ips.Contains(val))
                            ips.Add(val);
                    }
                }
            }

            row.ResolvedIps = ips;
            if (status == 3)
            {
                row.ResolvedIpsDisplay = "(NXDOMAIN 无此域名)";
                row.Verdict = "NXDOMAIN";
                row.Level = PollutionLevel.Clean;
                row.Detail = "加密 DoH 返回 NXDOMAIN";
            }
            else if (ips.Any(IsBogonOrPrivateIp))
            {
                row.ResolvedIpsDisplay = string.Join(", ", ips);
                row.Verdict = "黑洞/私有IP";
                row.Level = PollutionLevel.Danger;
                row.Detail = "DoH 返回异常私有/黑洞地址";
            }
            else
            {
                row.ResolvedIpsDisplay = ips.Count > 0 ? string.Join(", ", ips) : "(无 A 记录)";
                row.Verdict = "加密基准正常";
                row.Level = PollutionLevel.Clean;
                row.Detail = "通过 HTTPS 加密通道解析，可免受本地 UDP/53 链路篡改";
            }
        }
        catch (Exception ex)
        {
            row.Verdict = "连接失败";
            row.Level = PollutionLevel.None;
            row.Detail = ex.Message;
        }

        return row;
    }

    private static async Task<UdpMultiPacketResult> QueryUdpWithRaceListenAsync(
        IPAddress dnsServerIp,
        bool isIpv6,
        NetworkAdapterInfo? adapter,
        string domain,
        int timeoutMs,
        int listenExtraMs,
        CancellationToken ct)
    {
        using var socket = new Socket(
            isIpv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);

        try
        {
            if (adapter != null)
            {
                if (!isIpv6)
                {
                    if (adapter.Ipv4InterfaceIndex > 0)
                    {
                        try
                        {
                            socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IP_UNICAST_IF, IPAddress.HostToNetworkOrder(adapter.Ipv4InterfaceIndex));
                        }
                        catch { }
                    }
                    if (adapter.PrimaryIpv4 != null)
                        socket.Bind(new IPEndPoint(adapter.PrimaryIpv4, 0));
                }
                else
                {
                    if (adapter.Ipv6InterfaceIndex > 0)
                    {
                        try
                        {
                            socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)IPV6_UNICAST_IF, adapter.Ipv6InterfaceIndex);
                        }
                        catch { }
                    }
                    if (adapter.PrimaryIpv6 != null)
                        socket.Bind(new IPEndPoint(adapter.PrimaryIpv6, 0));
                }
            }

            var (packet, txId) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
            var remoteEp = new IPEndPoint(dnsServerIp, 53);
            var buf = new byte[1024];

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            var sw = Stopwatch.StartNew();
            await socket.SendToAsync(packet, SocketFlags.None, remoteEp, timeoutCts.Token);

            var recv1 = await socket.ReceiveFromAsync(buf, SocketFlags.None, remoteEp, timeoutCts.Token);
            double rtt1 = sw.Elapsed.TotalMilliseconds;
            var parsed1 = DnsPacketBuilder.ParseFullResponse(buf, recv1.ReceivedBytes, txId);
            if (!parsed1.IsValid)
            {
                return new UdpMultiPacketResult(false, -1, 0, new(), false, 0, new(), parsed1.ErrorReason);
            }

            // Optionally keep listening briefly on the SAME socket to catch secondary real packet after a forged GFW race packet!
            bool hasConflict = false;
            double rtt2 = 0;
            var secondIps = new List<string>();

            if (listenExtraMs > 0 && parsed1.Rcode == 0 && parsed1.ResolvedIps.Count > 0)
            {
                using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                raceCts.CancelAfter(listenExtraMs);

                try
                {
                    var recv2 = await socket.ReceiveFromAsync(buf, SocketFlags.None, remoteEp, raceCts.Token);
                    rtt2 = sw.Elapsed.TotalMilliseconds;
                    var parsed2 = DnsPacketBuilder.ParseFullResponse(buf, recv2.ReceivedBytes, txId);
                    if (parsed2.IsValid && parsed2.Rcode == 0 && parsed2.ResolvedIps.Count > 0)
                    {
                        var set1 = parsed1.ResolvedIps.ToHashSet();
                        var set2 = parsed2.ResolvedIps.ToHashSet();
                        if (!set1.SetEquals(set2))
                        {
                            hasConflict = true;
                            secondIps = parsed2.ResolvedIps;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal: no second competing packet arrived -> clean single response
                }
                catch { }
            }

            return new UdpMultiPacketResult(true, parsed1.Rcode, rtt1, parsed1.ResolvedIps, hasConflict, rtt2, secondIps, parsed1.ErrorReason);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UdpMultiPacketResult(false, -1, 0, new(), false, 0, new(), "超时");
        }
        catch (Exception ex)
        {
            return new UdpMultiPacketResult(false, -1, 0, new(), false, 0, new(), ex.Message);
        }
    }

    public static bool IsBogonOrPrivateIp(string ipStr)
    {
        if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = ip.GetAddressBytes();
        if (b[0] == 0) return true;                                  // 0.0.0.0/8
        if (b[0] == 10) return true;                                 // 10.0.0.0/8
        if (b[0] == 127) return true;                                // 127.0.0.0/8
        if (b[0] == 169 && b[1] == 254) return true;                 // 169.254.0.0/16
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;    // 172.16.0.0/12
        if (b[0] == 192 && b[1] == 168) return true;                 // 192.168.0.0/16
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;   // 100.64.0.0/10 CGNAT
        if (b[0] >= 224) return true;                                // Multicast / Reserved
        return false;
    }

    private static bool IsKnownGoogleIpv4(string ipStr)
    {
        if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var b = ip.GetAddressBytes();
        return (b[0] == 142 && (b[1] == 250 || b[1] == 251)) ||
               (b[0] == 172 && (b[1] == 217 || b[1] == 253)) ||
               (b[0] == 216 && b[1] == 58) ||
               (b[0] == 74 && b[1] == 125) ||
               (b[0] == 64 && b[1] == 233) ||
               (b[0] == 209 && b[1] == 85) ||
               (b[0] == 108 && b[1] == 177) ||
               (b[0] == 173 && b[1] == 194) ||
               (b[0] == 192 && b[1] == 178);
    }

    private static string GetSlash16Prefix(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : ip;
    }

    private static string GetSlash12Prefix(string ip)
    {
        var parts = ip.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[1], out int b1))
            return $"{parts[0]}.{b1 & 0xF0}";
        return ip;
    }

    private static string CleanDomain(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        int slash = s.IndexOf('/');
        if (slash >= 0) s = s[..slash];
        int colon = s.IndexOf(':');
        if (colon >= 0) s = s[..colon];
        return s.Trim().TrimEnd('.');
    }
}
