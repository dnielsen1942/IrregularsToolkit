using System.Globalization;
using System.Text.RegularExpressions;

namespace Irregulars.Core.Telemetry;

/// <summary>
/// Parses the text the in-game `/showlocation` chat command puts on the clipboard,
/// e.g. "Coordinates: x:-18930539540.392 y:-2610158765.315 z:0.000".
/// </summary>
public static partial class ShowLocationParser
{
    public static bool TryParse(string? text, out double x, out double y, out double z)
    {
        x = y = z = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Pattern().Match(text);
        if (!m.Success) return false;
        return double.TryParse(m.Groups["x"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x)
               && double.TryParse(m.Groups["y"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y)
               && double.TryParse(m.Groups["z"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out z);
    }

    [GeneratedRegex(@"Coordinates:\s*x:\s*(?<x>-?[\d.]+)\s*y:\s*(?<y>-?[\d.]+)\s*z:\s*(?<z>-?[\d.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
