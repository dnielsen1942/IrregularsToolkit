using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mining;
using Irregulars.Core.Settings;
using Irregulars.Core.Trading;

namespace Irregulars.Core.External;

/// <summary>
/// One kind of outside data the app keeps a copy of (prices, ships, mining equipment...).
/// To swap where something comes from, write a class implementing this (plus whatever reads
/// that provider's format) and register it in App.xaml.cs instead of the current one. The
/// refresher, the Settings › Data sources tab and the Update buttons pick it up by themselves.
/// </summary>
public interface IExternalDataSource
{
    /// <summary>Stable id, e.g. "uex.prices". Used for settings and logs.</summary>
    string Id { get; }
    /// <summary>What it is, e.g. "Commodity prices".</summary>
    string Name { get; }
    /// <summary>Who supplies it, e.g. "UEX". Shown to the user.</summary>
    string Provider { get; }
    /// <summary>Lower runs first; sources with the same order refresh together.</summary>
    int Order { get; }

    /// <summary>When the data in use was fetched from the provider, if known.</summary>
    DateTimeOffset? FetchedAt { get; }
    /// <summary>True when the provider couldn't be reached and an older saved copy is in use.</summary>
    bool Stale { get; }
    /// <summary>Why the last refresh failed, or null.</summary>
    string? Error { get; }

    /// <summary>Fetch from the provider. <paramref name="force"/> skips the saved copy even if it's recent.</summary>
    Task RefreshAsync(bool force, CancellationToken ct = default);
}

/// <summary>Refreshes every registered data source, on launch and when the user asks.</summary>
public sealed class DataRefresher
{
    private readonly IReadOnlyList<IExternalDataSource> _sources;
    private readonly SettingsStore _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DataRefresher(IEnumerable<IExternalDataSource> sources, SettingsStore settings)
    {
        _sources = sources.OrderBy(s => s.Order).ToList();
        _settings = settings;
    }

    public IReadOnlyList<IExternalDataSource> Sources => _sources;
    /// <summary>Id of the source being refreshed, "*" while refreshing everything, or null when idle.</summary>
    public string? Busy { get; private set; }
    public DateTimeOffset? LastRun { get; private set; }

    /// <summary>Raised on start, after each source, and at the end (on a worker thread).</summary>
    public event Action? Changed;

    /// <summary>On launch: fetch fresh copies unless the user turned that off (then only stale data is fetched).</summary>
    public Task StartupAsync() => RefreshAllAsync(force: _settings.Current.ExternalData.RefreshOnLaunch);

    public async Task RefreshAllAsync(bool force = true, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct)) return; // already running
        try
        {
            Busy = "*";
            Changed?.Invoke();
            foreach (var group in _sources.GroupBy(s => s.Order).OrderBy(g => g.Key))
                await Task.WhenAll(group.Select(s => RunOne(s, force, ct)));
            LastRun = DateTimeOffset.Now;
        }
        finally
        {
            Busy = null;
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public async Task RefreshAsync(string id, CancellationToken ct = default)
    {
        var source = _sources.FirstOrDefault(s => s.Id == id);
        if (source is null || !await _gate.WaitAsync(0, ct)) return;
        try
        {
            Busy = id;
            Changed?.Invoke();
            await RunOne(source, force: true, ct);
        }
        finally
        {
            Busy = null;
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task RunOne(IExternalDataSource s, bool force, CancellationToken ct)
    {
        try
        {
            await s.RefreshAsync(force, ct).ConfigureAwait(false);
            Log.Info($"Data source {s.Id}: fetched {s.FetchedAt:u}{(s.Stale ? " (offline, saved copy)" : "")}{(s.Error is null ? "" : " error: " + s.Error)}");
        }
        catch (Exception ex)
        {
            Log.Error($"Refreshing {s.Id} failed", ex);
        }
        Changed?.Invoke();
    }
}

// ---------- The current sources. Each wraps the class the rest of the app already reads from. ----------

public sealed class UexTerminalsSource(TerminalDirectory terminals) : IExternalDataSource
{
    public string Id => "uex.terminals";
    public string Name => "Terminals and locations";
    public string Provider => "UEX";
    public int Order => 0;
    public DateTimeOffset? FetchedAt => terminals.FetchedAt;
    public bool Stale => terminals.Stale;
    public string? Error => terminals.Error;
    public Task RefreshAsync(bool force, CancellationToken ct = default) => terminals.LoadAsync(force);
}

public sealed class UexPricesSource(PriceBook prices) : IExternalDataSource
{
    public string Id => "uex.prices";
    public string Name => "Commodity prices";
    public string Provider => "UEX";
    public int Order => 1; // needs the terminal list first
    public DateTimeOffset? FetchedAt => prices.FetchedAt;
    public bool Stale => prices.Stale;
    public string? Error => prices.Error;
    public Task RefreshAsync(bool force, CancellationToken ct = default) => prices.RefreshAsync(force);
}
public sealed class UexShipsSource(ShipCatalog ships) : IExternalDataSource
{
    public string Id => "uex.ships";
    public string Name => "Ship list, cargo and roles";
    public string Provider => "UEX";
    public int Order => 0;
    public DateTimeOffset? FetchedAt => ships.FetchedAt;
    public bool Stale => ships.Stale;
    public string? Error => ships.Error;
    public Task RefreshAsync(bool force, CancellationToken ct = default) => ships.LoadAsync(force);
}

public sealed class WikiShipSpecsSource(ShipCatalog ships) : IExternalDataSource
{
    public string Id => "wiki.ship-specs";
    public string Name => "Ship specs (shields, speeds, fuel...)";
    public string Provider => "Star Citizen Wiki";
    public int Order => 0;
    public DateTimeOffset? FetchedAt => ships.SpecsRefreshedAt;
    public bool Stale => false;
    public string? Error => null;

    // Specs are fetched one ship at a time when a page needs them, so "refresh" means: drop the
    // saved copies, and fetch each ship again the next time it's shown.
    public Task RefreshAsync(bool force, CancellationToken ct = default)
    {
        if (force) ships.RefreshSpecs();
        return Task.CompletedTask;
    }
}

public sealed class WikiMiningEquipmentSource(MiningEquipmentCatalog equipment) : IExternalDataSource
{
    public string Id => "wiki.mining-equipment";
    public string Name => "Mining lasers, modules and gadgets";
    public string Provider => "Star Citizen Wiki";
    public int Order => 0;
    public DateTimeOffset? FetchedAt => equipment.FetchedAt;
    public bool Stale => equipment.Stale;
    public string? Error => equipment.Error;
    public Task RefreshAsync(bool force, CancellationToken ct = default) => equipment.LoadAsync(force);
}