using System.Net;
using System.Net.Sockets;
using System.Windows;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Views;

public partial class SettingsDialog : Window
{
    public BenchmarkOptions ResultOptions { get; private set; }

    public SettingsDialog(BenchmarkOptions current, bool isDark = false)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowBackdrop(this, isDark);

        ResultOptions = new BenchmarkOptions
        {
            TestDomains = new List<string>(current.TestDomains),
            RoundsPerNode = current.RoundsPerNode,
            Concurrency = current.Concurrency,
            TimeoutMs = current.TimeoutMs,
            EnablePing = current.EnablePing,
            EnablePollutionCheck = current.EnablePollutionCheck,
            PlainDnsTransport = current.PlainDnsTransport,
            BootstrapDnsServers = new List<string>(current.BootstrapDnsServers ?? new List<string> { "223.5.5.5", "119.29.29.29" }),
            PreferAdapterDnsAsBootstrap = current.PreferAdapterDnsAsBootstrap
        };

        LoadToUi(ResultOptions);
    }

    private void LoadToUi(BenchmarkOptions opts)
    {
        DomainsBox.Text = string.Join(Environment.NewLine, opts.TestDomains);
        RoundsBox.Text = opts.RoundsPerNode.ToString();
        ConcurrencyBox.Text = opts.Concurrency.ToString();
        TimeoutBox.Text = opts.TimeoutMs.ToString();
        EnablePingCheck.IsChecked = opts.EnablePing;
        EnablePollutionCheck.IsChecked = opts.EnablePollutionCheck;
        BootstrapDnsBox.Text = string.Join(", ", opts.BootstrapDnsServers);
        PreferAdapterBootstrapCheck.IsChecked = opts.PreferAdapterDnsAsBootstrap;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        LoadToUi(new BenchmarkOptions());
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var domains = DomainsBox.Text
            .Split(new[] { '\r', '\n', ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim())
            .Where(d => d.Contains('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (domains.Count == 0)
        {
            MessageBox.Show(this, "请至少填写一个有效测试域名（如 www.baidu.com）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(RoundsBox.Text.Trim(), out int rounds) || rounds < 1 || rounds > 10)
        {
            MessageBox.Show(this, "测速轮次请填写 1 到 10 之间的整数。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(ConcurrencyBox.Text.Trim(), out int conc) || conc < 1 || conc > 64)
        {
            MessageBox.Show(this, "最大并发数请填写 1 到 64 之间的整数。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TimeoutBox.Text.Trim(), out int timeout) || timeout < 300 || timeout > 5000)
        {
            MessageBox.Show(this, "超时时间请填写 300 到 5000 之间的毫秒数。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var bsRaw = BootstrapDnsBox.Text
            .Split(new[] { ',', ';', ' ', '\r', '\n', '，' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .ToList();

        var bsValid = new List<string>();
        foreach (var item in bsRaw)
        {
            if (IPAddress.TryParse(item, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var norm = ip.ToString();
                if (!bsValid.Contains(norm)) bsValid.Add(norm);
            }
            else
            {
                MessageBox.Show(this, $"Bootstrap DNS “{item}” 不是有效的 IPv4 地址。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                BootstrapDnsBox.Focus();
                return;
            }
        }

        if (bsValid.Count == 0)
        {
            bsValid.AddRange(new[] { "223.5.5.5", "119.29.29.29" });
        }

        ResultOptions = new BenchmarkOptions
        {
            TestDomains = domains,
            RoundsPerNode = rounds,
            Concurrency = conc,
            TimeoutMs = timeout,
            EnablePing = EnablePingCheck.IsChecked == true,
            EnablePollutionCheck = EnablePollutionCheck.IsChecked == true,
            PlainDnsTransport = ResultOptions.PlainDnsTransport,
            BootstrapDnsServers = bsValid,
            PreferAdapterDnsAsBootstrap = PreferAdapterBootstrapCheck.IsChecked == true
        };

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
