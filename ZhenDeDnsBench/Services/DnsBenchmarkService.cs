#pragma warning disable CA2252
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public record BenchmarkProgress(int Completed, int Total, DnsNodeItem? LastNode = null);

public class DnsBenchmarkService
{
    private const int IP_UNICAST_IF = 31;
    private const int IPV6_UNICAST_IF = 31;
    private readonly DnsPollutionService _pollutionService = new();
    private readonly BootstrapDnsResolver _bootstrapResolver = new();

    private record SingleEndpointOutcome(
        double? AvgMs,
        double? MinMs,
        double? MaxMs,
        double? PacketLoss,
        double? PingMs,
        string Status,
        string ResolvedSample,
        string PollutionStatus,
        string PollutionDetail,
        PollutionLevel PollutionLevel);

    public async Task RunBenchmarkAsync(
        IList<DnsNodeItem> targets,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        Action<Action> marshalToUi,
        IProgress<BenchmarkProgress>? progress,
        CancellationToken cancellationToken)
    {
        int total = targets.Count;
        if (total == 0) return;

        _bootstrapResolver.ClearCache();

        var domains = options.TestDomains
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim())
            .ToList();
        if (domains.Count == 0)
            domains.Add("www.baidu.com");

        int rounds = Math.Clamp(options.RoundsPerNode, 1, 10);
        int timeoutMs = Math.Clamp(options.TimeoutMs, 300, 10000);
        int concurrency = Math.Clamp(options.Concurrency, 1, 64);

        marshalToUi(() =>
        {
            foreach (var node in targets)
            {
                node.ResetResult();
                node.Status = "等待测速";
            }
        });

        var cache = new ConcurrentDictionary<string, Task<SingleEndpointOutcome>>(StringComparer.OrdinalIgnoreCase);
        using var semaphore = new SemaphoreSlim(concurrency, concurrency);
        int completedCount = 0;

