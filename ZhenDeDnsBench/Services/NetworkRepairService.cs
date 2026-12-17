using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public static class RepairActions
{
    public const string FixDeadProxy = "FixDeadProxy";
    public const string FixDeadProxyEnv = "FixDeadProxyEnv";
    public const string FlushDns = "FlushDns";
    public const string StartDhcpService = "StartDhcpService";
    public const string StartDnsService = "StartDnsService";
    public const string RenewIpDhcp = "RenewIpDhcp";
    public const string ResetDnsFallback = "ResetDnsFallback";
    public const string RestoreHosts = "RestoreHosts";
    public const string ResetWinsockAndTcpIp = "ResetWinsockAndTcpIp";

    public static readonly HashSet<string> ValidKeys = new(StringComparer.Ordinal)
    {
        FixDeadProxy,
        FixDeadProxyEnv,
        FlushDns,
        StartDhcpService,
        StartDnsService,
        RenewIpDhcp,
        ResetDnsFallback,
        RestoreHosts,
        ResetWinsockAndTcpIp
    };

    public static bool RequiresAdmin(string actionKey) => actionKey is
        StartDhcpService or
        StartDnsService or
        RenewIpDhcp or
        ResetDnsFallback or
        RestoreHosts or
        ResetWinsockAndTcpIp;

    public static string GetDisplayName(string actionKey) => actionKey switch
    {
        FixDeadProxy => "关闭失效系统代理 (IE 代理)",
        FixDeadProxyEnv => "清理失效用户级代理环境变量",
        FlushDns => "刷新系统 DNS 缓存",
        StartDhcpService => "启动 DHCP Client 系统服务",
        StartDnsService => "启动 DNS Client 系统服务",
        RenewIpDhcp => "重新通过 DHCP 续约网卡 IP",
        ResetDnsFallback => "恢复网卡 DNS 自动获取 / 公共备选",
        RestoreHosts => "备份并还原默认 HOSTS 文件",
        ResetWinsockAndTcpIp => "深度重置 Winsock LSP 与 TCP/IP 协议栈",
        _ => actionKey
    };
}

public class NetworkRepairRequest
{
    public List<string> Actions { get; set; } = new();
    public string AdapterName { get; set; } = string.Empty;
    public int InterfaceIndex { get; set; } = -1;
}

public class NetworkRepairResult
{
    public bool Success { get; set; }
    public bool CancelledByUser { get; set; }
    public bool RequiresReboot { get; set; }
    public List<string> Logs { get; set; } = new();
    public string Summary { get; set; } = string.Empty;
}

