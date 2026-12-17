using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace ZhenDeDnsBench.Services;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public static class ThemeService
{
    private sealed class ThemeColorChannel : Animatable
    {
        public static readonly DependencyProperty ColorProperty =
            DependencyProperty.Register(
                nameof(Color),
                typeof(Color),
                typeof(ThemeColorChannel),
                new PropertyMetadata(Colors.Transparent));

        public Color Color
        {
            get => (Color)GetValue(ColorProperty);
            set => SetValue(ColorProperty, value);
        }

        protected override Freezable CreateInstanceCore() => new ThemeColorChannel();
    }

    private const int DWMWA_USE_IMMUTABLE_DARK_MODE_PRE20H1 = 19;
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_MAINWINDOW = 2;      // Win11 Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Win11 Acrylic

    private static ResourceDictionary? _livePaletteDict;
    private static readonly Dictionary<string, ThemeColorChannel> _channels = new();
    private static bool? _currentIsDark;

    private static readonly Dictionary<string, Color> LightColors = new()
    {
        ["WindowBgBrush"]              = Parse("#58F0F4FA"),
        ["CardBgBrush"]                = Parse("#C8FFFFFF"),
        ["SubtleBgBrush"]              = Parse("#99EDF2F8"),
        ["ControlBgBrush"]             = Parse("#DCFFFFFF"),
        ["ControlHoverBgBrush"]        = Parse("#EBEEF5FF"),
        ["BorderBrushColor"]           = Parse("#75CBD5E1"),
        ["StrongBorderBrush"]          = Parse("#B094A3B8"),

        ["TextPrimaryBrush"]           = Parse("#FF0F172A"),
        ["TextSecondaryBrush"]         = Parse("#FF475569"),
        ["TextMutedBrush"]             = Parse("#FF64748B"),

        ["AccentBrush"]                = Parse("#FF0067C0"),
        ["AccentHoverBrush"]           = Parse("#FF005AA8"),
        ["AccentPressedBrush"]         = Parse("#FF004C8F"),
        ["AccentSoftBgBrush"]          = Parse("#D8E7F3FF"),
        ["AccentTextBrush"]            = Parse("#FFFFFFFF"),

        ["SecondaryAccentBrush"]       = Parse("#FF0F766E"),
        ["SecondaryAccentSoftBgBrush"] = Parse("#D8E2F7F4"),

        ["FastBgBrush"]                = Parse("#D8DCFCE7"),
        ["FastFgBrush"]                = Parse("#FF15803D"),
        ["MedBgBrush"]                 = Parse("#D8FEF3C7"),
        ["MedFgBrush"]                 = Parse("#FFB45309"),
        ["SlowBgBrush"]                = Parse("#D8FFEDD5"),
        ["SlowFgBrush"]                = Parse("#FFC2410C"),
        ["ErrBgBrush"]                 = Parse("#D8FEE2E2"),
        ["ErrFgBrush"]                 = Parse("#FFB91C1C"),
        ["NeutralPillBgBrush"]         = Parse("#C8E8EEF6"),
        ["NeutralPillFgBrush"]         = Parse("#FF334155"),

        ["RowHoverBrush"]              = Parse("#B8EBF3FD"),
        ["RowSelectedBrush"]           = Parse("#D0DFEEFC"),
        ["GridHeaderBgBrush"]          = Parse("#B8F4F7FC"),
        ["DataGridBgBrush"]            = Parse("#98FFFFFF"),
        ["PopupBgBrush"]               = Parse("#F4FFFFFF"),
        ["DangerBrush"]                = Parse("#FFDC2626"),
        ["DangerSoftBgBrush"]          = Parse("#D8FEF2F2"),
    };

    private static readonly Dictionary<string, Color> DarkColors = new()
    {
        ["WindowBgBrush"]              = Parse("#6812151C"),
        ["CardBgBrush"]                = Parse("#B41E222C"),
        ["SubtleBgBrush"]              = Parse("#99282D3A"),
        ["ControlBgBrush"]             = Parse("#BC252A36"),
        ["ControlHoverBgBrush"]        = Parse("#D4313849"),
        ["BorderBrushColor"]           = Parse("#554B5568"),
        ["StrongBorderBrush"]          = Parse("#8864748B"),

        ["TextPrimaryBrush"]           = Parse("#FFF1F5F9"),
        ["TextSecondaryBrush"]         = Parse("#FFB4C0D2"),
        ["TextMutedBrush"]             = Parse("#FF8694A8"),

        ["AccentBrush"]                = Parse("#FF4DA6FF"),
        ["AccentHoverBrush"]           = Parse("#FF6BB6FF"),
        ["AccentPressedBrush"]         = Parse("#FF3393F5"),
        ["AccentSoftBgBrush"]          = Parse("#B81B334E"),
        ["AccentTextBrush"]            = Parse("#FF08121E"),

        ["SecondaryAccentBrush"]       = Parse("#FF2DD4BF"),
        ["SecondaryAccentSoftBgBrush"] = Parse("#B8163A38"),

        ["FastBgBrush"]                = Parse("#C0143927"),
        ["FastFgBrush"]                = Parse("#FF4ADE80"),
        ["MedBgBrush"]                 = Parse("#C03F3013"),
        ["MedFgBrush"]                 = Parse("#FFFBBF24"),
        ["SlowBgBrush"]                = Parse("#C0462514"),
        ["SlowFgBrush"]                = Parse("#FFFB923C"),
        ["ErrBgBrush"]                 = Parse("#C0421A1E"),
        ["ErrFgBrush"]                 = Parse("#FFF87171"),
        ["NeutralPillBgBrush"]         = Parse("#B82E3545"),
        ["NeutralPillFgBrush"]         = Parse("#FFD5DFEC"),

        ["RowHoverBrush"]              = Parse("#982B3343"),
        ["RowSelectedBrush"]           = Parse("#B8243D5B"),
        ["GridHeaderBgBrush"]          = Parse("#B8191D26"),
        ["DataGridBgBrush"]            = Parse("#801A1E28"),
        ["PopupBgBrush"]               = Parse("#F4232732"),
        ["DangerBrush"]                = Parse("#FFEF4444"),
        ["DangerSoftBgBrush"]          = Parse("#C03F1D21"),
    };

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static bool IsWindows11_22H2OrLater()
    {
        var v = Environment.OSVersion.Version;
        return v.Major >= 10 && v.Build >= 22621;
    }

    public static bool IsTransparencyEffectEnabled()
    {
        if (SystemParameters.IsRemoteSession)
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("EnableTransparency") is int val)
                return val != 0;
        }
        catch { }

        return true;
    }

    private static Color GetEffectiveWindowBgColor(bool isDark)
    {
        if (!IsTransparencyEffectEnabled())
        {
            // Solid opaque fallback when Windows transparency is disabled or over RDP (prevents black window!)
            return isDark ? Parse("#FF161922") : Parse("#FFF3F5F9");
        }

        if (!IsWindows11_22H2OrLater())
        {
            // Windows 10 / Win11 21H2 BlurBehind looks cleanest with slightly richer frosted tint
            return isDark ? Parse("#A8141822") : Parse("#A8F0F4FA");
        }

        // Native Windows 11 22H2+ Acrylic
        return isDark ? DarkColors["WindowBgBrush"] : LightColors["WindowBgBrush"];
    }

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch { }
        return false;
    }

    public static bool ResolveIsDark(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => IsSystemDarkTheme()
    };

    public static void InitializePalette(AppThemeMode mode)
    {
        bool isDark = ResolveIsDark(mode);
        _currentIsDark = isDark;
        var palette = isDark ? DarkColors : LightColors;

        var app = Application.Current;
        if (app == null) return;

        _livePaletteDict = new ResourceDictionary();
        _channels.Clear();

        foreach (var kv in palette)
        {
            var initialColor = kv.Key == "WindowBgBrush" ? GetEffectiveWindowBgColor(isDark) : kv.Value;
            var channel = new ThemeColorChannel { Color = initialColor };
            var brush = new SolidColorBrush(initialColor);
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding(nameof(ThemeColorChannel.Color))
            {
                Source = channel,
                Mode = BindingMode.OneWay
            });

            _channels[kv.Key] = channel;
            _livePaletteDict[kv.Key] = brush;
        }

        app.Resources.MergedDictionaries.Insert(0, _livePaletteDict);
    }

    public static void ApplyTheme(AppThemeMode mode, bool animate = true)
    {
        bool isDark = ResolveIsDark(mode);
        if (_livePaletteDict == null || _channels.Count == 0)
        {
            InitializePalette(mode);
        }
        else if (_currentIsDark != isDark)
        {
            _currentIsDark = isDark;
            var targetPalette = isDark ? DarkColors : LightColors;
            var duration = TimeSpan.FromMilliseconds(260);
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            foreach (var kv in targetPalette)
            {
                if (_channels.TryGetValue(kv.Key, out var channel) && !channel.IsFrozen)
                {
                    var targetColor = kv.Key == "WindowBgBrush" ? GetEffectiveWindowBgColor(isDark) : kv.Value;
                    if (animate)
                    {
                        var anim = new ColorAnimation
                        {
                            To = targetColor,
                            Duration = duration,
                            EasingFunction = easing
                        };
                        channel.BeginAnimation(ThemeColorChannel.ColorProperty, anim);
                    }
                    else
                    {
                        channel.BeginAnimation(ThemeColorChannel.ColorProperty, null);
                        channel.Color = targetColor;
                    }
                }
            }
        }

        var app = Application.Current;
        if (app == null) return;

        foreach (Window win in app.Windows)
        {
            UpdateWindowDarkAttribute(win, isDark);
        }
    }

    public static void ApplyWindowBackdrop(Window window, bool isDark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            UpdateWindowDarkAttribute(window, isDark);

            // If user disabled Windows transparency effects or is in RDP, bind clean solid opaque surface (never black!)
            if (!IsTransparencyEffectEnabled())
            {
                window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "WindowBgBrush");
                return;
            }

            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            window.Background = Brushes.Transparent;

            var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            if (IsWindows11_22H2OrLater())
            {
                // Native Win11 22H2+ Acrylic frosted glass
                int backdropType = DWMSBT_TRANSIENTWINDOW;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
                if (hr != 0)
                {
                    backdropType = DWMSBT_MAINWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
                }
            }
            else
            {
                // Windows 10 & Win11 21H2: use smooth ACCENT_ENABLE_BLURBEHIND (3) — zero window-drag lag on Win10!
                EnableWin10BlurBehind(hwnd);
            }
        }
        catch { }
    }

    private static void UpdateWindowDarkAttribute(Window window, bool isDark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useDark = isDark ? 1 : 0;
            // Try Win10 20H1+/Win11 attribute (20), fallback to Win10 1809/1903/1909 attribute (19)
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE_PRE20H1, ref useDark, sizeof(int));
            }
        }
        catch { }
    }

    private static void EnableWin10BlurBehind(IntPtr hwnd)
    {
        try
        {
            var accent = new AccentPolicy
            {
                AccentState = 3, // ACCENT_ENABLE_BLURBEHIND (smooth drag on Win10)
                AccentFlags = 2,
                GradientColor = 0
            };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = 19, // WCA_ACCENT_POLICY
                    SizeOfData = size,
                    Data = ptr
                };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }

    #region Native DWM Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    #endregion
}