        var tasks = targets.Select(async node =>
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            string effectiveTransport = node.IsEncrypted
                ? node.Transport
                : (node.Transport == "TCP" ? "TCP" : (options.PlainDnsTransport == "TCP" ? "TCP" : "UDP"));

            string cacheKey = $"{effectiveTransport}|{node.DisplayAddress}";

            try
            {
                var outcome = await cache.GetOrAdd(cacheKey, _ =>
                    MeasureEndpointWithThrottleAsync(node, effectiveTransport, adapter, options, domains, rounds, timeoutMs, semaphore, marshalToUi, cancellationToken));

                marshalToUi(() =>
                {
                    node.AvgMs = outcome.AvgMs;
                    node.MinMs = outcome.MinMs;
                    node.MaxMs = outcome.MaxMs;
                    node.PacketLoss = outcome.PacketLoss;
                    node.PingMs = outcome.PingMs;
                    node.Status = outcome.Status;
                    node.ResolvedSample = outcome.ResolvedSample;
                    node.PollutionStatus = outcome.PollutionStatus;
                    node.PollutionDetail = outcome.PollutionDetail;
                    node.PollutionLevel = outcome.PollutionLevel;
                });
            }
            catch (OperationCanceledException)
            {
                marshalToUi(() =>
                {
                    if (node.Status is "等待测速" or "测速中")
                        node.Status = "已取消";
                });
            }
            finally
            {
                int done = Interlocked.Increment(ref completedCount);
                progress?.Report(new BenchmarkProgress(done, total, node));
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
    }

    private async Task<SingleEndpointOutcome> MeasureEndpointWithThrottleAsync(
        DnsNodeItem sampleNode,
        string effectiveTransport,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        List<string> domains,
        int rounds,
        int timeoutMs,
        SemaphoreSlim semaphore,
        Action<Action> marshalToUi,
        CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        try
        {
            marshalToUi(() => sampleNode.Status = "测速中");
            return effectiveTransport switch
            {
                "DoH" => await MeasureDohAsync(sampleNode.DisplayAddress, adapter, options, domains, rounds, Math.Max(timeoutMs, 2800), ct),
                "DoT" => await MeasureDotAsync(sampleNode.DisplayAddress, adapter, options, domains, rounds, Math.Max(timeoutMs, 2800), ct),
                "DoQ" => await MeasureDoqAsync(sampleNode.DisplayAddress, adapter, options, domains, rounds, Math.Max(timeoutMs, 3000), ct),
                "TCP" => await MeasurePlainIpAsync(sampleNode.DisplayAddress, useTcp: true, adapter, domains, rounds, Math.Max(timeoutMs, 2000), options.EnablePing, options.EnablePollutionCheck, ct),
                _     => await MeasurePlainIpAsync(sampleNode.Ip, useTcp: false, adapter, domains, rounds, timeoutMs, options.EnablePing, options.EnablePollutionCheck, ct)
            };
        }
        finally
        {
            semaphore.Release();
        }
    }

    #region Plain UDP / TCP DNS

    private async Task<SingleEndpointOutcome> MeasurePlainIpAsync(
        string dnsIpOrEndpoint,
        bool useTcp,
        NetworkAdapterInfo adapter,
        List<string> domains,
        int rounds,
        int timeoutMs,
        bool enablePing,
        bool enablePollutionCheck,
        CancellationToken ct)
    {
        int port = 53;
        string hostStr = dnsIpOrEndpoint;
        if (dnsIpOrEndpoint.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            var parsedEp = DnsRepositoryService.ParseEndpointInput(dnsIpOrEndpoint);
            if (!parsedEp.IsValid) return ErrorOutcome("格式错误", dnsIpOrEndpoint);
            hostStr = parsedEp.Host;
            port = parsedEp.Port;
        }

        if (!IPAddress.TryParse(hostStr, out var dnsIp))
            return ErrorOutcome("格式错误", string.Empty);

        bool isIpv6 = dnsIp.AddressFamily == AddressFamily.InterNetworkV6;

        if (!adapter.IsUp)
            return ErrorOutcome("网卡断开", string.Empty);
        if (isIpv6 && !adapter.HasGlobalIpv6 && adapter.PrimaryIpv6 == null)
            return new SingleEndpointOutcome(null, null, null, null, null, "无IPv6", string.Empty, "-", string.Empty, PollutionLevel.None);
        if (!isIpv6 && adapter.PrimaryIpv4 == null)
            return new SingleEndpointOutcome(null, null, null, null, null, "无IPv4", string.Empty, "-", string.Empty, PollutionLevel.None);

        var latencies = new List<double>(rounds);
        string? resolvedSample = null;
        string? lastError = null;

        for (int r = 0; r < rounds; r++)
        {
            ct.ThrowIfCancellationRequested();
            string domain = domains[r % domains.Count];
            var (success, rttMs, resolved, error) = useTcp
                ? await QueryTcpOnceAsync(dnsIp, port, isIpv6, adapter, domain, timeoutMs, ct)
                : await QueryUdpOnceAsync(dnsIp, isIpv6, adapter, domain, timeoutMs, ct);

            if (success)
            {
                latencies.Add(rttMs);
                if (resolvedSample == null && !string.IsNullOrWhiteSpace(resolved))
                    resolvedSample = $"{domain} -> {resolved}";
            }
            else
            {
                lastError = error;
            }
        }

        double? pingMs = null;
        if (enablePing && !ct.IsCancellationRequested)
            pingMs = await TryPingAsync(dnsIp, timeoutMs, ct);

        double lossPct = (rounds - latencies.Count) * 100.0 / rounds;

        if (latencies.Count == 0)
        {
            string status = lastError switch
            {
                "REFUSED" => "拒绝查询",
                "SERVFAIL" => "解析失败",
                "无IPv6路由" => "无IPv6",
                _ => (pingMs.HasValue && pingMs.Value >= 0) ? "拒绝外网解析" : "超时"
            };
            string detail = status == "拒绝外网解析"
                ? $"ICMP Ping 仅 {pingMs:0} ms，但该 DNS 拦截了当前网络的 {(useTcp ? "TCP" : "UDP")}/53 解析请求"
                : (lastError ?? string.Empty);
            return new SingleEndpointOutcome(null, null, null, 100, pingMs, status, detail, "-", string.Empty, PollutionLevel.None);
        }

        double avg = latencies.Average();
        double min = latencies.Min();
        double max = latencies.Max();
        string okStatus = lossPct > 0 ? $"部分丢包({lossPct:0}%)" : "正常";

        string polStatus = "-";
        string polDetail = string.Empty;
        PollutionLevel polLevel = PollutionLevel.None;

        if (enablePollutionCheck && !ct.IsCancellationRequested)
        {
            var pol = await _pollutionService.CheckNodeAsync(dnsIp, adapter, timeoutMs, ct);
            polStatus = pol.Label;
            polDetail = pol.Detail;
            polLevel = pol.Level;
        }

        return new SingleEndpointOutcome(avg, min, max, lossPct, pingMs, okStatus, resolvedSample ?? "解析成功", polStatus, polDetail, polLevel);
    }

    private static async Task<(bool Success, double RttMs, string? ResolvedIp, string? Error)> QueryUdpOnceAsync(
        IPAddress dnsServerIp,
        bool isIpv6,
        NetworkAdapterInfo adapter,
        string domain,
        int timeoutMs,
        CancellationToken ct)
    {
        using var socket = new Socket(
            isIpv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp);

        try
        {
            BindSocketToAdapter(socket, isIpv6, adapter);

            var (packet, txId) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
            var remoteEp = new IPEndPoint(dnsServerIp, 53);
            var receiveBuffer = new byte[1024];

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            var sw = Stopwatch.StartNew();
            await socket.SendToAsync(packet, SocketFlags.None, remoteEp, timeoutCts.Token);
            var recvResult = await socket.ReceiveFromAsync(receiveBuffer, SocketFlags.None, remoteEp, timeoutCts.Token);
            sw.Stop();

            var (valid, resolvedIp, errReason) = DnsPacketBuilder.ParseResponse(receiveBuffer, recvResult.ReceivedBytes, txId);
            return valid ? (true, sw.Elapsed.TotalMilliseconds, resolvedIp, null) : (false, 0, null, errReason ?? "响应异常");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, 0, null, "超时"); }
        catch (SocketException sex)
        {
            if (isIpv6 && sex.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.HostUnreachable)
                return (false, 0, null, "无IPv6路由");
            return (false, 0, null, sex.SocketErrorCode.ToString());
        }
        catch { return (false, 0, null, "失败"); }
    }

