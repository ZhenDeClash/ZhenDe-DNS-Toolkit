using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;
using ZhenDeDnsBench.Views;

namespace ZhenDeDnsBench;

public partial class MainWindow : Window
{
    private readonly UserAppSettings _settings;
    private readonly AppSettingsService _settingsService;
    private readonly NetworkAdapterService _adapterService = new();
    private readonly DnsRepositoryService _repoService = new();
    private readonly DnsBenchmarkService _benchmarkService = new();
    private readonly DnsApplyService _applyService = new();

    private readonly ObservableCollection<DnsNodeItem> _allNodes = new();
    private ICollectionView? _nodesView;
    private List<NetworkAdapterInfo> _adapters = new();
    private NetworkAdapterInfo? _selectedAdapter;

    private CancellationTokenSource? _benchCts;
    private bool _isBenchmarking;
    private bool _isApplyingDns;
    private bool _isInitializing = true;

    public MainWindow(UserAppSettings settings, AppSettingsService settingsService)
    {
        InitializeComponent();
        _settings = settings;
        _settingsService = settingsService;

        SourceInitialized += (_, _) =>
        {
            ThemeService.ApplyWindowBackdrop(this, ThemeService.ResolveIsDark(_settings.ThemeMode));
        };

        Loaded += MainWindow_Loaded;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        try { _benchCts?.Cancel(); } catch { }
        base.OnClosing(e);
    }

    private void SafeMarshalToUi(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        try
        {
            Dispatcher.Invoke(action);
        }
        catch (TaskCanceledException) { }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeButtonLabel();
        UpdateElevationHints();

        ShowAllAdaptersCheck.IsChecked = _settings.ShowAllAdapters;
        EnablePingCheck.IsChecked = _settings.Benchmark.EnablePing;
        PingColumn.Visibility = _settings.Benchmark.EnablePing ? Visibility.Visible : Visibility.Collapsed;
        EnablePollutionCheck.IsChecked = _settings.Benchmark.EnablePollutionCheck;
        PollutionColumn.Visibility = _settings.Benchmark.EnablePollutionCheck ? Visibility.Visible : Visibility.Collapsed;

        TransportTcpRadio.IsChecked = _settings.Benchmark.PlainDnsTransport == "TCP";
        TransportUdpRadio.IsChecked = _settings.Benchmark.PlainDnsTransport != "TCP";

        LoadDnsNodes();
        SyncPlainNodesTransport();
        InitRegionalFilters();
        LoadAdapters(preserveSelectionId: null);

        _isInitializing = false;
        ApplyFilters();
        PlayEntranceAnimation();
    }

    private void PlayEntranceAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
        var slide = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        MainRootGrid.BeginAnimation(OpacityProperty, fade);
        RootSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void UpdateElevationHints()
    {
        bool isAdmin = DnsApplyService.IsAdministrator();
        ApplyShieldIcon.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
        ElevationHintText.Text = isAdmin
            ? "当前以管理员权限运行（应用 DNS 无需二次弹窗）"
            : "普通权限运行（应用/恢复 DNS 时按需弹 UAC 提权）";
    }

    #region Adapters & Local Network Info

    private void LoadAdapters(string? preserveSelectionId)
    {
        bool includeAll = ShowAllAdaptersCheck.IsChecked == true;
        _adapters = _adapterService.GetAdapters(includeAll);

        AdapterComboBox.ItemsSource = _adapters;

        NetworkAdapterInfo? toSelect = null;
        if (!string.IsNullOrWhiteSpace(preserveSelectionId))
        {
            toSelect = _adapters.FirstOrDefault(a => a.Id == preserveSelectionId);
        }
        toSelect ??= _adapters.FirstOrDefault(a => a.IsRecommendedActive) ?? _adapters.FirstOrDefault();

        AdapterComboBox.SelectedItem = toSelect;
        UpdateAdapterInfoPanel(toSelect);
    }

