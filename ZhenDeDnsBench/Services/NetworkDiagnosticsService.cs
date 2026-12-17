#pragma warning disable CA2252
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public class DiagnosticCheckItem
{
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string StatusText { get; set; } = "检测中";
    public string LatencyDisplay { get; set; } = "-";
    public string Detail { get; set; } = string.Empty;
    public PollutionLevel Level { get; set; } = PollutionLevel.None;
    public string? RepairActionKey { get; set; }
    public bool CanRepair => !string.IsNullOrWhiteSpace(RepairActionKey);
}

public record NetworkDiagnosticReport(
    string AdapterTitle,
    string SummaryTitle,
    string SummaryDetail,
    PollutionLevel OverallLevel,
    bool HasDeadSystemProxy,
    List<DiagnosticCheckItem> Items,
    string PlainTextReport);

public class NetworkDiagnosticsService
{
    private readonly BootstrapDnsResolver _bootstrapResolver = new();

    public async Task<NetworkDiagnosticReport> RunDiagnosticsAsync(
        NetworkAdapterInfo? adapter,
        BenchmarkOptions options,
        CancellationToken ct)
    {
        var items = new List<DiagnosticCheckItem>();
        bool hasDeadProxy = false;

        // ==================== Part 1: 8-Point Disconnect Check (断网全面检查) ====================
        // 1. 网络硬件配置
        items.Add(CheckNetworkHardware(adapter));

        // 2. 网络连接配置 (IP / 掩码 / 网关 / APIPA)
        items.Add(CheckNetworkConnectionConfig(adapter));

        // 3. DHCP 服务状态
        items.Add(CheckWindowsService("断网检查", "DHCP 服务", "Dhcp", "负责自动分配本机 IP 地址与默认网关"));

        // 4. DNS 服务状态 + 当前 DNS 实测
        items.Add(await CheckDnsServiceAndReachabilityAsync(adapter, ct));

        // 5. HOSTS 文件检查
        items.Add(CheckHostsFile());

        // 6. LSP / Winsock 协议检查
        items.Add(CheckWinsockLsp());

        // 7. IE / 系统代理检查 (实测代理端口是否存活！)
        var (proxyItem, deadProxy) = await CheckSystemProxyAsync(adapter, ct);
        hasDeadProxy = deadProxy;
        items.Add(proxyItem);

        // 8. 环境变量检查 (PATH 系统目录 + 代理环境变量)
        items.Add(await CheckEnvironmentVariablesAsync(ct));

        // ==================== Part 2: 链路与 Bootstrap 诊断 ====================
        if (adapter != null)
        {
            items.Add(await CheckGatewayAsync(adapter, ct));
            items.Add(await CheckIpv4InternetAsync(adapter, ct));
            items.Add(await CheckIpv6InternetAsync(adapter, ct));
            items.Add(await CheckBootstrapDnsAsync(adapter, options, ct));
        }

        // ==================== Part 3: QUIC / DoQ 专项自检 ====================
        items.Add(CheckQuicEnvironment());
        if (adapter != null)
        {
            items.Add(await CheckDotBaselineAsync(adapter, options, ct));
            items.Add(await CheckDoqEndpointAsync("国内 DoQ 实测 (阿里云)", "dns.alidns.com", 853, adapter, options, ct));
            items.Add(await CheckDoqEndpointAsync("海外 DoQ 实测 (AdGuard)", "dns.adguard-dns.com", 853, adapter, options, ct));
        }

        return BuildReport(adapter?.DisplayTitle ?? "未检测到网卡", hasDeadProxy, items);
    }

