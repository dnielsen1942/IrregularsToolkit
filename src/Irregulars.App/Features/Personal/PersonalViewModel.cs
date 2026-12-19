using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Missions;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.App.Features.Personal;

public sealed record SpecLine(string Name, string Value);
public sealed record HistoryLine(string Time, string Text);

public sealed partial class PersonalViewModel : FeatureViewModel
{
    private readonly GameState _state;
    private readonly ActiveShip _ship;
    private readonly ContractTracker _contracts;
    private readonly RsiProfileService _rsi;
    private readonly SettingsStore _settings;
    private string? _profileFor;

    // Which spec lines are relevant for each kind of seat.
    private static readonly Dictionary<PlayerContext, string[]> SeatFocus = new()
    {
        [PlayerContext.Flight] = new[] { "speed", "scm", "afterburner", "pitch", "yaw", "roll", "accel", "fuel", "quantum", "health", "hull", "shield", "armor", "cargo", "mass" },
        [PlayerContext.Combat] = new[] { "dps", "damage", "shield", "health", "hull", "armor", "distortion", "signature", "emission", "cross" },
        [PlayerContext.Mining] = new[] { "cargo", "mining", "health", "shield", "fuel", "quantum", "signature" },
        [PlayerContext.Salvage] = new[] { "cargo", "salvage", "health", "shield", "fuel", "quantum" },
        [PlayerContext.Passenger] = new[] { "quantum", "speed", "crew" }
    };

