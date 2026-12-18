using System.Net;
using System.Text.RegularExpressions;
using Irregulars.Core.External;
using Irregulars.Core.Infrastructure;

namespace Irregulars.App.Services;

public sealed record RsiProfile(string Handle, string? Moniker, string? Enlisted, string? Organization, string? OrgRank, string? Location, string? Fluency);

/// <summary>
/// Reads the public RSI citizen page for the logged-in handle (org, enlisted date...).
/// Best effort: it parses HTML, so it can break if RSI changes their site.
/// </summary>
public sealed partial class RsiProfileService
{
    private readonly HttpCache _cache;

    public RsiProfileService(HttpCache cache) => _cache = cache;

    public async Task<RsiProfile?> GetAsync(string handle)
    {
        if (string.IsNullOrWhiteSpace(handle) || !HandleRx().IsMatch(handle)) return null;
        try
        {
            var r = await _cache.GetAsync($"https://robertsspaceindustries.com/citizens/{handle}", TimeSpan.FromHours(12));
            var html = r.Json;
            return new RsiProfile(
                handle,
                Field(html, @"class=""info"">\s*<p class=""entry"">\s*<strong class=""value"">([^<]+)</strong>"),
                Field(html, @"Enlisted</span>\s*<strong class=""value"">([^<]+)</strong>"),
                Field(html, @"class=""entry"">\s*<a href=""/orgs/[^""]+""[^>]*>([^<]+)</a>"),
                Field(html, @"Organization rank</span>\s*<strong class=""value"">([^<]+)</strong>"),
                Field(html, @"Location</span>\s*<strong class=""value"">\s*([^<]+?)\s*</strong>"),
                Field(html, @"Fluency</span>\s*<strong class=""value"">\s*([^<]+?)\s*</strong>"));
        }
        catch (Exception ex)
        {
            Log.Info($"RSI profile lookup failed: {ex.Message}");
            return null;
        }
    }

    private static string? Field(string html, string pattern)
    {
        var m = Regex.Match(html, pattern, RegexOptions.Singleline);
        if (!m.Success) return null;
        var v = WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim());
        return v.Length == 0 ? null : v;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{3,30}$")]
    private static partial Regex HandleRx();
}
