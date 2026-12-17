using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Models;

public enum LatencyTier
{
    None,
    Fast,
    Medium,
    Slow,
    Error
}

public class DnsNodeItem : INotifyPropertyChanged
{
    private string _id = string.Empty;
    private string _name = string.Empty;
    private string _groupName = string.Empty;
    private string _ip = string.Empty;
    private string _endpoint = string.Empty;
    private string _ipVersion = "IPv4";
    private string _transport = "UDP"; // UDP, TCP, DoH, DoT, DoQ
    private string _category = "国内公共";
    private string _isp = "公共";
    private string _province = "全国";
    private string _role = "首选";
    private bool _isCustom;

    private double? _avgMs;
    private double? _minMs;
    private double? _maxMs;
    private double? _packetLoss;
    private double? _pingMs;
    private string _status = "待测";
    private string _resolvedSample = string.Empty;
    private string _pollutionStatus = "-";
    private string _pollutionDetail = string.Empty;
    private PollutionLevel _pollutionLevel = PollutionLevel.None;
    private bool _isSelectedPrimary;
    private bool _isSelectedSecondary;

    [JsonPropertyName("id")]
    public string Id { get => _id; set => SetField(ref _id, value); }

    [JsonPropertyName("name")]
    public string Name { get => _name; set => SetField(ref _name, value); }

    [JsonPropertyName("groupName")]
    public string GroupName { get => _groupName; set => SetField(ref _groupName, value); }

    [JsonPropertyName("ip")]
    public string Ip { get => _ip; set { if (SetField(ref _ip, value)) OnPropertyChanged(nameof(DisplayAddress)); } }

    [JsonPropertyName("endpoint")]
    public string Endpoint { get => _endpoint; set { if (SetField(ref _endpoint, value)) OnPropertyChanged(nameof(DisplayAddress)); } }

    [JsonPropertyName("ipVersion")]
    public string IpVersion { get => _ipVersion; set { if (SetField(ref _ipVersion, value)) OnPropertyChanged(nameof(ProtocolDisplay)); } }

    [JsonPropertyName("transport")]
    public string Transport
    {
        get => _transport;
        set
        {
            if (SetField(ref _transport, value))
            {
                OnPropertyChanged(nameof(IsEncrypted));
                OnPropertyChanged(nameof(IsPlainIp));
                OnPropertyChanged(nameof(ProtocolDisplay));
            }
        }
    }

    [JsonIgnore]
    public string DisplayAddress => !string.IsNullOrWhiteSpace(Endpoint) ? Endpoint : Ip;

    [JsonIgnore]
    public bool IsEncrypted => Transport is "DoH" or "DoT" or "DoQ";

    [JsonIgnore]
    public bool IsPlainIp => !IsEncrypted;

    [JsonIgnore]
    public string ProtocolDisplay => IsEncrypted ? Transport : $"{IpVersion}·{Transport}";

    [JsonPropertyName("category")]
    public string Category { get => _category; set => SetField(ref _category, value); }

    [JsonPropertyName("isp")]
    public string Isp { get => _isp; set => SetField(ref _isp, value); }

    [JsonPropertyName("province")]
    public string Province { get => _province; set => SetField(ref _province, value); }

    [JsonPropertyName("role")]
    public string Role { get => _role; set => SetField(ref _role, value); }

    [JsonPropertyName("isCustom")]
    public bool IsCustom { get => _isCustom; set => SetField(ref _isCustom, value); }

    [JsonIgnore]
    public string RegionDisplay => Category switch
    {
        "省级运营商" => $"{Province} · {Isp}",
        "自定义" => string.IsNullOrWhiteSpace(Province) || Province == "自定义" ? "自定义节点" : $"自定义 · {Province}",
        _ => Isp is "公共" or "海外" ? Category : $"{Category} · {Isp}"
    };

    [JsonIgnore]
    public double? AvgMs
    {
        get => _avgMs;
        set
        {
            if (SetField(ref _avgMs, value))
            {
                OnPropertyChanged(nameof(AvgMsDisplay));
                OnPropertyChanged(nameof(SortAvgMs));
                OnPropertyChanged(nameof(SortAvgMsDesc));
                OnPropertyChanged(nameof(SortBucket));
                OnPropertyChanged(nameof(LatencyTier));
            }
        }
    }

    [JsonIgnore]
    public double? MinMs
    {
        get => _minMs;
        set
        {
            if (SetField(ref _minMs, value))
            {
                OnPropertyChanged(nameof(MinMaxDisplay));
            }
        }
    }

