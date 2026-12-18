using System.Text.RegularExpressions;

namespace Irregulars.Core.Telemetry;

/// <summary>Helpers for turning engine identifiers into readable names.</summary>
public static partial class Names
{
    /// <summary>Manufacturer codes used as prefixes in entity class names.</summary>
    public static readonly Dictionary<string, string> Manufacturers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AEGS"] = "Aegis", ["ANVL"] = "Anvil", ["AOPOA"] = "Aopoa", ["ARGO"] = "Argo", ["BANU"] = "Banu",
        ["CNOU"] = "Consolidated Outland", ["CRUS"] = "Crusader", ["DRAK"] = "Drake", ["ESPR"] = "Esperia",
        ["GAMA"] = "Gatac", ["GRIN"] = "Greycat", ["KRIG"] = "Kruger", ["MISC"] = "MISC", ["MRAI"] = "Mirai",
        ["ORIG"] = "Origin", ["RSI"] = "RSI", ["TMBL"] = "Tumbril", ["VNCL"] = "Vanduul", ["XIAN"] = "Aopoa",
        ["XNAA"] = "Aopoa", ["CRUZ"] = "Crusader", ["ARMR"] = "Anvil", ["BEHR"] = "Behring"
    };

    /// <summary>"DRAK_Cutlass_Black_123456789" -> "DRAK_Cutlass_Black" (strips entity id suffixes).</summary>
    public static string StripEntityId(string className) => TrailingId().Replace(className, "");

    /// <summary>"DRAK_Cutlass_Black_123456789" -> "Cutlass Black".</summary>
    public static string ShipDisplayName(string className)
    {
        var parts = StripEntityId(className).Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 1 && Manufacturers.ContainsKey(parts[0])) parts.RemoveAt(0);
        return string.Join(' ', parts);
    }

    public static string? ManufacturerOf(string className)
    {
        var first = className.Split('_')[0];
        return Manufacturers.TryGetValue(first, out var m) ? m : null;
    }

    /// <summary>Generic tidy-up for display of any engine name.</summary>
    public static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var v = StripEntityId(value);
        // NPC / AI names look like "PU_Human_Enemy_GroundCombat_NPC_..."; keep them readable but short.
        if (v.StartsWith("PU_", StringComparison.Ordinal) || v.Contains("_NPC_", StringComparison.Ordinal))
            return "NPC";
        return v.Replace('_', ' ');
    }

    /// <summary>Lowercase letters and digits only, for fuzzy comparisons.</summary>
    public static string Normalize(string? s) =>
        s is null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"(_\d{3,})+$")]
    private static partial Regex TrailingId();
}
