using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Irregulars.App.Controls;

public sealed class InverseBoolToVisibility : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Visible when the value is null or an empty string/collection.</summary>
public sealed class NullToVisibility : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) =>
        IsEmpty(value) ? Visibility.Visible : Visibility.Collapsed;

    internal static bool IsEmpty(object? v) => v switch
    {
        null => true,
        string s => s.Length == 0,
        int i => i == 0,
        System.Collections.ICollection col => col.Count == 0,
        _ => false
    };

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NotNullToVisibility : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) =>
        NullToVisibility.IsEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>"good" / "warn" / "bad" / "info" / "dim" / "accent" → themed brush.</summary>
public sealed class ToneToBrush : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c)
    {
        var key = (value as string)?.ToLowerInvariant() switch
        {
            "good" => "Brush.Good",
            "warn" => "Brush.Warn",
            "bad" => "Brush.Bad",
            "info" => "Brush.Info",
            "accent" => "Brush.Accent",
            "dim" => "Brush.TextDim",
            _ => "Brush.Text"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
