using System.Windows;
using System.Windows.Media;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Views;

public partial class NetworkDiagnosticsDialog : Window
{
    private readonly NetworkDiagnosticsService _diagService = new();
    private readonly NetworkRepairService _repairService = new();
    private readonly NetworkAdapterService _adapterService = new();
    private readonly string? _adapterId;
    private NetworkAdapterInfo? _adapter;
    private readonly BenchmarkOptions _options;
    private CancellationTokenSource? _cts;
    private NetworkDiagnosticReport? _lastReport;
    private bool _isRepairing;

    public bool DidModifyNetwork { get; private set; }

    public NetworkDiagnosticsDialog(NetworkAdapterInfo? adapter, BenchmarkOptions options, bool isDark)
    {
        InitializeComponent();
        _adapter = adapter;
        _adapterId = adapter?.Id;
        _options = options;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowBackdrop(this, isDark);

        if (adapter != null)
        {
            SubtitleText.Text = $"目标网卡：[{adapter.Name}] · Bootstrap DNS：{string.Join(", ", options.BootstrapDnsServers)}";
        }

        Loaded += (_, _) => RunDiagnostics_Click(this, new RoutedEventArgs());
    }

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        RunButton.IsEnabled = false;
        RunButton.Content = "检查中...";
        CopyReportButton.IsEnabled = false;
        SmartRepairButton.Visibility = Visibility.Collapsed;
        DiagnosticsGrid.ItemsSource = null;

        SummaryBanner.Background = (Brush)FindResource("NeutralPillBgBrush");
        SummaryTitleText.Foreground = (Brush)FindResource("TextPrimaryBrush");
        SummaryTitleText.Text = "正在执行 16 项断网检查与 QUIC / DoQ 专项自检...";
        SummaryDetailText.Text = "依次检查硬件、连接配置、DHCP/DNS服务、HOSTS、Winsock LSP、系统代理、环境变量、网关与国内外 DoQ...";

