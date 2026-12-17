using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace ZhenDeDnsBench.Services;

public record DnsParsedResponse(
    bool IsValid,
    int Rcode,
    List<string> ResolvedIps,
    string? ErrorReason)
{
    public string? FirstIp => ResolvedIps.Count > 0 ? ResolvedIps[0] : null;
}

public static class DnsPacketBuilder
{
    public const ushort TypeA = 1;
    public const ushort TypeAAAA = 28;

    public static (byte[] Packet, ushort TransactionId) BuildQuery(string domain, ushort qType = TypeA)
    {
        ushort txId = (ushort)Random.Shared.Next(1, 65535);
        using var ms = new MemoryStream(64);

        // Header (12 bytes)
        WriteUInt16BigEndian(ms, txId);
        WriteUInt16BigEndian(ms, 0x0100); // Standard query, RD=1 (Recursion Desired)
        WriteUInt16BigEndian(ms, 1);      // QDCOUNT = 1
        WriteUInt16BigEndian(ms, 0);      // ANCOUNT = 0
        WriteUInt16BigEndian(ms, 0);      // NSCOUNT = 0
        WriteUInt16BigEndian(ms, 0);      // ARCOUNT = 0

        // Question: QNAME (supports IDN Punycode and enforces RFC 1035 1..63 byte label limits)
        string asciiDomain = domain.Trim().TrimEnd('.');
        try
        {
            asciiDomain = new IdnMapping().GetAscii(asciiDomain);
        }
        catch { }

        var labels = asciiDomain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            int len = Math.Min(bytes.Length, 63);
            if (len <= 0) continue;
            ms.WriteByte((byte)len);
            ms.Write(bytes, 0, len);
        }
        ms.WriteByte(0); // Root terminator

        WriteUInt16BigEndian(ms, qType); // QTYPE
        WriteUInt16BigEndian(ms, 1);     // QCLASS = IN

        return (ms.ToArray(), txId);
    }

    public static (bool IsValid, string? ResolvedIp, string? ErrorReason) ParseResponse(
        byte[] buffer,
        int length,
        ushort expectedTxId)
    {
        var full = ParseFullResponse(buffer, length, expectedTxId);
        return (full.IsValid && full.Rcode == 0, full.FirstIp, full.ErrorReason);
    }

    public static DnsParsedResponse ParseFullResponse(
        byte[] buffer,
        int length,
        ushort expectedTxId)
    {
        var ips = new List<string>();
        if (length < 12)
            return new DnsParsedResponse(false, -1, ips, "响应报文过短");

        ushort txId = ReadUInt16BigEndian(buffer, 0);
        if (txId != expectedTxId)
            return new DnsParsedResponse(false, -1, ips, "事务ID不匹配");

        ushort flags = ReadUInt16BigEndian(buffer, 2);
        bool isResponse = (flags & 0x8000) != 0;
        int rcode = flags & 0x000F;
        if (!isResponse)
            return new DnsParsedResponse(false, -1, ips, "非DNS响应包");

        string? rcodeErr = rcode switch
        {
            0 => null,
            1 => "FORMERR",
            2 => "SERVFAIL",
            3 => "NXDOMAIN",
            5 => "REFUSED",
            _ => $"RCODE={rcode}"
        };

        ushort qdCount = ReadUInt16BigEndian(buffer, 4);
        ushort anCount = ReadUInt16BigEndian(buffer, 6);

        int offset = 12;
        for (int i = 0; i < qdCount; i++)
        {
            offset = SkipDomainName(buffer, offset, length);
            if (offset < 0 || offset + 4 > length)
                return new DnsParsedResponse(true, rcode, ips, rcodeErr);
            offset += 4;
        }

        for (int i = 0; i < anCount && offset < length; i++)
        {
            offset = SkipDomainName(buffer, offset, length);
            if (offset < 0 || offset + 10 > length)
                break;

            ushort type = ReadUInt16BigEndian(buffer, offset);
            ushort rdLength = ReadUInt16BigEndian(buffer, offset + 8);
            offset += 10;

            if (offset + rdLength > length)
                break;

            if (type == TypeA && rdLength == 4)
            {
                var ip = new IPAddress(buffer.AsSpan(offset, 4)).ToString();
                if (!ips.Contains(ip)) ips.Add(ip);
            }
            else if (type == TypeAAAA && rdLength == 16)
            {
                var ip = new IPAddress(buffer.AsSpan(offset, 16)).ToString();
                if (!ips.Contains(ip)) ips.Add(ip);
            }

            offset += rdLength;
        }

        return new DnsParsedResponse(true, rcode, ips, rcodeErr);
    }

    private static int SkipDomainName(byte[] buffer, int offset, int length)
    {
        int safety = 0;
        while (offset < length && safety++ < 128)
        {
            byte b = buffer[offset];
            if (b == 0)
                return offset + 1;
            if ((b & 0xC0) == 0xC0)
                return offset + 2 <= length ? offset + 2 : -1;
            if ((b & 0xC0) != 0)
                return -1;
            if (offset + 1 + b > length)
                return -1;
            offset += 1 + b;
        }
        return -1;
    }

    private static void WriteUInt16BigEndian(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value & 0xFF));
    }

    private static ushort ReadUInt16BigEndian(byte[] buffer, int offset)
        => (ushort)((buffer[offset] << 8) | buffer[offset + 1]);
}