    private void AdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedAdapter = AdapterComboBox.SelectedItem as NetworkAdapterInfo;
        UpdateAdapterInfoPanel(_selectedAdapter);
        UpdateRollbackButtonState();
    }

    private void UpdateAdapterInfoPanel(NetworkAdapterInfo? adapter)
    {
        if (adapter == null)
        {
            AdapterStatusText.Text = "未检测到网卡";
            InfoModelSummary.Text = string.Empty;
            InfoConnDetail.Text = "-";
            InfoMac.Text = "-";
            InfoIpv4Mask.Text = "-";
            InfoGateway.Text = "-";
            InfoIpv4Dns.Text = "-";
            InfoIpv6Summary.Text = "-";
            return;
        }

        AdapterStatusText.Text = adapter.ActiveBadge;
        if (adapter.IsRecommendedActive)
        {
            AdapterStatusPill.Background = (Brush)FindResource("FastBgBrush");
            AdapterStatusText.Foreground = (Brush)FindResource("FastFgBrush");
        }
        else if (adapter.IsUp)
        {
            AdapterStatusPill.Background = (Brush)FindResource("AccentSoftBgBrush");
            AdapterStatusText.Foreground = (Brush)FindResource("AccentBrush");
        }
        else
        {
            AdapterStatusPill.Background = (Brush)FindResource("ErrBgBrush");
            AdapterStatusText.Foreground = (Brush)FindResource("ErrFgBrush");
        }

        // IPv4 / IPv6 readiness pills
        bool v4Ready = adapter.IsUp && adapter.PrimaryIpv4 != null;
        Ipv4ReadyPill.Background = (Brush)FindResource(v4Ready ? "FastBgBrush" : "ErrBgBrush");
        Ipv4ReadyText.Foreground = (Brush)FindResource(v4Ready ? "FastFgBrush" : "ErrFgBrush");
        Ipv4ReadyText.Text = v4Ready ? "IPv4 就绪" : "无 IPv4";

        bool v6Ready = adapter.IsUp && adapter.HasGlobalIpv6;
        Ipv6ReadyPill.Background = (Brush)FindResource(v6Ready ? "FastBgBrush" : "NeutralPillBgBrush");
        Ipv6ReadyText.Foreground = (Brush)FindResource(v6Ready ? "FastFgBrush" : "NeutralPillFgBrush");
        Ipv6ReadyText.Text = v6Ready ? "IPv6 就绪" : "无公网 IPv6";

        InfoModelSummary.Text = $"·  {adapter.Description}";
        InfoConnDetail.Text = $"{adapter.StatusDisplay} · {adapter.ConnectionDetailDisplay}";
        InfoMac.Text = adapter.MacAddress;
        InfoIpv4Mask.Text = adapter.PrimaryIpv4 != null
            ? $"{adapter.PrimaryIpv4}  /  {adapter.SubnetMask}"
            : "未分配";
        InfoGateway.Text = adapter.Ipv4GatewayDisplay;
        InfoIpv4Dns.Text = adapter.Ipv4DnsDisplay;

        InfoIpv6Summary.Text = adapter.HasGlobalIpv6
            ? $"{adapter.PrimaryIpv6}  |  DNS: {adapter.Ipv6DnsDisplay}"
            : $"未分配公网 IPv6  |  DNS: {adapter.Ipv6DnsDisplay}";

        UpdateRollbackButtonState();
    }

    private void RefreshAdapters_Click(object sender, RoutedEventArgs e)
    {
        var currentId = _selectedAdapter?.Id;
        LoadAdapters(currentId);
        SetStatus("已刷新本机网络设备列表与当前 DNS 状态。");
    }

    private void ShowAllAdaptersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.ShowAllAdapters = ShowAllAdaptersCheck.IsChecked == true;
        _settingsService.Save(_settings);
        LoadAdapters(_selectedAdapter?.Id);
    }

    #endregion

    #region DNS Nodes & Filtering

    private void LoadDnsNodes()
    {
        _allNodes.Clear();
        foreach (var node in _repoService.LoadAllNodes())
        {
            _allNodes.Add(node);
        }

        _nodesView = CollectionViewSource.GetDefaultView(_allNodes);
        _nodesView.Filter = FilterNodePredicate;
        DnsGrid.ItemsSource = _nodesView;
    }

    private void InitRegionalFilters()
    {
        var provinces = new List<string> { "全部省份" };
        provinces.AddRange(_allNodes
            .Where(n => n.Category == "省级运营商" && !string.IsNullOrWhiteSpace(n.Province))
            .Select(n => n.Province)
            .Distinct()
            .ToList());

        ProvinceComboBox.ItemsSource = provinces;
        ProvinceComboBox.SelectedIndex = 0;

        IspComboBox.ItemsSource = new List<string> { "全部运营商", "电信", "联通", "移动" };
        IspComboBox.SelectedIndex = 0;
    }

    private string GetSelectedProtocolFilter()
    {
        if (ProtoIpv4Radio.IsChecked == true) return "IPv4";
        if (ProtoIpv6Radio.IsChecked == true) return "IPv6";
        if (ProtoDohRadio.IsChecked == true) return "DoH";
        if (ProtoDotRadio.IsChecked == true) return "DoT";
        if (ProtoDoqRadio.IsChecked == true) return "DoQ";
        return "ALL";
    }

    private string GetSelectedCategoryFilter()
    {
        if (CatDomesticRadio.IsChecked == true) return "国内公共";
        if (CatOverseasRadio.IsChecked == true) return "海外公共";
        if (CatProvincialRadio.IsChecked == true) return "省级运营商";
        if (CatEncryptedRadio.IsChecked == true) return "加密DNS";
        if (CatCustomRadio.IsChecked == true) return "自定义";
        return "ALL";
    }

    private bool FilterNodePredicate(object obj)
    {
        if (obj is not DnsNodeItem item) return false;

        string proto = GetSelectedProtocolFilter();
        if (proto == "IPv4" && (!item.IsPlainIp || !item.IpVersion.Equals("IPv4", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (proto == "IPv6" && (!item.IsPlainIp || !item.IpVersion.Equals("IPv6", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (proto is "DoH" or "DoT" or "DoQ" && !item.Transport.Equals(proto, StringComparison.OrdinalIgnoreCase))
            return false;

        string cat = GetSelectedCategoryFilter();
        if (cat != "ALL" && !item.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
            return false;

        if (cat is "省级运营商" or "ALL")
        {
            var selProvince = ProvinceComboBox.SelectedItem as string;
            if (!string.IsNullOrEmpty(selProvince) && selProvince != "全部省份" && item.Province != selProvince)
                return false;

            var selIsp = IspComboBox.SelectedItem as string;
            if (!string.IsNullOrEmpty(selIsp) && selIsp != "全部运营商" && item.Isp != selIsp)
                return false;
        }

        var keyword = SearchBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            bool match = item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                         || item.DisplayAddress.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                         || item.Transport.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                         || item.Province.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                         || item.Isp.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                         || item.Category.Contains(keyword, StringComparison.OrdinalIgnoreCase);
            if (!match) return false;
        }

        if (OnlyValidCheck.IsChecked == true && !item.AvgMs.HasValue)
            return false;

        return true;
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        string cat = GetSelectedCategoryFilter();
        RegionalFilterPanel.Visibility = cat is "省级运营商" or "ALL" ? Visibility.Visible : Visibility.Collapsed;

        // Auto-sync bottom apply protocol when explicitly picking IPv4 or IPv6
        if (ProtoIpv4Radio.IsChecked == true && ApplyIpv4Radio.IsChecked != true)
            ApplyIpv4Radio.IsChecked = true;
        else if (ProtoIpv6Radio.IsChecked == true && ApplyIpv6Radio.IsChecked != true)
            ApplyIpv6Radio.IsChecked = true;

        ApplyFilters();
    }

    private void RegionalFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_isInitializing) return;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        _nodesView?.Refresh();
        int count = _nodesView?.Cast<DnsNodeItem>().Count() ?? 0;
        int validCount = _nodesView?.Cast<DnsNodeItem>().Count(n => n.AvgMs.HasValue) ?? 0;
        VisibleCountText.Text = validCount > 0
            ? $"显示 {count} 个（有效 {validCount}）"
            : $"当前显示 {count} 个节点";
    }

    private void OnlyValidCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        ApplyFilters();
        ScrollGridToTop();
    }

    private void EnablePingCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool enable = EnablePingCheck.IsChecked == true;
        _settings.Benchmark.EnablePing = enable;
        _settingsService.Save(_settings);
        PingColumn.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnablePollutionCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool enable = EnablePollutionCheck.IsChecked == true;
        _settings.Benchmark.EnablePollutionCheck = enable;
        _settingsService.Save(_settings);
        PollutionColumn.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlainTransportChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Benchmark.PlainDnsTransport = TransportTcpRadio.IsChecked == true ? "TCP" : "UDP";
        _settingsService.Save(_settings);
        SyncPlainNodesTransport();
        SetStatus($"传统 IPv4/IPv6 节点测速传输协议已切换为：{_settings.Benchmark.PlainDnsTransport}/53。");
    }

    private void SyncPlainNodesTransport()
    {
        string mode = _settings.Benchmark.PlainDnsTransport == "TCP" ? "TCP" : "UDP";
        foreach (var node in _allNodes)
        {
            if (node.IsPlainIp && !node.IsCustom)
            {
                node.Transport = mode;
            }
        }
    }

    private void OpenNetworkDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new NetworkDiagnosticsDialog(_selectedAdapter, _settings.Benchmark, ThemeService.ResolveIsDark(_settings.ThemeMode)) { Owner = this };
        dlg.ShowDialog();
        if (dlg.DidModifyNetwork)
        {
            LoadAdapters(_selectedAdapter?.Id);
            SetStatus("已执行网络修复并同步刷新本机网卡与 DNS 状态。");
        }
    }

    private void OpenPollutionDiagnosis_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PollutionDiagnosisDialog(_selectedAdapter, ThemeService.ResolveIsDark(_settings.ThemeMode)) { Owner = this };
        dlg.ShowDialog();
    }

    #endregion

    #region Sorting

    private void SortLatencyAsc_Click(object sender, RoutedEventArgs e)
    {
        ApplyLatencySort(ListSortDirection.Ascending);
        SetStatus("已按平均延迟由低到高排序（最快节点置顶）。");
    }

    private void SortLatencyDesc_Click(object sender, RoutedEventArgs e)
    {
        ApplyLatencySort(ListSortDirection.Descending);
        SetStatus("已按平均延迟由高到低排序。");
    }

    private void ApplyLatencySort(ListSortDirection direction)
    {
        if (_nodesView == null) return;
        _nodesView.SortDescriptions.Clear();
        // Always keep valid responding nodes at top (SortBucket=0), followed by timeouts (1), no-IPv6 (2), untested (3)
        _nodesView.SortDescriptions.Add(new SortDescription(nameof(DnsNodeItem.SortBucket), ListSortDirection.Ascending));
        if (direction == ListSortDirection.Ascending)
        {
            _nodesView.SortDescriptions.Add(new SortDescription(nameof(DnsNodeItem.SortAvgMs), ListSortDirection.Ascending));
        }
        else
        {
            _nodesView.SortDescriptions.Add(new SortDescription(nameof(DnsNodeItem.SortAvgMsDesc), ListSortDirection.Ascending));
        }
        _nodesView.Refresh();
        ScrollGridToTop();
    }

    private void ScrollGridToTop()
    {
        var first = _nodesView?.Cast<object>().FirstOrDefault();
        if (first != null)
        {
            DnsGrid.ScrollIntoView(first);
        }
    }

    private void DnsGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (e.Column.SortMemberPath == nameof(DnsNodeItem.SortAvgMs))
        {
            e.Handled = true;
            var nextDir = e.Column.SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            e.Column.SortDirection = nextDir;
            ApplyLatencySort(nextDir);
        }
    }

    #endregion

    #region Benchmark Execution

    private async void StartStopBenchmark_Click(object sender, RoutedEventArgs e)
    {
        if (_isBenchmarking)
        {
            _benchCts?.Cancel();
            SetStatus("正在停止测速...");
            return;
        }

        if (_selectedAdapter == null)
        {
            MessageBox.Show(this, "请先选择一个网络设备。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_selectedAdapter.IsUp)
        {
            MessageBox.Show(this, $"所选网络设备 [{_selectedAdapter.Name}] 当前处于断开状态，无法进行测速。", "设备未连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // If "Only Valid" filter was active from a previous run, turn it off before starting a fresh benchmark
        if (OnlyValidCheck.IsChecked == true)
        {
            _isInitializing = true;
            OnlyValidCheck.IsChecked = false;
            _isInitializing = false;
            ApplyFilters();
        }

        var targets = _nodesView?.Cast<DnsNodeItem>().ToList() ?? new List<DnsNodeItem>();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "当前筛选条件下没有可测速的 DNS 节点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (targets.All(t => t.IpVersion == "IPv6") && !_selectedAdapter.HasGlobalIpv6 && _selectedAdapter.PrimaryIpv6 == null)
        {
            var confirm = MessageBox.Show(
                this,
                $"检测到当前网卡 [{_selectedAdapter.Name}] 未分配公网 IPv6 地址，IPv6 DNS 测速大概率无法连通。\n是否仍要继续？",
                "无公网 IPv6 提示",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        _isBenchmarking = true;
        _benchCts = new CancellationTokenSource();

        StartBenchButton.Content = "■  停止测速";
        StartBenchButton.Style = (Style)FindResource("DangerButtonStyle");
        AdapterComboBox.IsEnabled = false;
        BenchProgressBar.Visibility = Visibility.Visible;
        BenchProgressBar.Maximum = targets.Count;
        BenchProgressBar.Value = 0;
        ProgressText.Text = $"0 / {targets.Count}";
        SetStatus($"正在通过 [{_selectedAdapter.Name}] 测速 {targets.Count} 个 DNS 节点（每节点 {_settings.Benchmark.RoundsPerNode} 轮解析）...");

        var progress = new Progress<BenchmarkProgress>(p =>
        {
            BenchProgressBar.Value = p.Completed;
            ProgressText.Text = $"{p.Completed} / {p.Total}";
        });

        try
        {
            await _benchmarkService.RunBenchmarkAsync(
                targets,
                _selectedAdapter,
                _settings.Benchmark,
                SafeMarshalToUi,
                progress,
                _benchCts.Token);

            // Auto-sort fastest first after completion and scroll to top
            ApplyLatencySort(ListSortDirection.Ascending);
            ApplyFilters();
            ScrollGridToTop();

            var validNodes = targets.Where(t => t.AvgMs.HasValue).OrderBy(t => t.AvgMs!.Value).ToList();
            if (_benchCts.IsCancellationRequested)
            {
                SetStatus($"测速已中止：已完成 {validNodes.Count} 个有效节点响应。");
            }
            else if (validNodes.Count > 0)
            {
                var fastest = validNodes[0];
                SetStatus($"测速完成：{validNodes.Count}/{targets.Count} 个节点有效，最快为 {fastest.Name} ({fastest.Ip}) — {fastest.AvgMs:0.0} ms。");
            }
            else
            {
                SetStatus($"测速完成：当前 {targets.Count} 个节点均未响应，请检查网络连通性或所选网卡出口。");
            }
        }
        finally
        {
            _isBenchmarking = false;
            _benchCts?.Dispose();
            _benchCts = null;

            StartBenchButton.Content = "▶  开始测速";
            StartBenchButton.Style = (Style)FindResource("AccentButtonStyle");
            AdapterComboBox.IsEnabled = true;
            BenchProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    #endregion

    #region Primary / Secondary Selection & Apply DNS

    private string GetApplyIpVersion() => ApplyIpv6Radio.IsChecked == true ? "IPv6" : "IPv4";

    private void ApplyProtoChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        PrimaryDnsBox.Text = string.Empty;
        SecondaryDnsBox.Text = string.Empty;
        SyncRowSelectionHighlights();
        UpdateRollbackButtonState();
    }

    private void SetAsPrimary(DnsNodeItem node)
    {
        if (node.IsEncrypted)
        {
            CopyAddressToClipboard(node.DisplayAddress);
            SetStatus($"加密 DNS ({node.Transport}) 无法直接写入传统 IPv4/IPv6 DNS 框，已复制地址：{node.DisplayAddress}");
            return;
        }

        if (node.IpVersion == "IPv6" && ApplyIpv6Radio.IsChecked != true)
            ApplyIpv6Radio.IsChecked = true;
        else if (node.IpVersion == "IPv4" && ApplyIpv4Radio.IsChecked != true)
            ApplyIpv4Radio.IsChecked = true;

        if (SecondaryDnsBox.Text.Trim().Equals(node.Ip, StringComparison.OrdinalIgnoreCase))
            SecondaryDnsBox.Text = string.Empty;

        PrimaryDnsBox.Text = node.Ip;
        SyncRowSelectionHighlights();
        SetStatus($"已选定首选 DNS（主）：{node.Name} ({node.Ip})");
    }

    private void SetAsSecondary(DnsNodeItem node)
    {
        if (node.IsEncrypted)
        {
            CopyAddressToClipboard(node.DisplayAddress);
            SetStatus($"加密 DNS ({node.Transport}) 无法直接写入传统 IPv4/IPv6 DNS 框，已复制地址：{node.DisplayAddress}");
            return;
        }

        if (node.IpVersion == "IPv6" && ApplyIpv6Radio.IsChecked != true)
            ApplyIpv6Radio.IsChecked = true;
        else if (node.IpVersion == "IPv4" && ApplyIpv4Radio.IsChecked != true)
            ApplyIpv4Radio.IsChecked = true;

        if (PrimaryDnsBox.Text.Trim().Equals(node.Ip, StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("该地址已被选为首选 DNS，备用 DNS 请选择不同的地址。");
            return;
        }

        SecondaryDnsBox.Text = node.Ip;
        SyncRowSelectionHighlights();
        SetStatus($"已选定备用 DNS（备）：{node.Name} ({node.Ip})");
    }

    private void RowCopyEndpoint_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DnsNodeItem node)
        {
            CopyAddressToClipboard(node.DisplayAddress);
        }
    }

    private void CopyAddressToClipboard(string address)
    {
        try
        {
            Clipboard.SetDataObject(address, true);
            SetStatus($"已复制 DNS 地址：{address}");
        }
        catch
        {
            SetStatus("剪贴板暂时被其他程序占用，请稍后重试复制。");
        }
    }

    private void RowSetPrimary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DnsNodeItem node)
            SetAsPrimary(node);
    }

    private void RowSetSecondary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DnsNodeItem node)
            SetAsSecondary(node);
    }

    private void DnsSelectionBoxes_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        SyncRowSelectionHighlights();
    }

    private void SyncRowSelectionHighlights()
    {
        string p = PrimaryDnsBox.Text.Trim();
        string s = SecondaryDnsBox.Text.Trim();
        foreach (var node in _allNodes)
        {
            node.IsSelectedPrimary = !string.IsNullOrEmpty(p) && node.Ip.Equals(p, StringComparison.OrdinalIgnoreCase);
            node.IsSelectedSecondary = !string.IsNullOrEmpty(s) && node.Ip.Equals(s, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void PickFastestTop2_Click(object sender, RoutedEventArgs e)
    {
        string targetProto = GetApplyIpVersion();
        var candidates = (_nodesView?.Cast<DnsNodeItem>() ?? Enumerable.Empty<DnsNodeItem>())
            .Where(n => n.IsPlainIp && n.IpVersion.Equals(targetProto, StringComparison.OrdinalIgnoreCase) && n.AvgMs.HasValue)
            .OrderBy(n => n.AvgMs!.Value)
            .GroupBy(n => n.Ip, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(2)
            .ToList();

        if (candidates.Count == 0)
        {
            MessageBox.Show(this, $"当前列表中还没有可用的 {targetProto} 测速结果，请先点击“开始测速”。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        PrimaryDnsBox.Text = candidates[0].Ip;
        SecondaryDnsBox.Text = candidates.Count > 1 ? candidates[1].Ip : string.Empty;
        SyncRowSelectionHighlights();

        string msg = candidates.Count > 1
            ? $"已自动填入最快 Top 2：主 {candidates[0].Name} ({candidates[0].AvgMs:0.0} ms) / 备 {candidates[1].Name} ({candidates[1].AvgMs:0.0} ms)"
            : $"已自动填入最快节点：主 {candidates[0].Name} ({candidates[0].AvgMs:0.0} ms)";
        SetStatus(msg);
    }

    private void SetApplyButtonsBusy(bool busy)
    {
        _isApplyingDns = busy;
        ApplyDnsButton.IsEnabled = !busy;
        ResetDhcpButton.IsEnabled = !busy;
        if (busy)
            RollbackButton.IsEnabled = false;
        else
            UpdateRollbackButtonState();
    }

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingDns) return;
        if (_selectedAdapter == null)
        {
            MessageBox.Show(this, "请先选择要配置的网卡设备。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string ipVer = GetApplyIpVersion();
        string primary = PrimaryDnsBox.Text.Trim();
        string secondary = SecondaryDnsBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(primary))
        {
            MessageBox.Show(this, "请先从列表中点选或输入“首选 DNS (主)”。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            PrimaryDnsBox.Focus();
            return;
        }

        string confirmText = $"确定将以下 {ipVer} DNS 配置应用到网卡 [{_selectedAdapter.Name}] 吗？\n\n" +
                             $"首选 DNS (主)：{primary}\n" +
                             $"备用 DNS (备)：{(string.IsNullOrWhiteSpace(secondary) ? "（无）" : secondary)}\n\n" +
                             "应用前会自动备份当前网卡的原始 DNS 快照，方便随时一键回滚。";
        if (MessageBox.Show(this, confirmText, "确认应用 DNS", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        // Save snapshot before modification
        _applyService.SaveSnapshotFromAdapter(_selectedAdapter, ipVer);

        var req = new DnsApplyRequest
        {
            Action = "set",
            AdapterName = _selectedAdapter.Name,
            InterfaceIndex = ipVer == "IPv6" ? _selectedAdapter.Ipv6InterfaceIndex : _selectedAdapter.Ipv4InterfaceIndex,
            IpVersion = ipVer,
            PrimaryDns = primary,
            SecondaryDns = secondary,
            FlushDns = true
        };

        SetStatus("正在应用 DNS 配置并刷新系统缓存...");
        SetApplyButtonsBusy(true);
        DnsApplyResult result;
        try
        {
            result = await _applyService.ApplyAsync(req);
        }
        finally
        {
            SetApplyButtonsBusy(false);
        }

        if (result.Success)
        {
            LoadAdapters(_selectedAdapter.Id);
            SetStatus(result.Message);
            MessageBox.Show(this, result.Message, "应用成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (result.CancelledByUser)
        {
            SetStatus(result.Message);
        }
        else
        {
            SetStatus(result.Message);
            MessageBox.Show(this, result.Message, "应用失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ResetDhcpDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingDns || _selectedAdapter == null) return;
        string ipVer = GetApplyIpVersion();

        if (MessageBox.Show(
                this,
                $"确定将网卡 [{_selectedAdapter.Name}] 的 {ipVer} DNS 恢复为“自动获得 DNS 服务器地址 (DHCP)”吗？",
                "恢复自动获取",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _applyService.SaveSnapshotFromAdapter(_selectedAdapter, ipVer);

        var req = new DnsApplyRequest
        {
            Action = "dhcp",
            AdapterName = _selectedAdapter.Name,
            InterfaceIndex = ipVer == "IPv6" ? _selectedAdapter.Ipv6InterfaceIndex : _selectedAdapter.Ipv4InterfaceIndex,
            IpVersion = ipVer,
            FlushDns = true
        };

        SetStatus("正在恢复自动获取 DNS...");
        SetApplyButtonsBusy(true);
        DnsApplyResult result;
        try
        {
            result = await _applyService.ApplyAsync(req);
        }
        finally
        {
            SetApplyButtonsBusy(false);
        }

        if (result.Success)
        {
            LoadAdapters(_selectedAdapter.Id);
            SetStatus(result.Message);
            MessageBox.Show(this, result.Message, "已恢复自动获取", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (result.CancelledByUser)
        {
            SetStatus(result.Message);
        }
        else
        {
            SetStatus(result.Message);
            MessageBox.Show(this, result.Message, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RollbackDns_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingDns || _selectedAdapter == null) return;
        string ipVer = GetApplyIpVersion();
        var snapshot = _applyService.GetSnapshot(_selectedAdapter.Id, ipVer);
        if (snapshot == null)
        {
            MessageBox.Show(this, "当前网卡尚未记录修改前快照。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(
                this,
                $"确定将网卡 [{_selectedAdapter.Name}] 的 {ipVer} DNS 回滚到修改前快照吗？\n\n快照内容：{snapshot.Summary}",
                "确认回滚快照",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var req = new DnsApplyRequest
        {
            Action = snapshot.WasDhcp ? "dhcp" : "set",
            AdapterName = _selectedAdapter.Name,
            InterfaceIndex = ipVer == "IPv6" ? _selectedAdapter.Ipv6InterfaceIndex : _selectedAdapter.Ipv4InterfaceIndex,
            IpVersion = ipVer,
            PrimaryDns = snapshot.PrimaryDns,
            SecondaryDns = snapshot.SecondaryDns,
            FlushDns = true
        };

        SetStatus("正在回滚到修改前 DNS 快照...");
        SetApplyButtonsBusy(true);
        DnsApplyResult result;
        try
        {
            result = await _applyService.ApplyAsync(req);
        }
        finally
        {
            SetApplyButtonsBusy(false);
        }

        if (result.Success)
        {
            LoadAdapters(_selectedAdapter.Id);
            SetStatus($"已成功回滚 [{_selectedAdapter.Name}] 的 {ipVer} DNS 快照。");
            MessageBox.Show(this, result.Message, "回滚成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (result.CancelledByUser)
        {
            SetStatus(result.Message);
        }
        else
        {
            SetStatus(result.Message);
            MessageBox.Show(this, result.Message, "回滚失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateRollbackButtonState()
    {
        if (_selectedAdapter == null)
        {
            RollbackButton.IsEnabled = false;
            RollbackButton.ToolTip = "未选择网卡";
            return;
        }

        var snap = _applyService.GetSnapshot(_selectedAdapter.Id, GetApplyIpVersion());
        RollbackButton.IsEnabled = snap != null;
        RollbackButton.ToolTip = snap != null
            ? $"点击回滚到：{snap.Summary}"
            : $"当前网卡暂无 {GetApplyIpVersion()} 修改前快照";
    }

    #endregion

    #region Custom Nodes, Import/Export, Context Menu, Settings & Theme

    private void AddCustomNode_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new CustomDnsDialog(null, ThemeService.ResolveIsDark(_settings.ThemeMode)) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultNode != null)
        {
            _allNodes.Insert(0, dlg.ResultNode);
            _repoService.SaveCustomNodes(_allNodes);

            // Switch to Custom or All if user wants to see it immediately
            if (GetSelectedCategoryFilter() is not ("自定义" or "ALL"))
                CatCustomRadio.IsChecked = true;

            ApplyFilters();
            SetStatus($"已添加自定义 DNS 节点：{dlg.ResultNode.Name} ({dlg.ResultNode.Ip})");
        }
    }

    private void RowDeleteCustom_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DnsNodeItem node && node.IsCustom)
        {
            DeleteCustomNode(node);
        }
    }

    private void DeleteCustomNode(DnsNodeItem node)
    {
        if (!node.IsCustom) return;
        if (MessageBox.Show(this, $"确定删除自定义节点 [{node.Name} ({node.Ip})] 吗？", "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _allNodes.Remove(node);
            _repoService.SaveCustomNodes(_allNodes);
            ApplyFilters();
            SetStatus($"已删除自定义节点：{node.Name}");
        }
    }

    private void ImportNodes_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 DNS 节点 JSON 文件",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var imported = _repoService.ImportNodesFromFile(dlg.FileName);
            if (imported.Count == 0)
            {
                MessageBox.Show(this, "文件中未找到有效的 IPv4/IPv6 DNS 节点。", "导入结果", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int added = 0;
            foreach (var item in imported)
            {
                if (!_allNodes.Any(n => n.IsCustom && n.Ip.Equals(item.Ip, StringComparison.OrdinalIgnoreCase)))
                {
                    _allNodes.Insert(0, item);
                    added++;
                }
            }

            _repoService.SaveCustomNodes(_allNodes);
            CatCustomRadio.IsChecked = true;
            ApplyFilters();
            SetStatus($"成功导入 {added} 个自定义 DNS 节点。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导入失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportNodes_Click(object sender, RoutedEventArgs e)
    {
        var visible = _nodesView?.Cast<DnsNodeItem>().ToList() ?? new List<DnsNodeItem>();
        var dlg = new SaveFileDialog
        {
            Title = "导出当前列表的 DNS 节点",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"dns_nodes_{DateTime.Now:yyyyMMdd}.json"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _repoService.ExportNodesToFile(dlg.FileName, visible);
            SetStatus($"已导出 {visible.Count} 个节点到 {dlg.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ContextSetPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (DnsGrid.SelectedItem is DnsNodeItem node) SetAsPrimary(node);
    }

    private void ContextSetSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (DnsGrid.SelectedItem is DnsNodeItem node) SetAsSecondary(node);
    }

    private void ContextCopyIp_Click(object sender, RoutedEventArgs e)
    {
        if (DnsGrid.SelectedItem is DnsNodeItem node)
        {
            CopyAddressToClipboard(node.DisplayAddress);
        }
    }

    private void ContextEditCustom_Click(object sender, RoutedEventArgs e)
    {
        if (DnsGrid.SelectedItem is DnsNodeItem node && node.IsCustom)
        {
            var dlg = new CustomDnsDialog(node, ThemeService.ResolveIsDark(_settings.ThemeMode)) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _repoService.SaveCustomNodes(_allNodes);
                ApplyFilters();
                SetStatus($"已更新自定义节点：{node.Name}");
            }
        }
        else
        {
            SetStatus("内置节点不支持直接编辑，可点击“+ 自定义节点”添加新节点。");
        }
    }

    private void ContextDeleteCustom_Click(object sender, RoutedEventArgs e)
    {
        if (DnsGrid.SelectedItem is DnsNodeItem node && node.IsCustom)
            DeleteCustomNode(node);
        else
            SetStatus("仅支持删除用户自定义节点。");
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog(_settings.Benchmark, ThemeService.ResolveIsDark(_settings.ThemeMode)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settings.Benchmark = dlg.ResultOptions;
            _settingsService.Save(_settings);

            _isInitializing = true;
            EnablePingCheck.IsChecked = _settings.Benchmark.EnablePing;
            PingColumn.Visibility = _settings.Benchmark.EnablePing ? Visibility.Visible : Visibility.Collapsed;
            EnablePollutionCheck.IsChecked = _settings.Benchmark.EnablePollutionCheck;
            PollutionColumn.Visibility = _settings.Benchmark.EnablePollutionCheck ? Visibility.Visible : Visibility.Collapsed;
            _isInitializing = false;

            SetStatus($"已更新测速设置：{_settings.Benchmark.TestDomains.Count} 个域名 · 每节点 {_settings.Benchmark.RoundsPerNode} 轮 · 并发 {_settings.Benchmark.Concurrency}。");
        }
    }

    private void CycleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.ThemeMode = _settings.ThemeMode switch
        {
            AppThemeMode.System => AppThemeMode.Light,
            AppThemeMode.Light => AppThemeMode.Dark,
            _ => AppThemeMode.System
        };

        _settingsService.Save(_settings);

        // Smooth GPU-accelerated in-place ColorAnimation (zero DataGrid rebuild / zero lag!)
        ThemeService.ApplyTheme(_settings.ThemeMode, animate: true);
        UpdateThemeButtonLabel();
        PlayThemeSwitchFeedbackAnimation();

        string label = _settings.ThemeMode switch
        {
            AppThemeMode.Light => "浅色毛玻璃",
            AppThemeMode.Dark => "深色毛玻璃",
            _ => "跟随系统"
        };
        SetStatus($"已平滑切换主题：{label}。");
    }

    private void PlayThemeSwitchFeedbackAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // Subtle tactile bounce on the theme button
        var scaleDown = new DoubleAnimation(0.93, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        ThemeBtnScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleDown);
        ThemeBtnScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleDown);

        // Soft glass luminance pulse on the content layer while colors crossfade
        var softFade = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        MainRootGrid.BeginAnimation(OpacityProperty, softFade);
    }

    private void UpdateThemeButtonLabel()
    {
        ThemeToggleButton.Content = _settings.ThemeMode switch
        {
            AppThemeMode.Light => "主题：浅色",
            AppThemeMode.Dark => "主题：深色",
            _ => "主题：跟随系统"
        };
    }

    private void SetStatus(string message) => StatusMessageText.Text = message;

    #endregion
}