        try
        {
            // Re-fetch live adapter state from Windows before every check so repairs are reflected immediately!
            var freshAdapters = _adapterService.GetAdapters(includeHidden: true);
            if (!string.IsNullOrEmpty(_adapterId))
                _adapter = freshAdapters.FirstOrDefault(a => a.Id == _adapterId) ?? _adapter;
            else
                _adapter = freshAdapters.FirstOrDefault(a => a.IsRecommendedActive) ?? freshAdapters.FirstOrDefault();

            if (_adapter != null)
                SubtitleText.Text = $"目标网卡：[{_adapter.Name}] · Bootstrap DNS：{string.Join(", ", _options.BootstrapDnsServers)}";

            var report = await _diagService.RunDiagnosticsAsync(_adapter, _options, _cts.Token);
            _lastReport = report;
            DiagnosticsGrid.ItemsSource = report.Items;
            CopyReportButton.IsEnabled = true;

            var repairable = report.Items.Where(i => i.CanRepair).ToList();
            if (repairable.Count > 0)
            {
                SmartRepairText.Text = $"一键修复异常 ({repairable.Count}项)";
                SmartRepairButton.Visibility = Visibility.Visible;
            }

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
            CopyHintText.Text = repairable.Count > 0
                ? $"发现 {repairable.Count} 项可自动修复的异常，可点击右上角一键修复或逐项修复"
                : $"检查完成（共 {report.Items.Count} 项，无待修复的断网故障）";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SummaryBanner.Background = (Brush)FindResource("ErrBgBrush");
            SummaryTitleText.Foreground = (Brush)FindResource("ErrFgBrush");
            SummaryTitleText.Text = "诊断执行异常";
            SummaryDetailText.Text = ex.Message;
        }
        finally
        {
            RunButton.IsEnabled = true;
            RunButton.Content = "全面检查";
        }
    }

    private async void SmartRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_isRepairing || _lastReport == null) return;
        var actions = _lastReport.Items
            .Where(i => i.CanRepair)
            .Select(i => i.RepairActionKey!)
            .Distinct()
            .ToList();

        if (actions.Count == 0) return;
        await RunRepairsWithConfirmAsync(actions, "智能一键修复异常项");
    }

    private async void RowRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_isRepairing) return;
        if ((sender as FrameworkElement)?.DataContext is DiagnosticCheckItem item && item.CanRepair)
        {
            await RunRepairsWithConfirmAsync(new List<string> { item.RepairActionKey! }, $"修复：{item.Name}");
        }
    }

    private async void DeepResetStack_Click(object sender, RoutedEventArgs e)
    {
        if (_isRepairing) return;
        var confirm = MessageBox.Show(
            this,
            "即将执行 Windows 底层网络协议栈深度重置：\n\n" +
            "• netsh winsock reset（重置 LSP / Winsock 目录）\n" +
            "• netsh int ip reset（重置 TCP/IP 协议栈）\n" +
            "• ipconfig /flushdns（刷新系统 DNS 缓存）\n\n" +
            "该操作安全且由 Windows 原生命令执行，需要一次 UAC 管理员授权，并在【重启电脑】后完全生效。\n确定继续吗？",
            "确认深度重置网络栈",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;
        await ExecuteRepairsInternalAsync(new List<string> { RepairActions.ResetWinsockAndTcpIp });
    }

    private async Task RunRepairsWithConfirmAsync(List<string> actions, string dialogTitle)
    {
        var descLines = actions.Select(a => "• " + RepairActions.GetDisplayName(a)).ToList();
        bool needsAdmin = actions.Any(RepairActions.RequiresAdmin);
        string uacNote = needsAdmin
            ? "\n\n（其中包含系统级修复项，确认后将弹出 1 次 Windows UAC 管理员授权；若修改 HOSTS 将自动备份原文件）"
            : "";

        string prompt = $"即将执行以下修复操作：\n\n{string.Join("\n", descLines)}{uacNote}\n\n是否立即开始修复？";
        if (MessageBox.Show(this, prompt, dialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await ExecuteRepairsInternalAsync(actions);
    }

    private async Task ExecuteRepairsInternalAsync(List<string> actions)
    {
        _isRepairing = true;
        SetRepairControlsEnabled(false);
        CopyHintText.Text = "正在执行修复操作，请稍候...";

        try
        {
            var req = new NetworkRepairRequest
            {
                Actions = actions,
                AdapterName = _adapter?.Name ?? string.Empty,
                InterfaceIndex = _adapter?.Ipv4InterfaceIndex ?? -1
            };

            var res = await _repairService.ExecuteRepairAsync(req);

            if (res.CancelledByUser)
            {
                CopyHintText.Text = res.Summary;
                return;
            }

            DidModifyNetwork = true;
            string logBody = res.Logs.Count > 0 ? "\n\n执行明细：\n" + string.Join("\n", res.Logs) : "";
            MessageBox.Show(
                this,
                res.Summary + logBody,
                res.Success ? "修复完成" : "修复结果",
                MessageBoxButton.OK,
                res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);

            // Auto re-run 16-point diagnostics to verify repair outcome
            RunDiagnostics_Click(this, new RoutedEventArgs());
        }
        finally
        {
            _isRepairing = false;
            SetRepairControlsEnabled(true);
        }
    }

    private void SetRepairControlsEnabled(bool enabled)
    {
        RunButton.IsEnabled = enabled;
        SmartRepairButton.IsEnabled = enabled;
        DeepResetButton.IsEnabled = enabled;
        FlushDnsButton.IsEnabled = enabled;
    }

    private void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        bool ok = NetworkDiagnosticsService.FlushSystemDnsCache();
        CopyHintText.Text = ok ? "✓ 已刷新 Windows 系统 DNS 缓存 (ipconfig /flushdns)。" : "刷新 DNS 缓存失败。";
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null || string.IsNullOrEmpty(_lastReport.PlainTextReport)) return;
        try
        {
            Clipboard.SetDataObject(_lastReport.PlainTextReport, true);
            CopyHintText.Text = "✓ 已将完整 16 项诊断报告复制到剪贴板！";
        }
        catch
        {
            CopyHintText.Text = "剪贴板暂时被占用，请稍后重试。";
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
