using System.Windows;
using System.Windows.Media;
using Irregulars.Core.Settings;

namespace Irregulars.App.Theme;

/// <summary>
/// Owns the colour palette and fonts. Every style references these keys with DynamicResource,
/// so changing a colour here restyles the whole running app instantly.
/// </summary>
public sealed class ThemeManager
{
    /// <summary>Palette keys, in the order shown in Settings, with a description for users.</summary>
    public static readonly (string Key, string Label)[] Keys =
    {
        ("Bg", "Window background"),
        ("Panel", "Panel"),
        ("PanelAlt", "Raised / hover"),
        ("Border", "Lines and borders"),
        ("Text", "Text"),
        ("TextDim", "Secondary text"),
        ("Accent", "Accent"),
        ("AccentText", "Text on accent"),
        ("Good", "Good / OK"),
        ("Warn", "Caution"),
        ("Bad", "Danger"),
        ("Info", "Information")
    };

    public static readonly Dictionary<string, Dictionary<string, string>> Presets = new()
    {
        // Default: neutral charcoal greys with a muted brass accent, like instrument panels.
        ["Graphite"] = new()
        {
            ["Bg"] = "#1D1E20", ["Panel"] = "#25272A", ["PanelAlt"] = "#2F3135", ["Border"] = "#3B3E43",
            ["Text"] = "#D7D8DA", ["TextDim"] = "#8D9197", ["Accent"] = "#C8A25A", ["AccentText"] = "#1D1E20",
            ["Good"] = "#86A97E", ["Warn"] = "#D2A54B", ["Bad"] = "#C7665B", ["Info"] = "#7F9DB4"
        },
        ["Gunmetal"] = new()
        {
            ["Bg"] = "#1A1D21", ["Panel"] = "#22262B", ["PanelAlt"] = "#2B3036", ["Border"] = "#383E46",
            ["Text"] = "#D3D7DC", ["TextDim"] = "#878E97", ["Accent"] = "#8FA7BB", ["AccentText"] = "#14171A",
            ["Good"] = "#82A685", ["Warn"] = "#CFA552", ["Bad"] = "#C46A62", ["Info"] = "#8FA7BB"
        },
        ["Ash"] = new()
        {
            ["Bg"] = "#2C2D2F", ["Panel"] = "#353638", ["PanelAlt"] = "#3F4043", ["Border"] = "#4C4E52",
            ["Text"] = "#E2E2E2", ["TextDim"] = "#9EA0A4", ["Accent"] = "#D0D0D0", ["AccentText"] = "#2C2D2F",
            ["Good"] = "#93B38B", ["Warn"] = "#D9B15C", ["Bad"] = "#D07468", ["Info"] = "#93AFC4"
        },
        ["Concrete"] = new()
        {
            ["Bg"] = "#DCDDDE", ["Panel"] = "#E8E9EA", ["PanelAlt"] = "#F2F2F3", ["Border"] = "#B9BBBE",
            ["Text"] = "#232427", ["TextDim"] = "#5F6267", ["Accent"] = "#4F5B66", ["AccentText"] = "#F2F2F3",
            ["Good"] = "#3F7A45", ["Warn"] = "#9A6B12", ["Bad"] = "#A33A30", ["Info"] = "#38617F"
        },
        ["High contrast"] = new()
        {
            ["Bg"] = "#000000", ["Panel"] = "#0E0E0E", ["PanelAlt"] = "#1C1C1C", ["Border"] = "#6A6A6A",
            ["Text"] = "#FFFFFF", ["TextDim"] = "#C4C4C4", ["Accent"] = "#FFD24A", ["AccentText"] = "#000000",
            ["Good"] = "#6CE07A", ["Warn"] = "#FFD24A", ["Bad"] = "#FF6B5E", ["Info"] = "#7CC4FF"
        }
    };

    private readonly SettingsStore _settings;

    public ThemeManager(SettingsStore settings)
    {
        _settings = settings;
        settings.Changed += area => { if (area == "theme") Apply(); };
    }

    public Dictionary<string, string> EffectivePalette()
    {
        var t = _settings.Current.Theme;
        var baseP = Presets.TryGetValue(t.Preset, out var p) ? p : Presets["Graphite"];
        var result = new Dictionary<string, string>(baseP);
        foreach (var (k, v) in t.Overrides)
            if (TryColor(v, out _)) result[k] = v;
        return result;
    }

    public void Apply()
    {
        var res = Application.Current.Resources;
        var t = _settings.Current.Theme;
        foreach (var (key, hex) in EffectivePalette())
        {
            if (!TryColor(hex, out var c)) continue;
            res[$"Color.{key}"] = c;
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            res[$"Brush.{key}"] = brush;
        }

        // Translucent variants for selection highlights and subtle fills.
        if (TryColor(EffectivePalette()["Accent"], out var accent))
        {
            res["Brush.AccentSoft"] = Frozen(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
            res["Brush.AccentFaint"] = Frozen(Color.FromArgb(0x18, accent.R, accent.G, accent.B));
        }

        res["Font.Ui"] = new FontFamily(string.IsNullOrWhiteSpace(t.UiFont) ? "Bahnschrift, Segoe UI" : $"{t.UiFont}, Segoe UI");
        res["Font.Mono"] = new FontFamily(string.IsNullOrWhiteSpace(t.MonoFont) ? "Cascadia Mono, Consolas" : $"{t.MonoFont}, Consolas");
        var size = Math.Clamp(t.FontSize, 10, 22);
        res["Font.Size"] = size;
        res["Font.Size.Small"] = Math.Round(size * 0.85, 1);
        res["Font.Size.Large"] = Math.Round(size * 1.35, 1);
        res["Font.Size.Huge"] = Math.Round(size * 2.2, 1);
        res["Radius"] = new CornerRadius(Math.Clamp(t.CornerRadius, 0, 10));
        Applied?.Invoke();
    }

    /// <summary>Raised after colours or fonts change, so drawn controls can repaint.</summary>
    public static event Action? Applied;

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static bool TryColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex.Trim());
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
