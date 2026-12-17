using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public class DnsApplyService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _snapshotsPath;

    public DnsApplyService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZhenDeDnsBench");
        Directory.CreateDirectory(dir);
        _snapshotsPath = Path.Combine(dir, "snapshots.json");
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public Dictionary<string, DnsSnapshot> LoadSnapshots()
    {
        if (!File.Exists(_snapshotsPath))
            return new Dictionary<string, DnsSnapshot>();

        try
        {
            var json = File.ReadAllText(_snapshotsPath);
            return JsonSerializer.Deserialize<Dictionary<string, DnsSnapshot>>(json, JsonOptions)
                   ?? new Dictionary<string, DnsSnapshot>();
        }
        catch
        {
            return new Dictionary<string, DnsSnapshot>();
        }
    }

    public DnsSnapshot? GetSnapshot(string adapterId, string ipVersion)
    {
        var all = LoadSnapshots();
        all.TryGetValue(MakeSnapshotKey(adapterId, ipVersion), out var snapshot);
        return snapshot;
    }

    public void SaveSnapshotFromAdapter(NetworkAdapterInfo adapter, string ipVersion)
    {
        bool isV6 = ipVersion.Equals("IPv6", StringComparison.OrdinalIgnoreCase);
        var dnsList = isV6 ? adapter.CurrentIpv6Dns : adapter.CurrentIpv4Dns;
        var wasDhcp = isV6 ? adapter.IsIpv6DhcpDns : adapter.IsIpv4DhcpDns;

        var snapshot = new DnsSnapshot
        {
            AdapterId = adapter.Id,
            AdapterName = adapter.Name,
            InterfaceIndex = isV6 ? adapter.Ipv6InterfaceIndex : adapter.Ipv4InterfaceIndex,
            IpVersion = isV6 ? "IPv6" : "IPv4",
            WasDhcp = wasDhcp,
            PrimaryDns = dnsList.Count > 0 ? dnsList[0] : string.Empty,
            SecondaryDns = dnsList.Count > 1 ? dnsList[1] : string.Empty,
            SavedAt = DateTime.Now
        };

        var all = LoadSnapshots();
        all[MakeSnapshotKey(adapter.Id, snapshot.IpVersion)] = snapshot;
        WriteAllTextAtomic(_snapshotsPath, JsonSerializer.Serialize(all, JsonOptions));
    }

    private static void WriteAllTextAtomic(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    private static string MakeSnapshotKey(string adapterId, string ipVersion)
        => $"{adapterId}|{ipVersion.ToUpperInvariant()}";

    public async Task<DnsApplyResult> ApplyAsync(DnsApplyRequest request)
    {
        var validationError = ValidateRequest(request);
        if (validationError != null)
        {
            return new DnsApplyResult { Success = false, Message = validationError };
        }

        if (IsAdministrator())
        {
            return await Task.Run(() => ExecuteApplyElevated(request));
        }

        // On-demand UAC elevation by invoking self with --apply-dns
        string tempId = Guid.NewGuid().ToString("N");
        string reqPath = Path.Combine(Path.GetTempPath(), $"zd_dns_req_{tempId}.json");
        string resPath = Path.Combine(Path.GetTempPath(), $"zd_dns_res_{tempId}.json");

        try
        {
            await File.WriteAllTextAsync(reqPath, JsonSerializer.Serialize(request, JsonOptions), Encoding.UTF8);

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return new DnsApplyResult { Success = false, Message = "无法定位当前程序路径以执行提权操作。" };
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--apply-dns \"{reqPath}\" \"{resPath}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return new DnsApplyResult { Success = false, Message = "启动管理员提权进程失败。" };
            }

            await proc.WaitForExitAsync();

            if (File.Exists(resPath))
            {
                var resJson = await File.ReadAllTextAsync(resPath, Encoding.UTF8);
                var result = JsonSerializer.Deserialize<DnsApplyResult>(resJson, JsonOptions);
                if (result != null) return result;
            }

            return proc.ExitCode == 0
                ? new DnsApplyResult { Success = true, Message = "DNS 设置已应用并刷新系统缓存。" }
                : new DnsApplyResult { Success = false, Message = $"修改 DNS 失败（退出码 {proc.ExitCode}）。" };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new DnsApplyResult
            {
                Success = false,
                CancelledByUser = true,
                Message = "已取消管理员授权，未修改网卡 DNS。"
            };
        }
        catch (Exception ex)
        {
            return new DnsApplyResult { Success = false, Message = $"提权执行异常：{ex.Message}" };
        }
        finally
        {
            TryDeleteFile(reqPath);
            TryDeleteFile(resPath);
        }
    }

    public static int RunElevatedCliMode(string requestPath, string resultPath)
    {
        DnsApplyResult result;
        try
        {
            var json = File.ReadAllText(requestPath, Encoding.UTF8);
            var req = JsonSerializer.Deserialize<DnsApplyRequest>(json, JsonOptions);
            if (req == null)
            {
                result = new DnsApplyResult { Success = false, Message = "无效的 DNS 配置请求文件。" };
            }
            else
            {
                result = ExecuteApplyElevated(req);
            }
        }
        catch (Exception ex)
        {
            result = new DnsApplyResult { Success = false, Message = $"执行失败：{ex.Message}" };
        }

        try
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonOptions), Encoding.UTF8);
        }
        catch { }

        return result.Success ? 0 : 1;
    }

    public static DnsApplyResult ExecuteApplyElevated(DnsApplyRequest request)
    {
        var validationError = ValidateRequest(request);
        if (validationError != null)
            return new DnsApplyResult { Success = false, Message = validationError };

        bool isV6 = request.IpVersion.Equals("IPv6", StringComparison.OrdinalIgnoreCase);
        string proto = isV6 ? "ipv6" : "ipv4";

        bool ok;
        string details;

        // Use native Windows netsh directly (first by adapter name, fallback by numeric interface index)
        if (request.Action.Equals("dhcp", StringComparison.OrdinalIgnoreCase))
        {
            (ok, details) = RunProcess("netsh", $"interface {proto} set dnsservers name=\"{request.AdapterName}\" source=dhcp");
            if (!ok && request.InterfaceIndex > 0)
            {
                (ok, details) = RunProcess("netsh", $"interface {proto} set dnsservers name={request.InterfaceIndex} source=dhcp");
            }
        }
        else
        {
            (ok, details) = ApplyStaticViaNetsh(proto, $"\"{request.AdapterName}\"", request.PrimaryDns, request.SecondaryDns);
            if (!ok && request.InterfaceIndex > 0)
            {
                (ok, details) = ApplyStaticViaNetsh(proto, request.InterfaceIndex.ToString(), request.PrimaryDns, request.SecondaryDns);
            }
        }

        if (!ok)
        {
            return new DnsApplyResult
            {
                Success = false,
                Message = string.IsNullOrWhiteSpace(details)
                    ? "设置网卡 DNS 失败，请确认该网卡已启用对应协议（IPv4/IPv6）。"
                    : $"设置网卡 DNS 失败：{details}"
            };
        }

        if (request.FlushDns)
        {
            RunProcess("ipconfig", "/flushdns");
        }

        string successMsg = request.Action.Equals("dhcp", StringComparison.OrdinalIgnoreCase)
            ? $"已将 [{request.AdapterName}] 的 {request.IpVersion} DNS 恢复为自动获取，并已刷新系统 DNS 缓存。"
            : $"已将 [{request.AdapterName}] 的 {request.IpVersion} DNS 设置为：{request.PrimaryDns}" +
              (string.IsNullOrWhiteSpace(request.SecondaryDns) ? "" : $" / 备用 {request.SecondaryDns}") +
              "，并已刷新系统 DNS 缓存。";

        return new DnsApplyResult { Success = true, Message = successMsg };
    }

    private static (bool Ok, string Output) ApplyStaticViaNetsh(string proto, string targetIdentifier, string primary, string secondary)
    {
        var (ok, details) = RunProcess("netsh", $"interface {proto} set dnsservers name={targetIdentifier} source=static address={primary} register=primary validate=no");
        if (ok && !string.IsNullOrWhiteSpace(secondary))
        {
            var (ok2, details2) = RunProcess("netsh", $"interface {proto} add dnsservers name={targetIdentifier} address={secondary} index=2 validate=no");
            if (!ok2) return (false, details2);
        }
        return (ok, details);
    }

    private static (bool Ok, string Output) RunProcess(string fileName, string arguments)
        => NativeProcessHelper.RunSystemCommand(fileName, arguments, 15000);

    private static string? ValidateRequest(DnsApplyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.AdapterName) && request.InterfaceIndex <= 0)
            return "未选择有效的网络适配器。";

        if (!string.IsNullOrEmpty(request.AdapterName) &&
            request.AdapterName.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
        {
            return "网卡名称包含非法控制字符。";
        }

        if (!request.Action.Equals("set", StringComparison.OrdinalIgnoreCase) &&
            !request.Action.Equals("dhcp", StringComparison.OrdinalIgnoreCase))
        {
            return "不支持的 DNS 操作类型。";
        }

        if (!request.IpVersion.Equals("IPv4", StringComparison.OrdinalIgnoreCase) &&
            !request.IpVersion.Equals("IPv6", StringComparison.OrdinalIgnoreCase))
        {
            return "不支持的 IP 协议版本。";
        }

        bool isV6 = request.IpVersion.Equals("IPv6", StringComparison.OrdinalIgnoreCase);
        var expectedFamily = isV6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;

        if (!request.Action.Equals("dhcp", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.PrimaryDns) ||
                !IPAddress.TryParse(request.PrimaryDns.Trim(), out var pIp) ||
                pIp.AddressFamily != expectedFamily)
            {
                return $"首选 DNS 地址不是有效的 {request.IpVersion} 地址。";
            }

            request.PrimaryDns = pIp.ToString();

            if (!string.IsNullOrWhiteSpace(request.SecondaryDns))
            {
                if (!IPAddress.TryParse(request.SecondaryDns.Trim(), out var sIp) ||
                    sIp.AddressFamily != expectedFamily)
                {
                    return $"备用 DNS 地址不是有效的 {request.IpVersion} 地址。";
                }
                request.SecondaryDns = sIp.ToString();

                if (request.SecondaryDns.Equals(request.PrimaryDns, StringComparison.OrdinalIgnoreCase))
                {
                    request.SecondaryDns = string.Empty;
                }
            }
        }

        return null;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
