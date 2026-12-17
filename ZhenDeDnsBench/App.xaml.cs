using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench;

public partial class App : Application
{
    private readonly AppSettingsService _settingsService = new();
    public UserAppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        // Elevated helper mode for on-demand UAC DNS modification
        if (e.Args.Length >= 3 && e.Args[0].Equals("--apply-dns", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = DnsApplyService.RunElevatedCliMode(e.Args[1], e.Args[2]);
            Environment.Exit(exitCode);
            return;
        }

        // Elevated helper mode for on-demand UAC network repair
        if (e.Args.Length >= 3 && e.Args[0].Equals("--repair-net", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = NetworkRepairService.RunElevatedCliMode(e.Args[1], e.Args[2]);
            Environment.Exit(exitCode);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        base.OnStartup(e);

        Settings = _settingsService.Load();
        ThemeService.InitializePalette(Settings.ThemeMode);

        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        var mainWindow = new MainWindow(Settings, _settingsService);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"程序遇到未预期错误：{e.Exception.Message}\n\n建议重试或反馈该错误信息。",
            "贞德DNS测速工具 - 异常提示",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && Settings.ThemeMode == AppThemeMode.System)
        {
            Dispatcher.Invoke(() => ThemeService.ApplyTheme(AppThemeMode.System, animate: true));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        base.OnExit(e);
    }
}
