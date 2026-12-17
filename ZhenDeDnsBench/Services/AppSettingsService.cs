using System.IO;
using System.Text.Json;
using ZhenDeDnsBench.Models;

namespace ZhenDeDnsBench.Services;

public class UserAppSettings
{
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public BenchmarkOptions Benchmark { get; set; } = new();
    public bool ShowAllAdapters { get; set; } = false;
}

public class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;

    public AppSettingsService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZhenDeDnsBench");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public UserAppSettings Load()
    {
        if (!File.Exists(_settingsPath))
            return new UserAppSettings();

        try
        {
            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<UserAppSettings>(json, JsonOptions) ?? new UserAppSettings();
            settings.Benchmark ??= new BenchmarkOptions();
            if (settings.Benchmark.TestDomains == null || settings.Benchmark.TestDomains.Count == 0)
            {
                settings.Benchmark.TestDomains = new List<string> { "www.baidu.com", "www.qq.com", "www.taobao.com" };
            }
            if (settings.Benchmark.BootstrapDnsServers == null || settings.Benchmark.BootstrapDnsServers.Count == 0)
            {
                settings.Benchmark.BootstrapDnsServers = new List<string> { "223.5.5.5", "119.29.29.29" };
            }
            if (settings.Benchmark.PlainDnsTransport is not ("UDP" or "TCP"))
            {
                settings.Benchmark.PlainDnsTransport = "UDP";
            }
            return settings;
        }
        catch
        {
            return new UserAppSettings();
        }
    }

    public void Save(UserAppSettings settings)
    {
        try
        {
            string tmp = _settingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tmp, _settingsPath, overwrite: true);
        }
        catch { }
    }
}
