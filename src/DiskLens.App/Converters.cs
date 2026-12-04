using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace DiskLens.App;

/// <summary>bool → Visibility (parameter "invert" flips it).</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool v && v;
        if (parameter as string == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Enum value equals parameter → true (for radio-style toggle buttons).</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value != null && parameter != null && string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not true || parameter == null) return Binding.DoNothing;
        var t = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (t == typeof(bool)) return bool.Parse(parameter.ToString()!);
        return Enum.Parse(t, parameter.ToString()!);
    }
}

/// <summary>Fraction (0..1) × parameter width (default 100) → pixels.</summary>
public sealed class FractionToWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double f = value is double d ? d : 0;
        double w = parameter != null && double.TryParse(parameter.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 100;
        return Math.Max(0, Math.Min(1, f)) * w;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>"#RRGGBB" → SolidColorBrush.</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value as string ?? "#888888")); }
        catch { return Brushes.Gray; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Turns "LastWrite" / "FileCount" into "Last write" / "File count" for combo boxes.</summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = value?.ToString() ?? "";
        return s switch
        {
            "Auto" => "Auto",
            "System" => "Follow Windows",
            "Light" => "Light",
            "Dark" => "Dark",
            "Mft" => "MFT (fastest, admin)",
            "Enumeration" => "Enumeration",
            "LastWrite" => "Last modified",
            "LastAccess" => "Last accessed",
            "Created" => "Created",
            "FileCount" => "File count",
            "Percent" => "Percent",
            "Allocated" => "Allocated space",
            "Size" => "Size",
            "LastModified" => "Last modified",
            "Bytes" => "Bytes",
            _ => s,
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
