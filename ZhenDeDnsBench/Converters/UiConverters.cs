using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ZhenDeDnsBench.Models;
using ZhenDeDnsBench.Services;

namespace ZhenDeDnsBench.Converters;

public class LatencyTierToBgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var tier = value is LatencyTier t ? t : LatencyTier.None;
        string key = tier switch
        {
            LatencyTier.Fast => "FastBgBrush",
            LatencyTier.Medium => "MedBgBrush",
            LatencyTier.Slow => "SlowBgBrush",
            LatencyTier.Error => "ErrBgBrush",
            _ => "NeutralPillBgBrush"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class LatencyTierToFgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var tier = value is LatencyTier t ? t : LatencyTier.None;
        string key = tier switch
        {
            LatencyTier.Fast => "FastFgBrush",
            LatencyTier.Medium => "MedFgBrush",
            LatencyTier.Slow => "SlowFgBrush",
            LatencyTier.Error => "ErrFgBrush",
            _ => "NeutralPillFgBrush"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase))
            flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public class PollutionLevelToBgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = value is PollutionLevel l ? l : PollutionLevel.None;
        string key = level switch
        {
            PollutionLevel.Clean => "FastBgBrush",
            PollutionLevel.Warning => "MedBgBrush",
            PollutionLevel.Danger => "ErrBgBrush",
            _ => "NeutralPillBgBrush"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class PollutionLevelToFgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = value is PollutionLevel l ? l : PollutionLevel.None;
        string key = level switch
        {
            PollutionLevel.Clean => "FastFgBrush",
            PollutionLevel.Warning => "MedFgBrush",
            PollutionLevel.Danger => "ErrFgBrush",
            _ => "NeutralPillFgBrush"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