    public static bool DisableSystemProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
            if (key == null) return false;
            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            // Notify WinINet that proxy settings changed
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); // INTERNET_OPTION_SETTINGS_CHANGED
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); // INTERNET_OPTION_REFRESH
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool FlushSystemDnsCache()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ipconfig",
                Arguments = "/flushdns",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    #region 8-Point Disconnect Checks

    private static DiagnosticCheckItem CheckNetworkHardware(NetworkAdapterInfo? adapter)
    {
        var allNics = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToList();

        if (allNics.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络硬件配置",
                StatusText = "未检测到网卡",
                Level = PollutionLevel.Danger,
                Detail = "系统未检测到任何物理或虚拟网卡，请检查设备管理器中网卡驱动是否正常启用。"
            };
        }

        if (adapter == null || !adapter.IsUp)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络硬件配置",
                StatusText = "未连接",
                Level = PollutionLevel.Danger,
                Detail = adapter == null
                    ? "当前未选中活跃网络设备，请检查网线是否插好或 Wi-Fi 是否已开启。"
                    : $"设备 [{adapter.Name}] ({adapter.Description}) 处于断开状态，请检查网线、Wi-Fi 开关或路由器。"
            };
        }

        string wifi = string.IsNullOrWhiteSpace(adapter.WifiSsid) ? "" : $" · Wi-Fi: {adapter.WifiSsid}";
        return new DiagnosticCheckItem
        {
            Category = "断网检查",
            Name = "网络硬件配置",
            StatusText = "正常",
            Level = PollutionLevel.Clean,
            Detail = $"[{adapter.Name}] ({adapter.Description}) 已启用并连接，速率 {adapter.LinkSpeedDisplay}{wifi}。"
        };
    }

    private static DiagnosticCheckItem CheckNetworkConnectionConfig(NetworkAdapterInfo? adapter)
    {
        if (adapter == null || !adapter.IsUp)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络连接配置",
                StatusText = "异常",
                Level = PollutionLevel.Danger,
                Detail = "网卡未连接，无法获取有效的 IPv4/IPv6 连接配置。"
            };
        }

        if (adapter.PrimaryIpv4 == null)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络连接配置",
                StatusText = "无 IPv4 地址",
                Level = PollutionLevel.Danger,
                RepairActionKey = RepairActions.RenewIpDhcp,
                Detail = "当前网卡未获取到 IPv4 地址，可尝试通过 DHCP 重新续约 IP，或检查路由器 DHCP 设置。"
            };
        }

        string ip = adapter.PrimaryIpv4.ToString();
        if (ip.StartsWith("169.254."))
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络连接配置",
                StatusText = "APIPA 异常",
                Level = PollutionLevel.Danger,
                RepairActionKey = RepairActions.RenewIpDhcp,
                Detail = $"当前分配到自保留地址 {ip}，说明无法从路由器 DHCP 获取有效局域网 IP，可点击“修复”重新续约 IP。"
            };
        }

        if (adapter.Ipv4Gateways.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "网络连接配置",
                StatusText = "缺少默认网关",
                Level = PollutionLevel.Warning,
                Detail = $"已分配 IP {ip}（掩码 {adapter.SubnetMask}），但未配置默认网关，可能无法访问外部互联网。"
            };
        }

        return new DiagnosticCheckItem
        {
            Category = "断网检查",
            Name = "网络连接配置",
            StatusText = "正常",
            Level = PollutionLevel.Clean,
            Detail = $"IP: {ip} / 掩码: {adapter.SubnetMask} / 网关: {adapter.Ipv4GatewayDisplay} / MTU: {(adapter.Mtu > 0 ? adapter.Mtu.ToString() : "默认")}。"
        };
    }

    private static DiagnosticCheckItem CheckWindowsService(string category, string displayName, string serviceName, string purpose)
    {
        var state = QueryWindowsServiceState(serviceName);
        if (state == ServiceRunningState.Running)
        {
            return new DiagnosticCheckItem
            {
                Category = category,
                Name = displayName,
                StatusText = "运行中",
                Level = PollutionLevel.Clean,
                Detail = $"系统服务 {serviceName} 正在正常运行（{purpose}）。"
            };
        }

        if (state == ServiceRunningState.Stopped)
        {
            return new DiagnosticCheckItem
            {
                Category = category,
                Name = displayName,
                StatusText = "已停止",
                Level = PollutionLevel.Danger,
                RepairActionKey = serviceName.Equals("Dhcp", StringComparison.OrdinalIgnoreCase)
                    ? RepairActions.StartDhcpService
                    : RepairActions.StartDnsService,
                Detail = $"系统服务 {serviceName} 当前未运行！可点击“修复”立即设为自动并启动（{purpose}）。"
            };
        }

        return new DiagnosticCheckItem
        {
            Category = category,
            Name = displayName,
            StatusText = "状态未知",
            Level = PollutionLevel.Warning,
            Detail = $"无法查询系统服务 {serviceName} 状态（可能受权限策略限制）。"
        };
    }

    private static async Task<DiagnosticCheckItem> CheckDnsServiceAndReachabilityAsync(NetworkAdapterInfo? adapter, CancellationToken ct)
    {
        var svcState = QueryWindowsServiceState("Dnscache");
        if (svcState == ServiceRunningState.Stopped)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "DNS 服务",
                StatusText = "服务已停止",
                Level = PollutionLevel.Danger,
                RepairActionKey = RepairActions.StartDnsService,
                Detail = "Windows DNS Client (Dnscache) 服务已停止，可点击“修复”立即启动该服务。"
            };
        }

        if (adapter == null || adapter.CurrentIpv4Dns.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "DNS 服务",
                StatusText = "未配置 DNS",
                Level = PollutionLevel.Warning,
                RepairActionKey = RepairActions.ResetDnsFallback,
                Detail = "Dnscache 服务正常，但当前网卡未检测到 IPv4 DNS 服务器地址，可点击“修复”写入公共 DNS。"
            };
        }

        string primary = adapter.CurrentIpv4Dns[0];
        if (!IPAddress.TryParse(primary, out var dnsIp))
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "DNS 服务",
                StatusText = "配置异常",
                Level = PollutionLevel.Danger,
                Detail = $"当前网卡 DNS 地址格式异常：{primary}"
            };
        }

        var sw = Stopwatch.StartNew();
        bool ok = await QuerySingleBootstrapAsync(dnsIp, adapter, ct);
        sw.Stop();

        if (ok)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "DNS 服务",
                StatusText = "正常",
                LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms",
                Level = PollutionLevel.Clean,
                Detail = $"Dnscache 服务运行正常，当前网卡首选 DNS ({primary}) 实测解析畅通。"
            };
        }

        return new DiagnosticCheckItem
        {
            Category = "断网检查",
            Name = "DNS 服务",
            StatusText = "当前DNS超时",
            Level = PollutionLevel.Danger,
            RepairActionKey = RepairActions.ResetDnsFallback,
            Detail = $"Dnscache 服务已启动，但当前网卡首选 DNS ({primary}) 无响应！可点击“修复”切换为稳定公共 DNS（223.5.5.5 / 119.29.29.29）。"
        };
    }

    private static DiagnosticCheckItem CheckHostsFile()
    {
        string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
        try
        {
            if (!File.Exists(hostsPath))
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "HOSTS 文件",
                    StatusText = "文件缺失",
                    Level = PollutionLevel.Warning,
                    Detail = $"未找到 {hostsPath}（不影响大多数上网，但部分本地映射可能失效）。"
                };
            }

            var lines = File.ReadAllLines(hostsPath);
            int activeRules = 0;
            var suspicious = new List<string>();
            string[] coreDomains = { "baidu.com", "qq.com", "taobao.com", "microsoft.com", "windowsupdate.com", "github.com", "bing.com" };

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                int commentIdx = line.IndexOf('#');
                if (commentIdx >= 0) line = line[..commentIdx].Trim();
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                activeRules++;
                string ip = parts[0];
                for (int i = 1; i < parts.Length; i++)
                {
                    string host = parts[i].ToLowerInvariant();
                    if (host == "localhost") continue;
                    if ((ip is "0.0.0.0" or "127.0.0.1") && coreDomains.Any(d => host.EndsWith(d)))
                    {
                        suspicious.Add($"{host}->{ip}");
                    }
                }
            }

            if (suspicious.Count > 0)
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "HOSTS 文件",
                    StatusText = "疑似屏蔽/劫持",
                    Level = PollutionLevel.Warning,
                    RepairActionKey = RepairActions.RestoreHosts,
                    Detail = $"发现 {activeRules} 条有效规则，其中包含常见网站指向本地/黑洞：{string.Join("、", suspicious.Take(5))}，点击“修复”可先备份再还原默认 HOSTS。"
                };
            }

            if (activeRules > 200)
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "HOSTS 文件",
                    StatusText = $"规则较多({activeRules}条)",
                    Level = PollutionLevel.Warning,
                    Detail = $"hosts 文件包含 {activeRules} 条自定义映射，如遇到特定网站打不开可排查是否被 hosts 覆盖。"
                };
            }

            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "HOSTS 文件",
                StatusText = "正常",
                Level = PollutionLevel.Clean,
                Detail = activeRules == 0
                    ? "hosts 文件为默认纯净状态，无自定义劫持条目。"
                    : $"hosts 文件正常（含 {activeRules} 条有效条目，未发现常见网站异常屏蔽）。"
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "HOSTS 文件",
                StatusText = "读取受限",
                Level = PollutionLevel.Warning,
                Detail = $"读取 hosts 文件失败：{ex.Message}"
            };
        }
    }

    private static DiagnosticCheckItem CheckWinsockLsp()
    {
        try
        {
            using var catalog = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinSock2\Parameters\Protocol_Catalog9\Catalog_Entries64")
                               ?? Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinSock2\Parameters\Protocol_Catalog9\Catalog_Entries");

            if (catalog == null)
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "LSP / Winsock 协议",
                    StatusText = "目录缺失",
                    Level = PollutionLevel.Danger,
                    RepairActionKey = RepairActions.ResetWinsockAndTcpIp,
                    Detail = "未找到 WinSock2 Protocol_Catalog9 注册表项，协议栈可能已损坏，可点击“修复”重置 Winsock。"
                };
            }

            var subNames = catalog.GetSubKeyNames();
            var thirdPartyDlls = new List<string>();
            var missingDlls = new List<string>();

            foreach (var sub in subNames)
            {
                using var entry = catalog.OpenSubKey(sub);
                if (entry?.GetValue("PackedCatalogItem") is byte[] bytes && bytes.Length >= 260)
                {
                    // First 260 bytes of PackedCatalogItem is ANSI/ASCII path to provider DLL
                    int zero = Array.IndexOf(bytes, (byte)0, 0, Math.Min(260, bytes.Length));
                    int len = zero >= 0 ? zero : 260;
                    string dllPath = Encoding.ASCII.GetString(bytes, 0, len).Trim();
                    if (string.IsNullOrEmpty(dllPath)) continue;

                    string expanded = Environment.ExpandEnvironmentVariables(dllPath);
                    string lower = expanded.ToLowerInvariant();

                    if (!File.Exists(expanded))
                    {
                        missingDlls.Add(Path.GetFileName(expanded));
                    }
                    else if (!IsMicrosoftSystemWinsockDll(expanded, lower))
                    {
                        string fn = Path.GetFileName(expanded);
                        if (!thirdPartyDlls.Contains(fn, StringComparer.OrdinalIgnoreCase))
                            thirdPartyDlls.Add(fn);
                    }
                }
            }

            if (missingDlls.Count > 0)
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "LSP / Winsock 协议",
                    StatusText = "残留损坏项",
                    Level = PollutionLevel.Danger,
                    RepairActionKey = RepairActions.ResetWinsockAndTcpIp,
                    Detail = $"发现失效 LSP 模块引用（文件已不存在）：{string.Join("、", missingDlls)}，会导致断网，点击“修复”执行 Winsock 重置。"
                };
            }

            if (thirdPartyDlls.Count > 0)
            {
                return new DiagnosticCheckItem
                {
                    Category = "断网检查",
                    Name = "LSP / Winsock 协议",
                    StatusText = $"含第三方项({thirdPartyDlls.Count})",
                    Level = PollutionLevel.Warning,
                    Detail = $"Winsock 共 {subNames.Length} 项，检测到非系统默认模块：{string.Join("、", thirdPartyDlls.Take(4))}（可能为加速器/安全软件驱动）。"
                };
            }

            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "LSP / Winsock 协议",
                StatusText = "正常",
                Level = PollutionLevel.Clean,
                Detail = $"Winsock2 协议目录完整（共 {subNames.Length} 项），未发现异常第三方 LSP 劫持或失效残留。"
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "LSP / Winsock 协议",
                StatusText = "检测受限",
                Level = PollutionLevel.None,
                Detail = $"检查 WinSock2 注册表失败：{ex.Message}"
            };
        }
    }

    private static async Task<(DiagnosticCheckItem Item, bool IsDeadProxy)> CheckSystemProxyAsync(NetworkAdapterInfo? adapter, CancellationToken ct)
    {
        bool proxyEnabled = false;
        string proxyServer = string.Empty;
        string autoConfigUrl = string.Empty;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key != null)
            {
                proxyEnabled = key.GetValue("ProxyEnable") is int v && v == 1;
                proxyServer = key.GetValue("ProxyServer") as string ?? string.Empty;
                autoConfigUrl = key.GetValue("AutoConfigURL") as string ?? string.Empty;
            }
        }
        catch { }

        if (!proxyEnabled)
        {
            string vpnNote = adapter?.IsVpn == true
                ? $"未开启 IE 系统代理；注意当前选中了 VPN/TUN 网卡 [{adapter.Name}]。"
                : (string.IsNullOrWhiteSpace(autoConfigUrl)
                    ? "系统代理（IE 代理）未开启，处于直连状态。"
                    : $"系统手动代理未开启，但配置了 PAC 自动脚本：{autoConfigUrl}");

            return (new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "IE / 系统代理",
                StatusText = adapter?.IsVpn == true ? "VPN 隧道模式" : "未开启(直连)",
                Level = adapter?.IsVpn == true ? PollutionLevel.Warning : PollutionLevel.Clean,
                Detail = vpnNote
            }, false);
        }

        // Proxy is enabled: actually test if the proxy host:port is reachable!
        var (host, port) = ParseProxyHostPort(proxyServer);
        if (string.IsNullOrEmpty(host) || port <= 0)
        {
            return (new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "IE / 系统代理",
                StatusText = "配置格式异常",
                Level = PollutionLevel.Danger,
                RepairActionKey = RepairActions.FixDeadProxy,
                Detail = $"系统代理已开启，但地址格式异常 ({proxyServer})，会导致浏览器无法上网！可点击“修复”一键关闭。"
            }, true);
        }

        bool alive = await ProbeTcpPortAliveAsync(host, port, 1200, ct);
        if (!alive)
        {
            return (new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "IE / 系统代理",
                StatusText = "代理失效(致断网)",
                Level = PollutionLevel.Danger,
                RepairActionKey = RepairActions.FixDeadProxy,
                Detail = $"系统代理指向 {host}:{port}，但该端口无响应（常见于代理软件异常退出未关闭系统代理）！点击“修复”即可立即恢复上网。"
            }, true);
        }

        return (new DiagnosticCheckItem
        {
            Category = "断网检查",
            Name = "IE / 系统代理",
            StatusText = "已开启(端口存活)",
            Level = PollutionLevel.Warning,
            Detail = $"系统代理已开启并指向 {host}:{port}（端口连通正常）；注意 UDP/TCP/DoT/DoQ 测速依然走本机直连不受 HTTP 代理影响。"
        }, false);
    }

    private static async Task<DiagnosticCheckItem> CheckEnvironmentVariablesAsync(CancellationToken ct)
    {
        var issues = new List<string>();
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        if (!pathEnv.Contains("system32", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"系统 PATH 环境变量缺少 {sys32}，可能导致 netsh/ipconfig 等系统命令异常");
        }

        string[] proxyVars = { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" };
        var activeProxyVars = new List<string>();
        foreach (var vName in proxyVars)
        {
            string? val = Environment.GetEnvironmentVariable(vName);
            if (string.IsNullOrWhiteSpace(val)) continue;
            activeProxyVars.Add($"{vName}={val}");

            var (h, p) = ParseProxyHostPort(val);
            if (!string.IsNullOrEmpty(h) && p > 0)
            {
                bool ok = await ProbeTcpPortAliveAsync(h, p, 1000, ct);
                if (!ok)
                {
                    issues.Add($"环境变量 {vName}={val} 指向的端口不可达（可能导致命令行/终端工具断网）");
                }
            }
        }

        if (issues.Count > 0)
        {
            bool hasDeadEnvProxy = issues.Any(i => i.Contains("代理") || i.Contains("PROXY", StringComparison.OrdinalIgnoreCase));
            return new DiagnosticCheckItem
            {
                Category = "断网检查",
                Name = "系统环境变量",
                StatusText = "存在异常",
                Level = PollutionLevel.Warning,
                RepairActionKey = hasDeadEnvProxy ? RepairActions.FixDeadProxyEnv : null,
                Detail = string.Join("；", issues)
            };
        }

        return new DiagnosticCheckItem
        {
            Category = "断网检查",
            Name = "系统环境变量",
            StatusText = "正常",
            Level = PollutionLevel.Clean,
            Detail = activeProxyVars.Count > 0
                ? $"PATH 系统目录正常；检测到代理环境变量且端口可用：{string.Join(", ", activeProxyVars)}"
                : "PATH 系统目录完整，未发现异常残留代理环境变量。"
        };
    }

    private static (string Host, int Port) ParseProxyHostPort(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (string.Empty, 0);
        // Handle multi-protocol format like "http=127.0.0.1:7890;https=127.0.0.1:7890"
        string first = raw.Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        int eq = first.IndexOf('=');
        if (eq >= 0) first = first[(eq + 1)..].Trim();

        if (!first.Contains("://"))
            first = "http://" + first;

        if (Uri.TryCreate(first, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host) && uri.Port > 0)
            return (uri.Host, uri.Port);

        return (string.Empty, 0);
    }

    private static async Task<bool> ProbeTcpPortAliveAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    #endregion

    #region Link, Bootstrap & QUIC/DoQ Checks

    private static async Task<DiagnosticCheckItem> CheckGatewayAsync(NetworkAdapterInfo adapter, CancellationToken ct)
    {
        if (adapter.Ipv4Gateways.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "默认网关延迟",
                StatusText = "无网关",
                Level = PollutionLevel.Warning,
                Detail = "所选网卡未配置 IPv4 默认网关。"
            };
        }

        string gw = adapter.Ipv4Gateways[0];
        var rtts = new List<long>();
        try
        {
            using var ping = new Ping();
            using var reg = ct.Register(() => { try { ping.SendAsyncCancel(); } catch { } });
            for (int i = 0; i < 3; i++)
            {
                ct.ThrowIfCancellationRequested();
                var reply = await ping.SendPingAsync(gw, 1000);
                if (reply.Status == IPStatus.Success) rtts.Add(reply.RoundtripTime);
            }
        }
        catch { }

        if (rtts.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "默认网关延迟",
                StatusText = "禁Ping/超时",
                Level = PollutionLevel.Warning,
                Detail = $"网关 {gw} 未响应 ICMP Ping（路由器可能禁 Ping 或局域网连接中断）。"
            };
        }

        double avg = rtts.Average();
        bool highJitter = avg > 15 || rtts.Count < 3;
        return new DiagnosticCheckItem
        {
            Category = "链路诊断",
            Name = "默认网关延迟",
            StatusText = highJitter ? "局域网抖动" : "正常",
            LatencyDisplay = $"{avg:0.0} ms",
            Level = highJitter ? PollutionLevel.Warning : PollutionLevel.Clean,
            Detail = $"网关 {gw}：成功 {rtts.Count}/3 次，平均 {avg:0.0} ms（最小 {rtts.Min()} ms / 最大 {rtts.Max()} ms）。"
        };
    }

    private static async Task<DiagnosticCheckItem> CheckIpv4InternetAsync(NetworkAdapterInfo adapter, CancellationToken ct)
    {
        if (!adapter.IsUp || adapter.PrimaryIpv4 == null)
        {
            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "IPv4 外网出口",
                StatusText = "未就绪",
                Level = PollutionLevel.Danger,
                Detail = "该网卡无有效 IPv4 地址。"
            };
        }

        try
        {
            using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            BindDiagSocketToAdapter(sock, isIpv6: false, adapter);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(2500);

            var sw = Stopwatch.StartNew();
            await sock.ConnectAsync(new IPEndPoint(IPAddress.Parse("223.5.5.5"), 443), cts.Token);
            sw.Stop();

            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "IPv4 外网出口",
                StatusText = "畅通",
                LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms",
                Level = PollutionLevel.Clean,
                Detail = $"通过 {adapter.PrimaryIpv4} 成功直连公网 TCP/443（223.5.5.5:443），外网连通正常。"
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "IPv4 外网出口",
                StatusText = "连接失败",
                Level = PollutionLevel.Danger,
                Detail = $"通过 {adapter.PrimaryIpv4} 访问公网失败：{ex.Message}"
            };
        }
    }

    private static async Task<DiagnosticCheckItem> CheckIpv6InternetAsync(NetworkAdapterInfo adapter, CancellationToken ct)
    {
        if (!adapter.HasGlobalIpv6 || adapter.PrimaryIpv6 == null)
        {
            return new DiagnosticCheckItem
            {
                Category = "链路诊断",
                Name = "IPv6 外网能力",
                StatusText = "无公网IPv6",
                Level = PollutionLevel.None,
                Detail = "当前网卡未分配公网 IPv6 地址（仅 IPv4 环境，不影响 IPv4/DoH/DoT/DoQ 测速）。"
            };
        }

        try
        {
            using var sock = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
            BindDiagSocketToAdapter(sock, isIpv6: true, adapter);
            var (pkt, txId) = DnsPacketBuilder.BuildQuery("www.baidu.com", DnsPacketBuilder.TypeA);
            var ep = new IPEndPoint(IPAddress.Parse("2400:3200::1"), 53);
            var buf = new byte[1024];

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(2000);
            var sw = Stopwatch.StartNew();
            await sock.SendToAsync(pkt, SocketFlags.None, ep, cts.Token);
            var recv = await sock.ReceiveFromAsync(buf, SocketFlags.None, ep, cts.Token);
            sw.Stop();

            var parsed = DnsPacketBuilder.ParseFullResponse(buf, recv.ReceivedBytes, txId);
            if (parsed.IsValid && parsed.Rcode == 0)
            {
                return new DiagnosticCheckItem
                {
                    Category = "链路诊断",
                    Name = "IPv6 外网能力",
                    StatusText = "畅通",
                    LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms",
                    Level = PollutionLevel.Clean,
                    Detail = $"公网 IPv6 ({adapter.PrimaryIpv6}) 实测连通阿里云 IPv6 DNS (2400:3200::1)。"
                };
            }
        }
        catch { }

        return new DiagnosticCheckItem
        {
            Category = "链路诊断",
            Name = "IPv6 外网能力",
            StatusText = "路由不通",
            Level = PollutionLevel.Warning,
            Detail = $"网卡虽有公网 IPv6 ({adapter.PrimaryIpv6})，但实测无法访问外部 IPv6 DNS。"
        };
    }

    private async Task<DiagnosticCheckItem> CheckBootstrapDnsAsync(
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        CancellationToken ct)
    {
        var candidates = BootstrapDnsResolver.BuildBootstrapCandidates(adapter, options);
        var okList = new List<string>();
        var failList = new List<string>();

        foreach (var ip in candidates.Take(4))
        {
            var sw = Stopwatch.StartNew();
            var resolved = await QuerySingleBootstrapAsync(ip, adapter, ct);
            sw.Stop();
            if (resolved) okList.Add($"{ip} ({sw.Elapsed.TotalMilliseconds:0}ms)");
            else failList.Add(ip.ToString());
        }

        if (okList.Count == 0)
        {
            return new DiagnosticCheckItem
            {
                Category = "Bootstrap",
                Name = "Bootstrap DNS 健康度",
                StatusText = "全部超时",
                Level = PollutionLevel.Danger,
                Detail = $"已配置的 Bootstrap DNS ({string.Join(", ", failList)}) 均无响应，请在“测速设置”中更换可用 IPv4 DNS。"
            };
        }

        return new DiagnosticCheckItem
        {
            Category = "Bootstrap",
            Name = "Bootstrap DNS 健康度",
            StatusText = failList.Count == 0 ? "全部正常" : "部分可用",
            Level = failList.Count == 0 ? PollutionLevel.Clean : PollutionLevel.Warning,
            Detail = $"可用: {string.Join("、", okList)}" + (failList.Count > 0 ? $" | 超时: {string.Join("、", failList)}" : "")
        };
    }

    private static DiagnosticCheckItem CheckQuicEnvironment()
    {
        bool supported = DnsBenchmarkService.SafeIsQuicSupported();
        var ver = Environment.OSVersion.Version;
        if (supported)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = "系统 QUIC / msquic 支持",
                StatusText = "已支持",
                Level = PollutionLevel.Clean,
                Detail = $"Windows {ver.Major}.{ver.Minor}.{ver.Build} · .NET System.Net.Quic (msquic) 与 TLS 1.3 运行环境就绪，原生支持 RFC 9250 DoQ。"
            };
        }

        return new DiagnosticCheckItem
        {
            Category = "QUIC/DoQ 自检",
            Name = "系统 QUIC / msquic 支持",
            StatusText = "不支持",
            Level = PollutionLevel.Danger,
            Detail = $"当前系统 (Windows {ver}) 的 System.Net.Quic 不可用（需 Windows 11 或启用 Schannel TLS 1.3 的新版 Windows 10）。"
        };
    }

    private async Task<DiagnosticCheckItem> CheckDotBaselineAsync(
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        CancellationToken ct)
    {
        var ip = await _bootstrapResolver.ResolveHostAsync("dns.alidns.com", adapter, options, 2000, ct);
        if (ip == null)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = "TLS 1.3 / DoT (TCP 853)",
                StatusText = "Bootstrap失败",
                Level = PollutionLevel.Danger,
                Detail = "无法通过 Bootstrap DNS 解析 dns.alidns.com。"
            };
        }

        try
        {
            using var sock = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            BindDiagSocketToAdapter(sock, ip.AddressFamily == AddressFamily.InterNetworkV6, adapter);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);

            var sw = Stopwatch.StartNew();
            await sock.ConnectAsync(new IPEndPoint(ip, 853), cts.Token);
            using var ns = new NetworkStream(sock, ownsSocket: false);
            using var ssl = new SslStream(ns, false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "dns.alidns.com" }, cts.Token);
            sw.Stop();

            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = "TLS 1.3 / DoT (TCP 853)",
                StatusText = "通过",
                LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms",
                Level = PollutionLevel.Clean,
                Detail = $"成功连接 tls://dns.alidns.com:853 ({ip})，协商协议 {ssl.SslProtocol}，证书校验通过。"
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = "TLS 1.3 / DoT (TCP 853)",
                StatusText = "失败",
                Level = PollutionLevel.Danger,
                Detail = $"连接 TCP 853 失败（可能被防火墙/企业网封禁 853 端口）：{ex.Message}"
            };
        }
    }

    private async Task<DiagnosticCheckItem> CheckDoqEndpointAsync(
        string displayName,
        string host,
        int port,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        CancellationToken ct)
    {
        if (!DnsBenchmarkService.SafeIsQuicSupported())
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = displayName,
                StatusText = "跳过",
                Level = PollutionLevel.None,
                Detail = "系统不支持 QUIC，跳过此项。"
            };
        }

        var ip = await _bootstrapResolver.ResolveHostAsync(host, adapter, options, 2000, ct);
        if (ip == null)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = displayName,
                StatusText = "Bootstrap失败",
                Level = PollutionLevel.Warning,
                Detail = $"无法通过 Bootstrap DNS 解析 {host}。"
            };
        }

        try
        {
            var quicOpts = new QuicClientConnectionOptions
            {
                RemoteEndPoint = new IPEndPoint(ip, port),
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    ApplicationProtocols = new List<SslApplicationProtocol> { new SslApplicationProtocol("doq") }
                }
            };
            if (ip.AddressFamily == AddressFamily.InterNetwork && adapter.PrimaryIpv4 != null)
                quicOpts.LocalEndPoint = new IPEndPoint(adapter.PrimaryIpv4, 0);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3200);

            var sw = Stopwatch.StartNew();
            await using var conn = await QuicConnection.ConnectAsync(quicOpts, cts.Token);
            await using var stream = await conn.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, cts.Token);

            var (pkt, _) = DnsPacketBuilder.BuildQuery("www.baidu.com", DnsPacketBuilder.TypeA);
            pkt[0] = 0; pkt[1] = 0;
            var framed = new byte[2 + pkt.Length];
            framed[0] = (byte)(pkt.Length >> 8);
            framed[1] = (byte)(pkt.Length & 0xFF);
            Buffer.BlockCopy(pkt, 0, framed, 2, pkt.Length);

            await stream.WriteAsync(framed, completeWrites: true, cts.Token);
            var lenBuf = new byte[2];
            await stream.ReadExactlyAsync(lenBuf, cts.Token);
            int respLen = (lenBuf[0] << 8) | lenBuf[1];
            var respBuf = new byte[respLen];
            await stream.ReadExactlyAsync(respBuf, cts.Token);
            sw.Stop();

            var parsed = DnsPacketBuilder.ParseFullResponse(respBuf, respLen, 0);
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = displayName,
                StatusText = "通过",
                LatencyDisplay = $"{sw.Elapsed.TotalMilliseconds:0.0} ms",
                Level = PollutionLevel.Clean,
                Detail = $"quic://{host}:{port} ({ip}) 握手+解析成功，ALPN={conn.NegotiatedApplicationProtocol}，返回 {parsed.FirstIp}。"
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = displayName,
                StatusText = "UDP 853 超时",
                Level = PollutionLevel.Warning,
                Detail = $"quic://{host}:{port} ({ip}) 握手超时：常见于运营商对跨境 UDP/853 QUIC 限速/阻断或防火墙拦截 UDP 853。"
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticCheckItem
            {
                Category = "QUIC/DoQ 自检",
                Name = displayName,
                StatusText = "握手失败",
                Level = PollutionLevel.Warning,
                Detail = $"quic://{host}:{port} ({ip}) 失败：{ex.Message}"
            };
        }
    }

    private static async Task<bool> QuerySingleBootstrapAsync(IPAddress bsIp, NetworkAdapterInfo adapter, CancellationToken ct)
    {
        using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            BindDiagSocketToAdapter(sock, isIpv6: false, adapter);
            var (pkt, txId) = DnsPacketBuilder.BuildQuery("dns.alidns.com", DnsPacketBuilder.TypeA);
            var ep = new IPEndPoint(bsIp, 53);
            var buf = new byte[512];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            await sock.SendToAsync(pkt, SocketFlags.None, ep, cts.Token);
            var recv = await sock.ReceiveFromAsync(buf, SocketFlags.None, ep, cts.Token);
            var parsed = DnsPacketBuilder.ParseFullResponse(buf, recv.ReceivedBytes, txId);
            return parsed.IsValid && parsed.Rcode == 0;
        }
        catch { return false; }
    }

    private static NetworkDiagnosticReport BuildReport(string adapterTitle, bool hasDeadProxy, List<DiagnosticCheckItem> items)
    {
        int dangerCount = items.Count(i => i.Level == PollutionLevel.Danger);
        int warnCount = items.Count(i => i.Level == PollutionLevel.Warning);

        var domDoq = items.FirstOrDefault(i => i.Name.Contains("国内 DoQ"));
        var overDoq = items.FirstOrDefault(i => i.Name.Contains("海外 DoQ"));

        PollutionLevel overall;
        string title;
        string detail;

        if (dangerCount > 0)
        {
            overall = PollutionLevel.Danger;
            title = $"检测到 {dangerCount} 项断网/关键异常（另有 {warnCount} 项提示）";
            detail = hasDeadProxy
                ? "检测到失效的系统代理（代理端口不可达），极易导致断网！可点击下方“关闭失效代理”一键恢复，同时查看其他标红项。"
                : "请优先排查标红项目（硬件连接、IP/网关、DHCP/DNS 服务、LSP 或 Bootstrap DNS）。";
        }
        else if (domDoq?.Level == PollutionLevel.Clean && overDoq?.Level != PollutionLevel.Clean)
        {
            overall = PollutionLevel.Clean;
            title = "断网检查全绿，国内 DoQ/DoT/DoH 畅通（跨境 UDP 853 受限）";
            detail = "硬件、DHCP、DNS、HOSTS、LSP、代理与国内 QUIC/DoQ 均正常；海外 DoQ 受跨境 UDP QoS 影响属国内宽带常见现象，海外加密 DNS 建议优先选 DoH 或 DoT。";
        }
        else if (warnCount > 0)
        {
            overall = PollutionLevel.Warning;
            title = $"网络核心畅通，发现 {warnCount} 项建议关注提示";
            detail = "未发现会导致断网的致命问题，可查看下方标黄项按需优化。";
        }
        else
        {
            overall = PollutionLevel.Clean;
            title = "全部 16 项检查通过：断网排查、网卡链路与 QUIC/DoQ 均状态极佳";
            detail = "UDP / TCP / DoH / DoT / DoQ 五种测速协议及本地网络环境均完全健康。";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"=== 贞德DNS测速工具 - 断网检查 & 网卡/DoQ 全面诊断报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
        sb.AppendLine($"检测设备: {adapterTitle}");
        sb.AppendLine($"综合结论: {title}");
        sb.AppendLine();
        foreach (var it in items)
        {
            sb.AppendLine($"[{it.Category}] {it.Name}: {it.StatusText} ({it.LatencyDisplay}) — {it.Detail}");
        }

        return new NetworkDiagnosticReport(adapterTitle, title, detail, overall, hasDeadProxy, items, sb.ToString());
    }

    #endregion

    private static bool IsMicrosoftSystemWinsockDll(string fullPath, string lowerPath)
    {
        if (!lowerPath.Contains(@"\windows\system32\") && !lowerPath.Contains(@"\windows\syswow64\"))
            return false;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(fullPath);
            if (!string.IsNullOrWhiteSpace(info.CompanyName) &&
                info.CompanyName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch { }

        return lowerPath.EndsWith("mswsock.dll") ||
               lowerPath.EndsWith("wshbth.dll") ||
               lowerPath.EndsWith("wshhyperv.dll") ||
               lowerPath.EndsWith("wshunix.dll") ||
               lowerPath.EndsWith("rsvpmsg.dll") ||
               lowerPath.EndsWith("napinsp.dll");
    }

    private static void BindDiagSocketToAdapter(Socket socket, bool isIpv6, NetworkAdapterInfo adapter)
    {
        const int IP_UNICAST_IF = 31;
        const int IPV6_UNICAST_IF = 31;
        if (!isIpv6)
        {
            if (adapter.Ipv4InterfaceIndex > 0)
            {
                try { socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IP_UNICAST_IF, IPAddress.HostToNetworkOrder(adapter.Ipv4InterfaceIndex)); } catch { }
            }
            if (adapter.PrimaryIpv4 != null)
                socket.Bind(new IPEndPoint(adapter.PrimaryIpv4, 0));
        }
        else
        {
            if (adapter.Ipv6InterfaceIndex > 0)
            {
                try { socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)IPV6_UNICAST_IF, adapter.Ipv6InterfaceIndex); } catch { }
            }
            if (adapter.PrimaryIpv6 != null)
                socket.Bind(new IPEndPoint(adapter.PrimaryIpv6, 0));
        }
    }

    #region Native Windows Service & WinINet Interop

    private enum ServiceRunningState { Unknown, Stopped, Running }

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_RUNNING = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private static ServiceRunningState QueryWindowsServiceState(string serviceName)
    {
        IntPtr scManager = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        try
        {
            scManager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scManager == IntPtr.Zero) return ServiceRunningState.Unknown;

            service = OpenService(scManager, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero) return ServiceRunningState.Unknown;

            if (QueryServiceStatus(service, out var status))
            {
                return status.dwCurrentState == SERVICE_RUNNING
                    ? ServiceRunningState.Running
                    : ServiceRunningState.Stopped;
            }
            return ServiceRunningState.Unknown;
        }
        catch
        {
            return ServiceRunningState.Unknown;
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            if (scManager != IntPtr.Zero) CloseServiceHandle(scManager);
        }
    }

    #endregion
}