    [JsonIgnore]
    public double? MaxMs
    {
        get => _maxMs;
        set
        {
            if (SetField(ref _maxMs, value))
            {
                OnPropertyChanged(nameof(MinMaxDisplay));
            }
        }
    }

    [JsonIgnore]
    public double? PacketLoss
    {
        get => _packetLoss;
        set
        {
            if (SetField(ref _packetLoss, value))
            {
                OnPropertyChanged(nameof(PacketLossDisplay));
            }
        }
    }

    [JsonIgnore]
    public double? PingMs
    {
        get => _pingMs;
        set
        {
            if (SetField(ref _pingMs, value))
            {
                OnPropertyChanged(nameof(PingMsDisplay));
            }
        }
    }

    [JsonIgnore]
    public string Status
    {
        get => _status;
        set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(SortBucket));
                OnPropertyChanged(nameof(LatencyTier));
            }
        }
    }

    [JsonIgnore]
    public string ResolvedSample
    {
        get => _resolvedSample;
        set => SetField(ref _resolvedSample, value);
    }

    [JsonIgnore]
    public string PollutionStatus
    {
        get => _pollutionStatus;
        set => SetField(ref _pollutionStatus, value);
    }

    [JsonIgnore]
    public string PollutionDetail
    {
        get => _pollutionDetail;
        set => SetField(ref _pollutionDetail, value);
    }

    [JsonIgnore]
    public PollutionLevel PollutionLevel
    {
        get => _pollutionLevel;
        set => SetField(ref _pollutionLevel, value);
    }

    [JsonIgnore]
    public bool IsSelectedPrimary
    {
        get => _isSelectedPrimary;
        set => SetField(ref _isSelectedPrimary, value);
    }

    [JsonIgnore]
    public bool IsSelectedSecondary
    {
        get => _isSelectedSecondary;
        set => SetField(ref _isSelectedSecondary, value);
    }

    [JsonIgnore]
    public double SortAvgMs => AvgMs ?? double.MaxValue;

    /// <summary>
    /// Ensures valid nodes always stay above timeout/error/no-IPv6/untested nodes in BOTH Asc and Desc latency sorting.
    /// </summary>
    [JsonIgnore]
    public int SortBucket
    {
        get
        {
            if (AvgMs.HasValue) return 0;
            if (Status is "超时" or "拒绝查询" or "拒绝外网解析" or "解析失败" or "失败" or "握手失败" or "Bootstrap失败") return 1;
            if (Status is "无IPv6" or "无IPv4" or "网卡断开" or "不支持QUIC") return 2;
            return 3;
        }
    }

    [JsonIgnore]
    public double SortAvgMsDesc => AvgMs.HasValue ? -AvgMs.Value : double.MaxValue;

    [JsonIgnore]
    public string AvgMsDisplay => AvgMs.HasValue ? $"{AvgMs.Value:0.0} ms" : "-";

    [JsonIgnore]
    public string MinMaxDisplay => (MinMs.HasValue && MaxMs.HasValue)
        ? $"{MinMs.Value:0.0} / {MaxMs.Value:0.0} ms"
        : "-";

    [JsonIgnore]
    public string PacketLossDisplay => PacketLoss.HasValue ? $"{PacketLoss.Value:0}%" : "-";

    [JsonIgnore]
    public string PingMsDisplay => PingMs.HasValue
        ? (PingMs.Value < 0 ? "禁Ping/超时" : $"{PingMs.Value:0.0} ms")
        : "-";

    [JsonIgnore]
    public LatencyTier LatencyTier
    {
        get
        {
            if (Status is "超时" or "失败" or "无IPv6" or "无IPv4" or "拒绝查询" or "拒绝外网解析" or "解析失败" or "网卡断开" or "不支持QUIC" or "Bootstrap失败" or "握手失败") return LatencyTier.Error;
            if (!AvgMs.HasValue) return LatencyTier.None;
            if (AvgMs.Value <= 30) return LatencyTier.Fast;
            if (AvgMs.Value <= 80) return LatencyTier.Medium;
            return LatencyTier.Slow;
        }
    }

    public void ResetResult()
    {
        AvgMs = null;
        MinMs = null;
        MaxMs = null;
        PacketLoss = null;
        PingMs = null;
        Status = "待测";
        ResolvedSample = string.Empty;
        PollutionStatus = "-";
        PollutionDetail = string.Empty;
        PollutionLevel = PollutionLevel.None;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
