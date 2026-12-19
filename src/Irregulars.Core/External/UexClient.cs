using System.Text.Json;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;

namespace Irregulars.Core.External;

/// <summary>
/// Client for the UEX community API (https://uexcorp.space). Read endpoints work without a token;
/// a token from UEX "My Apps" can be set in Settings for authenticated use.
/// </summary>
public sealed class UexClient
{
    public const string BaseUrl = "https://api.uexcorp.space/2.0/";

    private readonly HttpCache _cache;
    private readonly SettingsStore _settings;

    public UexClient(HttpCache cache, SettingsStore settings)
    {
        _cache = cache;
        _settings = settings;
    }

    public DateTimeOffset? PricesFetchedAt { get; private set; }
    public bool PricesStale { get; private set; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, bool Stale)> _fetched = new();

    /// <summary>When a resource ("terminals", "vehicles"...) was last fetched, and whether that was a saved copy used offline.</summary>
    public (DateTimeOffset At, bool Stale)? Fetched(string resource) =>
        _fetched.TryGetValue(resource, out var f) ? f : null;

    public async Task<List<UexPrice>> GetPricesAsync(bool force = false, CancellationToken ct = default)
    {
        var r = await GetAsync<UexPrice>("commodities_prices_all", TimeSpan.FromMinutes(15), force, ct);
        PricesFetchedAt = r.fetched;
        PricesStale = r.stale;
        return r.items;
    }

    public async Task<List<UexTerminal>> GetTerminalsAsync(bool force = false, CancellationToken ct = default) =>
        (await GetAsync<UexTerminal>("terminals", TimeSpan.FromHours(24), force, ct)).items;

    public async Task<List<UexVehicle>> GetVehiclesAsync(bool force = false, CancellationToken ct = default) =>
        (await GetAsync<UexVehicle>("vehicles", TimeSpan.FromDays(3), force, ct)).items;

    public async Task<List<UexCommodity>> GetCommoditiesAsync(bool force = false, CancellationToken ct = default) =>
        (await GetAsync<UexCommodity>("commodities", TimeSpan.FromHours(6), force, ct)).items;

    private async Task<(List<T> items, DateTimeOffset fetched, bool stale)> GetAsync<T>(
        string resource, TimeSpan maxAge, bool force, CancellationToken ct)
    {
        var r = await _cache.GetAsync(BaseUrl + resource + "/", maxAge, _settings.Current.UexToken, force, ct);
        var env = JsonSerializer.Deserialize<UexEnvelope<T>>(r.Json, Json.Options);
        if (env?.Status is not null && env.Status != "ok")
            Log.Warn($"UEX {resource}: status {env.Status} {env.Message}");
        _fetched[resource] = (r.FetchedAt, r.Stale);
        return (env?.Data ?? new List<T>(), r.FetchedAt, r.Stale);
    }
}
