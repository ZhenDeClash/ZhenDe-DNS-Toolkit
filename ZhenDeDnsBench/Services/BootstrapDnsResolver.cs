using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public class BootstrapDnsResolver
{
    private const int IP_UNICAST_IF = 31;
    private readonly ConcurrentDictionary<string, IPAddress> _cache = new(StringComparer.OrdinalIgnoreCase);

    public void ClearCache() => _cache.Clear();

    public async Task<IPAddress?> ResolveHostAsync(
        string host,
        NetworkAdapterInfo? adapter,
        BenchmarkOptions options,
        int timeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host))
            return null;

        host = host.Trim().Trim('[', ']');
        if (IPAddress.TryParse(host, out var directIp))
            return directIp;

        if (_cache.TryGetValue(host, out var cached))
            return cached;

        var bootstrapList = BuildBootstrapCandidates(adapter, options);

        foreach (var bsIp in bootstrapList)
        {
            ct.ThrowIfCancellationRequested();
            var resolved = await QueryBootstrapUdpAsync(bsIp, host, adapter, Math.Min(timeoutMs, 1500), ct);
            if (resolved != null)
            {
                _cache[host] = resolved;
                return resolved;
            }
        }

        // Fallback to OS DNS if all Bootstrap servers fail
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Min(timeoutMs, 2000));
            var addrs = await Dns.GetHostAddressesAsync(host, cts.Token);
            var v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            var picked = v4 ?? addrs.FirstOrDefault();
            if (picked != null)
            {
                _cache[host] = picked;
                return picked;
            }
        }
        catch { }

        return null;
    }

    public static List<IPAddress> BuildBootstrapCandidates(NetworkAdapterInfo? adapter, BenchmarkOptions options)
    {
        var result = new List<IPAddress>();

        void AddIfValid(string? ipStr)
        {
            if (!string.IsNullOrWhiteSpace(ipStr) &&
                IPAddress.TryParse(ipStr.Trim(), out var ip) &&
                ip.AddressFamily == AddressFamily.InterNetwork &&
                !result.Contains(ip))
            {
                result.Add(ip);
            }
        }

        if (options.PreferAdapterDnsAsBootstrap && adapter != null)
        {
            foreach (var d in adapter.CurrentIpv4Dns)
                AddIfValid(d);
        }

        if (options.BootstrapDnsServers != null)
        {
            foreach (var d in options.BootstrapDnsServers)
                AddIfValid(d);
        }

        if (!options.PreferAdapterDnsAsBootstrap && adapter != null)
        {
            foreach (var d in adapter.CurrentIpv4Dns)
                AddIfValid(d);
        }

        if (result.Count == 0)
        {
            AddIfValid("223.5.5.5");
            AddIfValid("119.29.29.29");
        }

        return result;
    }

    private static async Task<IPAddress?> QueryBootstrapUdpAsync(
        IPAddress bootstrapIp,
        string host,
        NetworkAdapterInfo? adapter,
        int timeoutMs,
        CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (adapter != null)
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
                {
                    socket.Bind(new IPEndPoint(adapter.PrimaryIpv4, 0));
                }
            }

            var (packet, txId) = DnsPacketBuilder.BuildQuery(host, DnsPacketBuilder.TypeA);
            var remote = new IPEndPoint(bootstrapIp, 53);
            var buf = new byte[1024];

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            await socket.SendToAsync(packet, SocketFlags.None, remote, cts.Token);
            var recv = await socket.ReceiveFromAsync(buf, SocketFlags.None, remote, cts.Token);
            var parsed = DnsPacketBuilder.ParseFullResponse(buf, recv.ReceivedBytes, txId);
            if (parsed.IsValid && parsed.Rcode == 0 && parsed.FirstIp != null && IPAddress.TryParse(parsed.FirstIp, out var resolved))
            {
                return resolved;
            }
        }
        catch { }

        return null;
    }
}
