using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.External;

/// <summary>
/// GETs JSON with an on-disk cache. Serves the cached copy while it's fresh, and falls back
/// to a stale copy when offline, so the app keeps working without a connection.
/// </summary>
public sealed class HttpCache
{
    private readonly AppPaths _paths;
    private readonly HttpClient _http;

    public HttpCache(AppPaths paths)
    {
        _paths = paths;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IrregularsToolkit", "0.1"));
    }

    public sealed record Result(string Json, DateTimeOffset FetchedAt, bool FromCache, bool Stale);

    public async Task<Result> GetAsync(string url, TimeSpan maxAge, string? bearer = null,
        bool forceRefresh = false, CancellationToken ct = default)
    {
        var file = Path.Combine(_paths.Cache, Hash(url) + ".json");
        var fi = new FileInfo(file);
        if (!forceRefresh && fi.Exists && DateTime.UtcNow - fi.LastWriteTimeUtc < maxAge)
            return new Result(await File.ReadAllTextAsync(file, ct), fi.LastWriteTimeUtc, true, false);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(bearer))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            await File.WriteAllTextAsync(file, json, ct);
            return new Result(json, DateTimeOffset.UtcNow, false, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && fi.Exists)
        {
            Log.Warn($"Fetch failed for {url}, using cached copy: {ex.Message}");
            return new Result(await File.ReadAllTextAsync(file, ct), fi.LastWriteTimeUtc, true, true);
        }
    }

    private static string Hash(string s) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..16].ToLowerInvariant();
}