public class NetworkRepairService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public async Task<NetworkRepairResult> ExecuteRepairAsync(NetworkRepairRequest request)
    {
        var validationErr = ValidateRequest(request);
        if (validationErr != null)
        {
            return new NetworkRepairResult { Success = false, Summary = validationErr };
        }

        var uniqueActions = request.Actions.Distinct(StringComparer.Ordinal).ToList();
        var userActions = uniqueActions.Where(a => !RepairActions.RequiresAdmin(a)).ToList();
        var adminActions = uniqueActions.Where(RepairActions.RequiresAdmin).ToList();

        var combinedLogs = new List<string>();
        bool allOk = true;
        bool requiresReboot = false;

        // 1. Run non-admin repairs immediately without UAC
        foreach (var act in userActions)
        {
            var (ok, log) = RunUserLevelAction(act);
            combinedLogs.Add(log);
            if (!ok) allOk = false;
        }

        // 2. Run admin repairs in a single batched UAC elevation
        if (adminActions.Count > 0)
        {
            var adminReq = new NetworkRepairRequest
            {
                Actions = adminActions,
                AdapterName = request.AdapterName,
                InterfaceIndex = request.InterfaceIndex
            };

            NetworkRepairResult adminResult;
            if (DnsApplyService.IsAdministrator())
            {
                adminResult = await Task.Run(() => ExecuteElevatedBatch(adminReq));
            }
            else
            {
                adminResult = await RunElevatedBatchViaUacAsync(adminReq);
            }

            if (adminResult.CancelledByUser)
            {
                return new NetworkRepairResult
                {
                    Success = false,
                    CancelledByUser = true,
                    Logs = combinedLogs,
                    Summary = "已取消管理员授权，需要管理员权限的修复项未执行。"
                };
            }

            combinedLogs.AddRange(adminResult.Logs);
            if (!adminResult.Success) allOk = false;
            if (adminResult.RequiresReboot) requiresReboot = true;
        }

        string summary = allOk
            ? (requiresReboot
                ? $"已完成 {uniqueActions.Count} 项修复！由于重置了底层网络协议栈，建议重启电脑以完全生效。"
                : $"已完成 {uniqueActions.Count} 项修复！")
            : "部分修复项未完全成功，请查看详细日志。";

        return new NetworkRepairResult
        {
            Success = allOk,
            RequiresReboot = requiresReboot,
            Logs = combinedLogs,
            Summary = summary
        };
    }

    public static int RunElevatedCliMode(string requestPath, string resultPath)
    {
        NetworkRepairResult result;
        try
        {
            var json = File.ReadAllText(requestPath, Encoding.UTF8);
            var req = JsonSerializer.Deserialize<NetworkRepairRequest>(json, JsonOptions);
            result = req == null
                ? new NetworkRepairResult { Success = false, Summary = "无效的修复请求文件。" }
                : ExecuteElevatedBatch(req);
        }
        catch (Exception ex)
        {
            result = new NetworkRepairResult { Success = false, Summary = $"执行修复异常：{ex.Message}" };
        }

        try
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonOptions), Encoding.UTF8);
        }
        catch { }

        return result.Success ? 0 : 1;
    }

    private async Task<NetworkRepairResult> RunElevatedBatchViaUacAsync(NetworkRepairRequest request)
    {
        string tempId = Guid.NewGuid().ToString("N");
        string reqPath = Path.Combine(Path.GetTempPath(), $"zd_rep_req_{tempId}.json");
        string resPath = Path.Combine(Path.GetTempPath(), $"zd_rep_res_{tempId}.json");

        try
        {
            await File.WriteAllTextAsync(reqPath, JsonSerializer.Serialize(request, JsonOptions), Encoding.UTF8);
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return new NetworkRepairResult { Success = false, Summary = "无法定位程序路径以执行提权修复。" };

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--repair-net \"{reqPath}\" \"{resPath}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return new NetworkRepairResult { Success = false, Summary = "启动管理员修复进程失败。" };

            await proc.WaitForExitAsync();

            if (File.Exists(resPath))
            {
                var resJson = await File.ReadAllTextAsync(resPath, Encoding.UTF8);
                var res = JsonSerializer.Deserialize<NetworkRepairResult>(resJson, JsonOptions);
                if (res != null) return res;
            }

            return new NetworkRepairResult
            {
                Success = proc.ExitCode == 0,
                Summary = proc.ExitCode == 0 ? "管理员修复执行完成。" : $"修复进程退出码异常 ({proc.ExitCode})。"
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new NetworkRepairResult { Success = false, CancelledByUser = true, Summary = "已取消管理员授权。" };
        }
        catch (Exception ex)
        {
            return new NetworkRepairResult { Success = false, Summary = $"提权执行异常：{ex.Message}" };
        }
        finally
        {
            TryDelete(reqPath);
            TryDelete(resPath);
        }
    }

    public static NetworkRepairResult ExecuteElevatedBatch(NetworkRepairRequest request)
    {
        var err = ValidateRequest(request);
        if (err != null)
            return new NetworkRepairResult { Success = false, Summary = err };

        var logs = new List<string>();
        bool allOk = true;
        bool requiresReboot = false;

        foreach (var action in request.Actions.Distinct(StringComparer.Ordinal))
        {
            (bool ok, string log, bool reboot) = action switch
            {
                RepairActions.StartDhcpService => RepairWindowsService("Dhcp", "DHCP Client"),
                RepairActions.StartDnsService => RepairWindowsService("Dnscache", "DNS Client"),
                RepairActions.RenewIpDhcp => RepairDhcpLease(request.AdapterName),
                RepairActions.ResetDnsFallback => RepairDnsFallback(request.AdapterName, request.InterfaceIndex),
                RepairActions.RestoreHosts => RepairHostsFile(),
                RepairActions.ResetWinsockAndTcpIp => RepairWinsockAndTcpIp(),
                _ => (false, $"未知修复动作：{action}", false)
            };

            logs.Add(log);
            if (!ok) allOk = false;
            if (reboot) requiresReboot = true;
        }

        // Always flush DNS cache after elevated network repairs
        RunProcess("ipconfig", "/flushdns");

        return new NetworkRepairResult
        {
            Success = allOk,
            RequiresReboot = requiresReboot,
            Logs = logs,
            Summary = allOk ? "管理员级网络修复已完成。" : "部分修复项执行遇到问题。"
        };
    }

    private static (bool Ok, string Log) RunUserLevelAction(string action)
    {
        switch (action)
        {
            case RepairActions.FixDeadProxy:
                bool pOk = NetworkDiagnosticsService.DisableSystemProxy();
                return (pOk, pOk ? "✓ 已关闭失效的 Windows 系统代理 (IE 代理)。" : "✕ 关闭系统代理失败。");

            case RepairActions.FixDeadProxyEnv:
                try
                {
                    int cleared = 0;
                    foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
                    {
                        var val = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.User);
                            Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process);
                            cleared++;
                        }
                    }
                    return (true, cleared > 0
                        ? $"✓ 已清理 {cleared} 个用户级代理环境变量。"
                        : "✓ 未发现用户级残留代理环境变量（若为系统级变量需手动检查）。");
                }
                catch (Exception ex)
                {
                    return (false, $"✕ 清理代理环境变量失败：{ex.Message}");
                }

            case RepairActions.FlushDns:
                bool fOk = NetworkDiagnosticsService.FlushSystemDnsCache();
                return (fOk, fOk ? "✓ 已刷新系统 DNS 缓存。" : "✕ 刷新系统 DNS 缓存失败。");

            default:
                return (false, $"✕ 不支持的用户级操作：{action}");
        }
    }

    private static (bool Ok, string Log, bool Reboot) RepairWindowsService(string serviceName, string displayName)
    {
        RunProcess("sc", $"config {serviceName} start= auto");
        var (ok, output) = RunProcess("sc", $"start {serviceName}");
        // sc start returns exit code 1056 if already running
        bool success = ok || output.Contains("1056") || output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        return (success, success
            ? $"✓ 已确保 {displayName} ({serviceName}) 服务处于运行状态。"
            : $"✕ 启动 {displayName} ({serviceName}) 服务失败：{output}", false);
    }

    private static (bool Ok, string Log, bool Reboot) RepairDhcpLease(string adapterName)
    {
        string targetArg = !string.IsNullOrWhiteSpace(adapterName) ? $"\"{adapterName}\"" : "";
        RunProcess("ipconfig", string.IsNullOrEmpty(targetArg) ? "/release" : $"/release {targetArg}");
        var (ok, output) = RunProcess("ipconfig", string.IsNullOrEmpty(targetArg) ? "/renew" : $"/renew {targetArg}");
        return (ok, ok
            ? $"✓ 已为 [{(string.IsNullOrEmpty(adapterName) ? "当前网卡" : adapterName)}] 重新续约 DHCP IP 地址。"
            : $"✕ DHCP 续约未成功（若为静态 IP 网卡属正常）：{output}", false);
    }

    private static (bool Ok, string Log, bool Reboot) RepairDnsFallback(string adapterName, int ifIndex)
    {
        var dnsRes = DnsApplyService.ExecuteApplyElevated(new DnsApplyRequest
        {
            Action = "set",
            AdapterName = adapterName,
            InterfaceIndex = ifIndex,
            IpVersion = "IPv4",
            PrimaryDns = "223.5.5.5",
            SecondaryDns = "119.29.29.29",
            FlushDns = true
        });
        return (dnsRes.Success, dnsRes.Success
            ? "✓ 已将异常超时的网卡 DNS 修复为稳定公共 DNS（223.5.5.5 / 119.29.29.29）。"
            : $"✕ 修复网卡 DNS 失败：{dnsRes.Message}", false);
    }

    private static (bool Ok, string Log, bool Reboot) RepairHostsFile()
    {
        string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
        string backupPath = $"{hostsPath}.zhende_{DateTime.Now:yyyyMMdd_HHmmss}.bak";

        try
        {
            if (File.Exists(hostsPath))
            {
                File.Copy(hostsPath, backupPath, overwrite: true);
                File.SetAttributes(hostsPath, FileAttributes.Normal);
            }

            const string defaultHosts =
                "# Copyright (c) 1993-2009 Microsoft Corp.\r\n" +
                "# Default Windows HOSTS file restored by ZhenDe DNS Bench\r\n" +
                "#\r\n" +
                "127.0.0.1       localhost\r\n" +
                "::1             localhost\r\n";

            File.WriteAllText(hostsPath, defaultHosts, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return (true, $"✓ 已将原 HOSTS 备份至 {Path.GetFileName(backupPath)}，并还原为系统默认纯净 HOSTS。", false);
        }
        catch (Exception ex)
        {
            return (false, $"✕ 还原 HOSTS 失败（可能被安全软件锁定写入）：{ex.Message}", false);
        }
    }

    private static (bool Ok, string Log, bool Reboot) RepairWinsockAndTcpIp()
    {
        var (ok1, out1) = RunProcess("netsh", "winsock reset");
        var (ok2, out2) = RunProcess("netsh", "int ip reset");
        bool ok = ok1 && ok2;
        string msg = ok
            ? "✓ 已成功重置 Winsock LSP 目录与 TCP/IP 协议栈（请重启电脑以完全生效）。"
            : $"✕ 重置网络协议栈部分失败：Winsock={ok1} ({out1}) | IP={ok2} ({out2})";
        return (ok, msg, ok1 || ok2);
    }

    private static (bool Ok, string Output) RunProcess(string fileName, string arguments)
        => NativeProcessHelper.RunSystemCommand(fileName, arguments, 20000);

    private static string? ValidateRequest(NetworkRepairRequest request)
    {
        if (request.Actions == null || request.Actions.Count == 0)
            return "未指定任何需要执行的修复项。";

        foreach (var act in request.Actions)
        {
            if (!RepairActions.ValidKeys.Contains(act))
                return $"包含不支持的修复操作：{act}";
        }

        if (!string.IsNullOrEmpty(request.AdapterName) &&
            request.AdapterName.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
        {
            return "网卡名称包含非法字符。";
        }

        return null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