    public PersonalViewModel(GameState state, ActiveShip ship, ContractTracker contracts, RsiProfileService rsi, SettingsStore settings,
        GameTelemetryClient live)
    {
        _state = state;
        _ship = ship;
        _contracts = contracts;
        _rsi = rsi;
        _settings = settings;

        var refresh = Debounced(Refresh);
        Action<StateArea> onState = _ => refresh();
        state.Changed += onState;
        ship.Changed += refresh;
        contracts.Changed += refresh;
        OnCleanup(() =>
        {
            state.Changed -= onState;
            ship.Changed -= refresh;
            contracts.Changed -= refresh;
        });

        Action<LiveSnapshot> onLive = snap =>
        {
            if (DateTimeOffset.Now - _lastVitals < TimeSpan.FromMilliseconds(500)) return;
            _lastVitals = DateTimeOffset.Now;
            OnUi(() => ApplyVitals(snap));
        };
        live.Updated += onLive;
        OnCleanup(() => live.Updated -= onLive);
        ApplyVitals(live.Current);

        var clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Ui);
        clock.Start();
        OnCleanup(clock.Stop);
        Refresh();
    }

    private DateTimeOffset _lastVitals;

    // ---- Vitals from live telemetry (5.0) ----
    [ObservableProperty] private bool _hasVitals;
    [ObservableProperty] private double? _health;
    [ObservableProperty] private double? _oxygen;
    [ObservableProperty] private double? _hunger;
    [ObservableProperty] private double? _thirst;
    [ObservableProperty] private string? _bodyTemp;
    [ObservableProperty] private string? _heartRate;
    [ObservableProperty] private string? _environment;
    [ObservableProperty] private string _environmentTone = "";

    private void ApplyVitals(LiveSnapshot snap)
    {
        var p = snap.IsLive ? snap.Player : null;
        HasVitals = p is not null;
        Health = p?.HealthPct;
        Oxygen = p?.OxygenPct;
        Hunger = p?.HungerPct;
        Thirst = p?.ThirstPct;
        BodyTemp = p?.BodyTempC is { } t ? $"{t:0.0} °C" : null;
        HeartRate = p?.HeartRate is { } hr ? $"{hr:0} bpm" : null;
        (Environment, EnvironmentTone) = p?.BreathableAir switch
        {
            true => ("Breathable air" + (p.ExternalTempC is { } et ? $" · {et:0} °C" : ""), "good"),
            false => ("No breathable air" + (p.ExternalTempC is { } et2 ? $" · {et2:0} °C" : ""), "warn"),
            _ => (null, "")
        };
    }

    [ObservableProperty] private string _handle = "—";
    [ObservableProperty] private string? _org;
    [ObservableProperty] private string? _enlisted;
    [ObservableProperty] private string? _shard;
    [ObservableProperty] private string _sessionTime = "—";
    [ObservableProperty] private string _location = "Unknown";
    [ObservableProperty] private string? _locationCode;
    [ObservableProperty] private string? _coordinates;
    [ObservableProperty] private int _kills;
    [ObservableProperty] private int _deaths;
    [ObservableProperty] private bool _inShip;
    [ObservableProperty] private string? _shipName;
    [ObservableProperty] private string? _shipMaker;
    [ObservableProperty] private string _seat = "";
    [ObservableProperty] private string _contextTitle = "On foot";
    [ObservableProperty] private string? _shipFacts;
    [ObservableProperty] private string _hullState = "";
    [ObservableProperty] private string _hullTone = "good";
    [ObservableProperty] private int _activeContracts;

    [ObservableProperty] private bool _liveActive;
    [ObservableProperty] private string _jurisdiction = "—";
    [ObservableProperty] private int _crimeStat;
    [ObservableProperty] private string _crimeTone = "good";
    [ObservableProperty] private string _wallet = "—";
    [ObservableProperty] private string _activity = "—";
    [ObservableProperty] private string? _trackedContract;
    [ObservableProperty] private string? _trackedObjective;

    public ObservableCollection<SpecLine> Specs { get; } = new();
    public ObservableCollection<HistoryLine> History { get; } = new();
    public ObservableCollection<string> ContractTitles { get; } = new();

    private void Tick()
    {
        SessionTime = _state.SessionStart is not { } s
            ? "—"
            : _state.GameRunning
                ? Duration(DateTimeOffset.Now - s)
                : _state.SessionEnd is { } end ? $"Offline · last {end.LocalDateTime:MMM d}" : "—";
    }

    private static string Duration(TimeSpan t) =>
        t < TimeSpan.Zero ? "—" : t.TotalHours >= 24 ? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}" : t.ToString(@"hh\:mm\:ss");

    /// <summary>Game.log gives a GUID for the server session; the first block is enough to compare with friends.</summary>
    internal static string? ShortId(string? id) =>
        string.IsNullOrEmpty(id) ? null : id.Split('-')[0].ToUpperInvariant();

    private void Refresh()
    {
        Handle = _state.Handle ?? "Not logged in";
        Shard = ShortId(_state.Shard);
        Location = _state.LocationDisplay;
        LocationCode = _state.LocationCode;
        Coordinates = _state.Coordinates is { } c
            ? $"x {c.X / 1000:N1} km   y {c.Y / 1000:N1} km   z {c.Z / 1000:N1} km   ({_state.CoordinatesTime:HH:mm})"
            : null;
        Kills = _state.Kills;
        Deaths = _state.Deaths;

        LiveActive = _state.LiveActive;
        if (_state.LiveLocation is { } live)
            Jurisdiction = (live.Jurisdiction ?? "None") + (live.ArmisticeZone ? " · Armistice" : "");
        CrimeStat = _state.CrimeStat;
        CrimeTone = _state.CrimeStat == 0 ? "good" : _state.CrimeStat < 3 ? "warn" : "bad";
        Wallet = _state.Balance is { } b ? b.ToString("N0") : "—";
        Activity = _state.ActivityMode ?? "—";
        if (_state.TrackedContract is { } k)
        {
            TrackedContract = k.Title + (k.Giver.Length > 0 ? $"  ·  {k.Giver}" : "");
            TrackedObjective = (k.CurrentObjective ?? "") +
                (k.ObjectivesTotal > 0 ? $"  ({k.ObjectivesCompleted}/{k.ObjectivesTotal})" : "") +
                (k.EndsAt is { } end ? $"  ·  ends {end.LocalDateTime:HH:mm}" : "");
        }
        else
        {
            TrackedContract = null;
            TrackedObjective = null;
        }

        var v = _state.Vehicle;
        InShip = v is not null;
        ShipName = _ship.Current?.Label ?? v?.DisplayName;
        ShipMaker = _ship.Current?.Company ?? v?.Manufacturer;
        Seat = _state.Seat.ToString();
        ContextTitle = _ship.Context switch
        {
            PlayerContext.OnFoot => "On foot",
            PlayerContext.Flight => "Pilot seat",
            PlayerContext.Combat => "Gunnery seat",
            PlayerContext.Mining => "Mining seat",
            PlayerContext.Salvage => "Salvage seat",
            PlayerContext.Passenger => "Passenger",
            _ => ""
        };

        if (v is not null)
        {
            (HullState, HullTone) = v.DestroyLevel switch
            {
                0 => ("Intact", "good"),
                1 => ("Disabled (soft death)", "warn"),
                _ => ("Destroyed", "bad")
            };
            var u = _ship.Current;
            ShipFacts = u is null
                ? "Ship not found in UEX data yet."
                : $"Cargo {u.Scu ?? 0:N0} SCU · Crew {u.Crew ?? "?"} · Pad {u.PadType ?? "?"} · QT fuel {u.FuelQuantum ?? 0:N0} · H₂ {u.FuelHydrogen ?? 0:N0}";
        }

        Specs.Clear();
        if (_ship.Spec is { } spec && SeatFocus.TryGetValue(_ship.Context, out var keys))
            foreach (var kv in spec.Specs.Where(s => keys.Any(k => s.Key.Contains(k, StringComparison.OrdinalIgnoreCase))).Take(24))
                Specs.Add(new SpecLine(kv.Key, kv.Value));

        History.Clear();
        foreach (var h in _state.LocationHistory.Reverse().Take(12))
            History.Add(new HistoryLine(h.Time.ToString("HH:mm"), h.Name));

        var active = _contracts.Active;
        ActiveContracts = active.Count;
        ContractTitles.Clear();
        foreach (var contract in active.Take(8)) ContractTitles.Add(contract.Title);

        if (_settings.Current.FetchRsiProfile && _state.Handle is { } handle && handle != _profileFor)
        {
            _profileFor = handle;
            _ = LoadProfileAsync(handle);
        }
        Tick();
    }

    private async Task LoadProfileAsync(string handle)
    {
        var p = await _rsi.GetAsync(handle);
        if (p is null) return;
        OnUi(() =>
        {
            Org = p.Organization is null ? null : p.OrgRank is null ? p.Organization : $"{p.Organization} · {p.OrgRank}";
            Enlisted = p.Enlisted;
        });
    }
}