    private static async Task<(bool Success, double RttMs, string? ResolvedIp, string? Error)> QueryTcpOnceAsync(
        IPAddress dnsServerIp,
        int port,
        bool isIpv6,
        NetworkAdapterInfo adapter,
        string domain,
        int timeoutMs,
        CancellationToken ct)
    {
        using var socket = new Socket(
            isIpv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork,
            SocketType.Stream,
            ProtocolType.Tcp);
        socket.NoDelay = true;

        try
        {
            BindSocketToAdapter(socket, isIpv6, adapter);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            var sw = Stopwatch.StartNew();
            await socket.ConnectAsync(new IPEndPoint(dnsServerIp, port), timeoutCts.Token);

            using var stream = new NetworkStream(socket, ownsSocket: false);
            var (pkt, txId) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
            var framed = PrefixLength16(pkt);

            await stream.WriteAsync(framed, timeoutCts.Token);
            await stream.FlushAsync(timeoutCts.Token);

            var resp = await ReadLengthPrefixedDnsAsync(stream, timeoutCts.Token);
            sw.Stop();

            var (valid, resolvedIp, errReason) = DnsPacketBuilder.ParseResponse(resp, resp.Length, txId);
            return valid ? (true, sw.Elapsed.TotalMilliseconds, resolvedIp, null) : (false, 0, null, errReason ?? "响应异常");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, 0, null, "超时"); }
        catch (SocketException sex) { return (false, 0, null, sex.SocketErrorCode.ToString()); }
        catch { return (false, 0, null, "失败"); }
    }

    #endregion

    #region Encrypted DNS: DoH (RFC 8484), DoT (RFC 7858), DoQ (RFC 9250)

    private async Task<SingleEndpointOutcome> MeasureDohAsync(
        string endpointUrl,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        List<string> domains,
        int rounds,
        int timeoutMs,
        CancellationToken ct)
    {
        if (!adapter.IsUp) return ErrorOutcome("网卡断开", string.Empty);
        if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri)) return ErrorOutcome("格式错误", endpointUrl);

        var targetIp = await _bootstrapResolver.ResolveHostAsync(uri.Host, adapter, options, timeoutMs, ct);
        if (targetIp == null)
            return ErrorOutcome("Bootstrap失败", $"无法通过 Bootstrap DNS 解析 {uri.Host}");

        bool isIpv6 = targetIp.AddressFamily == AddressFamily.InterNetworkV6;
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromSeconds(10),
            ConnectTimeout = TimeSpan.FromMilliseconds(timeoutMs),
            ConnectCallback = async (context, token) =>
            {
                var sock = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    BindSocketToAdapter(sock, isIpv6, adapter);
                    await sock.ConnectAsync(new IPEndPoint(targetIp, context.DnsEndPoint.Port), token);
                    return new NetworkStream(sock, ownsSocket: true);
                }
                catch
                {
                    sock.Dispose();
                    throw;
                }
            }
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
        var latencies = new List<double>(rounds);
        string? resolvedSample = null;
        string? lastError = null;

        for (int r = 0; r < rounds; r++)
        {
            ct.ThrowIfCancellationRequested();
            string domain = domains[r % domains.Count];
            try
            {
                var (pkt, txId) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
                using var req = new HttpRequestMessage(HttpMethod.Post, uri);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
                req.Content = new ByteArrayContent(pkt);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");

                var sw = Stopwatch.StartNew();
                using var resp = await http.SendAsync(req, ct);
                var respBytes = await resp.Content.ReadAsByteArrayAsync(ct);
                sw.Stop();

                if (!resp.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)resp.StatusCode}";
                    continue;
                }

                var (valid, resolvedIp, err) = DnsPacketBuilder.ParseResponse(respBytes, respBytes.Length, txId);
                if (valid)
                {
                    latencies.Add(sw.Elapsed.TotalMilliseconds);
                    resolvedSample ??= $"{domain} -> {resolvedIp} (Bootstrap: {targetIp})";
                }
                else
                {
                    lastError = err ?? "DoH响应异常";
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lastError = "超时"; }
            catch (HttpRequestException hex) { lastError = hex.InnerException?.Message ?? hex.Message; }
            catch (Exception ex) { lastError = ex.Message; }
        }

        return BuildEncryptedOutcome(latencies, rounds, resolvedSample, lastError, "DoH", options.EnablePing ? await TryPingAsync(targetIp, timeoutMs, ct) : null);
    }

    private async Task<SingleEndpointOutcome> MeasureDotAsync(
        string endpointUrl,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        List<string> domains,
        int rounds,
        int timeoutMs,
        CancellationToken ct)
    {
        if (!adapter.IsUp) return ErrorOutcome("网卡断开", string.Empty);
        var parsedEp = DnsRepositoryService.ParseEndpointInput(endpointUrl);
        if (!parsedEp.IsValid) return ErrorOutcome("格式错误", endpointUrl);

        var targetIp = await _bootstrapResolver.ResolveHostAsync(parsedEp.Host, adapter, options, timeoutMs, ct);
        if (targetIp == null)
            return ErrorOutcome("Bootstrap失败", $"无法通过 Bootstrap DNS 解析 {parsedEp.Host}");

        bool isIpv6 = targetIp.AddressFamily == AddressFamily.InterNetworkV6;
        var latencies = new List<double>(rounds);
        string? resolvedSample = null;
        string? lastError = null;

        try
        {
            using var socket = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            BindSocketToAdapter(socket, isIpv6, adapter);

            using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connCts.CancelAfter(timeoutMs);

            var handshakeSw = Stopwatch.StartNew();
            await socket.ConnectAsync(new IPEndPoint(targetIp, parsedEp.Port), connCts.Token);
            using var netStream = new NetworkStream(socket, ownsSocket: false);
            using var sslStream = new SslStream(netStream, leaveInnerStreamOpen: false);
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = parsedEp.Host
            }, connCts.Token);
            handshakeSw.Stop();

            string tlsInfo = sslStream.SslProtocol.ToString();

            for (int r = 0; r < rounds; r++)
            {
                ct.ThrowIfCancellationRequested();
                string domain = domains[r % domains.Count];
                using var roundCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                roundCts.CancelAfter(timeoutMs);

                try
                {
                    var (pkt, txId) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
                    var framed = PrefixLength16(pkt);

                    var sw = Stopwatch.StartNew();
                    await sslStream.WriteAsync(framed, roundCts.Token);
                    await sslStream.FlushAsync(roundCts.Token);
                    var resp = await ReadLengthPrefixedDnsAsync(sslStream, roundCts.Token);
                    sw.Stop();

                    var (valid, resolvedIp, err) = DnsPacketBuilder.ParseResponse(resp, resp.Length, txId);
                    if (valid)
                    {
                        // Include initial handshake on round 0 so latency reflects real connection + query cost cleanly
                        double rtt = r == 0 ? sw.Elapsed.TotalMilliseconds + handshakeSw.Elapsed.TotalMilliseconds : sw.Elapsed.TotalMilliseconds;
                        latencies.Add(rtt);
                        resolvedSample ??= $"{domain} -> {resolvedIp} ({tlsInfo}, 握手 {handshakeSw.Elapsed.TotalMilliseconds:0}ms, IP: {targetIp})";
                    }
                    else
                    {
                        lastError = err ?? "响应异常";
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lastError = "超时"; break; }
                catch (Exception ex) { lastError = ex.Message; break; }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lastError = "超时"; }
        catch (Exception ex) { lastError = $"握手失败: {ex.Message}"; }

        return BuildEncryptedOutcome(latencies, rounds, resolvedSample, lastError, "DoT", options.EnablePing ? await TryPingAsync(targetIp, timeoutMs, ct) : null);
    }

    private async Task<SingleEndpointOutcome> MeasureDoqAsync(
        string endpointUrl,
        NetworkAdapterInfo adapter,
        BenchmarkOptions options,
        List<string> domains,
        int rounds,
        int timeoutMs,
        CancellationToken ct)
    {
        if (!adapter.IsUp) return ErrorOutcome("网卡断开", string.Empty);
        if (!SafeIsQuicSupported())
            return ErrorOutcome("不支持QUIC", "当前 Windows 系统或 msquic 运行库不支持 QUIC/DoQ，请点击顶部「断网/DoQ诊断」查看详情");

        var parsedEp = DnsRepositoryService.ParseEndpointInput(endpointUrl);
        if (!parsedEp.IsValid) return ErrorOutcome("格式错误", endpointUrl);

        var targetIp = await _bootstrapResolver.ResolveHostAsync(parsedEp.Host, adapter, options, timeoutMs, ct);
        if (targetIp == null)
            return ErrorOutcome("Bootstrap失败", $"无法通过 Bootstrap DNS 解析 {parsedEp.Host}");

        var latencies = new List<double>(rounds);
        string? resolvedSample = null;
        string? lastError = null;

        try
        {
            var quicOpts = new QuicClientConnectionOptions
            {
                RemoteEndPoint = new IPEndPoint(targetIp, parsedEp.Port),
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = parsedEp.Host,
                    ApplicationProtocols = new List<SslApplicationProtocol>
                    {
                        new SslApplicationProtocol("doq"),
                        new SslApplicationProtocol("doq-i02")
                    }
                }
            };

            if (targetIp.AddressFamily == AddressFamily.InterNetwork && adapter.PrimaryIpv4 != null)
            {
                quicOpts.LocalEndPoint = new IPEndPoint(adapter.PrimaryIpv4, 0);
            }
            else if (targetIp.AddressFamily == AddressFamily.InterNetworkV6 && adapter.PrimaryIpv6 != null)
            {
                quicOpts.LocalEndPoint = new IPEndPoint(adapter.PrimaryIpv6, 0);
            }

            using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connCts.CancelAfter(timeoutMs);

            var handshakeSw = Stopwatch.StartNew();
            await using var conn = await QuicConnection.ConnectAsync(quicOpts, connCts.Token);
            handshakeSw.Stop();

            for (int r = 0; r < rounds; r++)
            {
                ct.ThrowIfCancellationRequested();
                string domain = domains[r % domains.Count];
                using var roundCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                roundCts.CancelAfter(timeoutMs);

                try
                {
                    var sw = Stopwatch.StartNew();
                    await using var stream = await conn.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, roundCts.Token);

                    var (pkt, _) = DnsPacketBuilder.BuildQuery(domain, DnsPacketBuilder.TypeA);
                    // RFC 9250 §4.2.1 requires Message ID = 0 for DoQ
                    pkt[0] = 0;
                    pkt[1] = 0;
                    var framed = PrefixLength16(pkt);

                    await stream.WriteAsync(framed, completeWrites: true, roundCts.Token);
                    var resp = await ReadLengthPrefixedDnsAsync(stream, roundCts.Token);
                    sw.Stop();

                    var (valid, resolvedIp, err) = DnsPacketBuilder.ParseResponse(resp, resp.Length, 0);
                    if (valid)
                    {
                        double rtt = r == 0 ? sw.Elapsed.TotalMilliseconds + handshakeSw.Elapsed.TotalMilliseconds : sw.Elapsed.TotalMilliseconds;
                        latencies.Add(rtt);
                        resolvedSample ??= $"{domain} -> {resolvedIp} (ALPN={conn.NegotiatedApplicationProtocol}, 握手 {handshakeSw.Elapsed.TotalMilliseconds:0}ms, IP: {targetIp})";
                    }
                    else
                    {
                        lastError = err ?? "DoQ响应异常";
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lastError = "超时"; break; }
                catch (Exception ex) { lastError = ex.Message; break; }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lastError = "超时"; }
        catch (Exception ex) { lastError = $"QUIC握手失败: {ex.Message}"; }

        return BuildEncryptedOutcome(latencies, rounds, resolvedSample, lastError, "DoQ", options.EnablePing ? await TryPingAsync(targetIp, timeoutMs, ct) : null);
    }

    private static SingleEndpointOutcome BuildEncryptedOutcome(
        List<double> latencies,
        int rounds,
        string? resolvedSample,
        string? lastError,
        string protocolName,
        double? pingMs)
    {
        double lossPct = (rounds - latencies.Count) * 100.0 / rounds;
        if (latencies.Count == 0)
        {
            string status = lastError?.Contains("握手") == true ? "握手失败" : "超时";
            return new SingleEndpointOutcome(null, null, null, 100, pingMs, status, lastError ?? $"{protocolName} 请求超时", "-", string.Empty, PollutionLevel.None);
        }

        string okStatus = lossPct > 0 ? $"部分丢包({lossPct:0}%)" : "正常";
        return new SingleEndpointOutcome(
            latencies.Average(),
            latencies.Min(),
            latencies.Max(),
            lossPct,
            pingMs,
            okStatus,
            resolvedSample ?? $"{protocolName} 解析成功",
            "加密传输",
            $"{protocolName} 全程加密通道，免疫本地明文 UDP/53 劫持与抢答污染",
            PollutionLevel.Clean);
    }

    #endregion

    #region Helpers

    internal static bool SafeIsQuicSupported()
    {
        try { return QuicConnection.IsSupported; }
        catch { return false; }
    }

    private static SingleEndpointOutcome ErrorOutcome(string status, string detail)
        => new(null, null, null, 100, null, status, detail, "-", string.Empty, PollutionLevel.None);

    private static void BindSocketToAdapter(Socket socket, bool isIpv6, NetworkAdapterInfo adapter)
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
            {
                socket.Bind(new IPEndPoint(adapter.PrimaryIpv4, 0));
            }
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
            {
                socket.Bind(new IPEndPoint(adapter.PrimaryIpv6, 0));
            }
        }
    }

    private static byte[] PrefixLength16(byte[] payload)
    {
        var framed = new byte[2 + payload.Length];
        framed[0] = (byte)(payload.Length >> 8);
        framed[1] = (byte)(payload.Length & 0xFF);
        Buffer.BlockCopy(payload, 0, framed, 2, payload.Length);
        return framed;
    }

    private static async Task<byte[]> ReadLengthPrefixedDnsAsync(Stream stream, CancellationToken ct)
    {
        var lenBuf = new byte[2];
        await stream.ReadExactlyAsync(lenBuf, ct);
        int respLen = (lenBuf[0] << 8) | lenBuf[1];
        if (respLen <= 0 || respLen > 65535)
            throw new IOException("DNS 响应长度无效");

        var respBuf = new byte[respLen];
        await stream.ReadExactlyAsync(respBuf, ct);
        return respBuf;
    }

    private static async Task<double?> TryPingAsync(IPAddress targetIp, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            using var reg = ct.Register(() =>
            {
                try { ping.SendAsyncCancel(); } catch { }
            });
            var reply = await ping.SendPingAsync(targetIp, timeoutMs);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : -1;
        }
        catch
        {
            return -1;
        }
    }

    #endregion
}
