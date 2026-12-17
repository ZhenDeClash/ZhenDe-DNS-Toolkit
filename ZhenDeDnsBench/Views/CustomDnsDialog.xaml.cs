using System.Windows;
using System.Windows.Controls;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Views;

public partial class CustomDnsDialog : Window
{
    public DnsNodeItem? ResultNode { get; private set; }
    private readonly DnsNodeItem? _editing;

    public CustomDnsDialog(DnsNodeItem? existing = null, bool isDark = false)
    {
        InitializeComponent();
        _editing = existing;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowBackdrop(this, isDark);

        if (existing != null)
        {
            Title = "编辑自定义 DNS 节点";
            NameBox.Text = existing.Name;
            IpBox.Text = existing.DisplayAddress;
            RemarkBox.Text = existing.Province == "自定义" ? string.Empty : existing.Province;
        }
    }

    private void IpBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var txt = IpBox.Text.Trim();
        if (string.IsNullOrEmpty(txt))
        {
            IpTypeHint.Text = string.Empty;
            return;
        }

        var parsed = DnsRepositoryService.ParseEndpointInput(txt);
        if (parsed.IsValid)
        {
            IpTypeHint.Text = $"✓ {parsed.Label}";
            IpTypeHint.Foreground = (System.Windows.Media.Brush)FindResource("FastFgBrush");
        }
        else
        {
            IpTypeHint.Text = "格式无效";
            IpTypeHint.Foreground = (System.Windows.Media.Brush)FindResource("ErrFgBrush");
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var parsed = DnsRepositoryService.ParseEndpointInput(IpBox.Text);
        if (!parsed.IsValid)
        {
            MessageBox.Show(this, "请输入有效的 DNS 地址（IPv4/IPv6、tcp://、https://、tls:// 或 quic://）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            IpBox.Focus();
            return;
        }

        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = $"自定义 {parsed.Transport} ({parsed.Host})";

        var remark = RemarkBox.Text.Trim();
        bool isEnc = parsed.Transport is "DoH" or "DoT" or "DoQ";
        bool hasCustomEndpoint = isEnc || parsed.Port != 53;

        if (_editing != null)
        {
            _editing.Name = name;
            _editing.GroupName = name;
            _editing.Ip = isEnc ? parsed.NormalizedAddress : parsed.Host;
            _editing.Endpoint = hasCustomEndpoint ? parsed.NormalizedAddress : string.Empty;
            _editing.IpVersion = parsed.IpVersion;
            _editing.Transport = parsed.Transport;
            _editing.Province = string.IsNullOrWhiteSpace(remark) ? "自定义" : remark;
            ResultNode = _editing;
        }
        else
        {
            ResultNode = new DnsNodeItem
            {
                Id = $"custom-{Guid.NewGuid():N}",
                Name = name,
                GroupName = name,
                Ip = isEnc ? parsed.NormalizedAddress : parsed.Host,
                Endpoint = hasCustomEndpoint ? parsed.NormalizedAddress : string.Empty,
                IpVersion = parsed.IpVersion,
                Transport = parsed.Transport,
                Category = "自定义",
                Isp = "自定义",
                Province = string.IsNullOrWhiteSpace(remark) ? "自定义" : remark,
                Role = parsed.Transport,
                IsCustom = true
            };
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
