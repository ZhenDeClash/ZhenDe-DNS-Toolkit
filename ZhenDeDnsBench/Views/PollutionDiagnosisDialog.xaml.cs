using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Views;

public partial class PollutionDiagnosisDialog : Window
{
    private readonly DnsPollutionService _pollutionService = new();
    private readonly NetworkAdapterInfo? _adapter;
    private CancellationTokenSource? _cts;

    public PollutionDiagnosisDialog(NetworkAdapterInfo? adapter, bool isDark)
    {
        InitializeComponent();
        _adapter = adapter;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowBackdrop(this, isDark);

        if (adapter != null)
        {
            AdapterSubtitle.Text = $"绑定设备：[{adapter.Name}]  ·  并发比对当前网卡 DNS、加密 DoH 基准（阿里 / 腾讯）、国内与海外 UDP/53";
        }
    }

    private void PresetDomain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (btn.Tag as string == "RANDOM_NX")
        {
            DomainBox.Text = $"zd-nx-{Guid.NewGuid():N}"[..16] + ".com";
        }
        else
        {
            DomainBox.Text = btn.Content?.ToString() ?? string.Empty;
        }
        StartDiagnosis_Click(sender, e);
    }

    private void DomainBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StartDiagnosis_Click(sender, e);
        }
    }

    private async void StartDiagnosis_Click(object sender, RoutedEventArgs e)
    {
        string domain = DomainBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(domain) || !domain.Contains('.'))
        {
            MessageBox.Show(this, "请输入有效的域名（如 www.google.com 或 github.com）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        DiagnoseButton.IsEnabled = false;
        DiagnoseButton.Content = "诊断中...";
        DiagnosisGrid.ItemsSource = null;

        SummaryBanner.Background = (Brush)FindResource("NeutralPillBgBrush");
        SummaryTitleText.Foreground = (Brush)FindResource("TextPrimaryBrush");
        SummaryTitleText.Text = $"正在对 {domain} 执行多源 DNS 污染与劫持诊断...";
        SummaryDetailText.Text = "正在并发探测加密 DoH 基准、当前网卡 DNS 及海内外 UDP/53 节点，并监听是否存在多包抢答...";

        try
        {
            var report = await _pollutionService.DiagnoseDomainAsync(domain, _adapter, _cts.Token);
            DiagnosisGrid.ItemsSource = report.Rows;

            string bgKey = report.OverallLevel switch
            {
                PollutionLevel.Clean => "FastBgBrush",
                PollutionLevel.Warning => "MedBgBrush",
                PollutionLevel.Danger => "ErrBgBrush",
                _ => "NeutralPillBgBrush"
            };
            string fgKey = report.OverallLevel switch
            {
                PollutionLevel.Clean => "FastFgBrush",
                PollutionLevel.Warning => "MedFgBrush",
                PollutionLevel.Danger => "ErrFgBrush",
                _ => "TextPrimaryBrush"
            };

            SummaryBanner.Background = (Brush)FindResource(bgKey);
            SummaryTitleText.Foreground = (Brush)FindResource(fgKey);
            SummaryTitleText.Text = report.SummaryTitle;
            SummaryDetailText.Text = report.SummaryDetail;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SummaryBanner.Background = (Brush)FindResource("ErrBgBrush");
            SummaryTitleText.Foreground = (Brush)FindResource("ErrFgBrush");
            SummaryTitleText.Text = "诊断过程发生异常";
            SummaryDetailText.Text = ex.Message;
        }
        finally
        {
            DiagnoseButton.IsEnabled = true;
            DiagnoseButton.Content = "开始诊断";
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        base.OnClosed(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
