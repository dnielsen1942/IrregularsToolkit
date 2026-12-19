using System.Globalization;
using System.Text.RegularExpressions;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Trading;

public sealed record OcrPrice(string Commodity, double Price, string Line);

/// <summary>
/// Reads commodity names and per-unit prices from an OCR capture of an in-game commodity
/// terminal list. Matches names against the known commodity list to survive OCR noise.
/// </summary>
public static partial class TerminalOcrParser
{
    public static List<OcrPrice> Parse(string text, IReadOnlyCollection<string> commodities)
    {
        var results = new List<OcrPrice>();
        var known = commodities.Select(c => (name: c, norm: Names.Normalize(c))).Where(c => c.norm.Length >= 3)
            .OrderByDescending(c => c.norm.Length).ToList();

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < lines.Length; i++)
        {
            var norm = Names.Normalize(lines[i]);
            var hit = known.FirstOrDefault(k => norm.Contains(k.norm));
            if (hit.name is null) continue;

            // Price is usually on the same line, otherwise within the next two.
            double? price = null;
            for (var j = i; j < Math.Min(lines.Length, i + 3) && price is null; j++)
            {
                var m = PriceRx().Match(lines[j]);
                if (m.Success && double.TryParse(m.Groups["v"].Value.Replace(",", ""), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var v))
                    price = UnitScale(m.Groups["unit"].Value, v) * PerScu(m.Groups["per"].Value);
            }
            if (price is > 0 && results.All(r => r.Commodity != hit.name))
                results.Add(new OcrPrice(hit.name, price.Value, lines[i]));
        }
        return results;
    }

    // Everything is saved per SCU. 1 SCU = 100 cSCU = 1,000,000 µSCU, so a per-cSCU price is
    // multiplied by 100. "Unit" is left as is: it isn't clear what a unit is.
    private static double PerScu(string denominator) => denominator.ToLowerInvariant() switch
    {
        "cscu" => 100,
        "uscu" or "µscu" => 1_000_000,
        _ => 1
    };

    // "k"/"M" abbreviations.
    private static double UnitScale(string unit, double v) => unit.ToLowerInvariant() switch
    {
        "k" => v * 1_000,
        "m" => v * 1_000_000,
        _ => v
    };

    [GeneratedRegex(@"[¤$]?\s*(?<v>\d{1,3}(?:,\d{3})*(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?<unit>[kKmM])?\s*/\s*(?<per>SCU|Unit|uSCU|µSCU|cSCU)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRx();
}
