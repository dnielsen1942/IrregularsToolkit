using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Features.Flight;
using Irregulars.App.Features.Personal;
using Irregulars.App.Modules;
using Irregulars.Core.Events;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.App.Features.Combat;

public sealed record FeedRow(string Time, string Kind, string Victim, string Attacker, string Weapon, string Damage, string Zone, string Tone);
public sealed record Tally(string Name, int Count);

public sealed partial class CombatViewModel : FeatureViewModel
{
    private static readonly string[] DefenceKeys = { "shield", "health", "hull", "armor", "dps", "damage", "distortion", "signature", "emission", "cross" };
    private readonly GameState _state;
    private readonly ActiveShip _ship;

    public CombatViewModel(GameState state, ActiveShip ship, EventBus bus, GameTelemetryClient live)
    {
        Action<LiveSnapshot> onLive = snap =>
        {
            if (DateTimeOffset.Now - _lastLive < TimeSpan.FromMilliseconds(250)) return;
            _lastLive = DateTimeOffset.Now;
            OnUi(() => ApplyLive(snap));
        };
        live.Updated += onLive;
        OnCleanup(() => live.Updated -= onLive);
        ApplyLive(live.Current);        _state = state;
        _ship = ship;
        var refresh = Debounced(Refresh);
        Action<StateArea> onState = a => { if (a is StateArea.Combat or StateArea.Vehicle or StateArea.Session) refresh(); };
        state.Changed += onState;
        ship.Changed += refresh;
        OnCleanup(() =>
        {
            state.Changed -= onState;
            ship.Changed -= refresh;
        });
        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose").StartsWith("combat.", StringComparison.Ordinal), OnOcr);
        Refresh();
    }

    [ObservableProperty] private string _mode = "On foot";
    [ObservableProperty] private bool _inShip;
    [ObservableProperty] private int _kills;
    [ObservableProperty] private int _deaths;
    [ObservableProperty] private int _vehicleKills;
    [ObservableProperty] private string _kd = "—";
    [ObservableProperty] private string? _lastDeath;
    [ObservableProperty] private string? _lastDeathDetail;
    [ObservableProperty] private bool _onlyMine = true;

    // ---- Live ship status in a fight (5.0 telemetry) ----
    private DateTimeOffset _lastLive;
    [ObservableProperty] private bool _hasLiveShip;
    [ObservableProperty] private double? _hullPct;
    [ObservableProperty] private double? _shieldFront;
    [ObservableProperty] private double? _shieldBack;
    [ObservableProperty] private double? _shieldLeft;
    [ObservableProperty] private double? _shieldRight;
    [ObservableProperty] private double? _speed;
    [ObservableProperty] private double _speedMax = 300;
    [ObservableProperty] private int _crimeStat;
    [ObservableProperty] private string _zone = "";
    [ObservableProperty] private string _zoneTone = "";

    /// <summary>Threat and damage lamps that matter in a fight. Dark = nominal.</summary>
    public ObservableCollection<LampItem> Threats { get; } = new(
        new[] { "Missile", "Hit", "Shields", "Weapons", "Power", "Thrusters", "Cooling", "Proximity" }.Select(n => new LampItem(n)));

    private void ApplyLive(LiveSnapshot snap)
    {
        var ship = snap.IsLive ? snap.Ship : null;
        HasLiveShip = ship is not null;
        CrimeStat = snap.Player?.CrimeStat ?? 0;
        (Zone, ZoneTone) = snap.Player?.Location is { } loc
            ? (loc.ArmisticeZone ? "Armistice zone: weapons locked" : loc.Jurisdiction ?? "", loc.ArmisticeZone ? "good" : "")
            : ("", "");
        if (ship is null)
        {
            foreach (var l in Threats) l.State = "off";
            return;
        }
        HullPct = ship.HullPct;
        double? Face(string name) => ship.ShieldFaces.Where(f => f.Face == name).Select(f => (double?)f.Pct).FirstOrDefault() ?? ship.ShieldPct;
        ShieldFront = Face("Front");
        ShieldBack = Face("Back");
        ShieldLeft = Face("Left");
        ShieldRight = Face("Right");
        Speed = ship.SpeedMs;
        if (ship.SpeedMs > SpeedMax * 0.95) SpeedMax = Math.Ceiling(ship.SpeedMs * 1.25 / 50) * 50;
        foreach (var lamp in Threats)
            lamp.State = ship.Annunciators.TryGetValue(lamp.Label, out var w)
                ? w switch { Warning.Major => "bad", Warning.Minor => "warn", _ => "off" }
                : "off";
    }

    public ObservableCollection<FeedRow> Feed { get; } = new();
    public ObservableCollection<Tally> Nemeses { get; } = new();
    public ObservableCollection<Tally> WeaponsAgainst { get; } = new();
    public ObservableCollection<SpecLine> Defence { get; } = new();
    public ObservableCollection<LiveValue> Live { get; } = new();

    partial void OnOnlyMineChanged(bool value) => Refresh();

    private void Refresh()
    {
        InShip = _state.Vehicle is not null;
        Mode = InShip ? $"Ship combat · {_ship.Current?.Label ?? _state.Vehicle!.DisplayName} · {_state.Seat}" : "On foot (FPS)";
        Kills = _state.Kills;
        Deaths = _state.Deaths;
        VehicleKills = _state.VehicleKills;
        Kd = Deaths == 0 ? (Kills > 0 ? $"{Kills:0.0}" : "—") : $"{(double)Kills / Deaths:0.00}";

        if (_state.LastDeath is { } d)
        {
            LastDeath = $"{Names.Clean(d.Attacker)} · {Names.Clean(d.Weapon)}";
            LastDeathDetail = $"{d.Time:HH:mm:ss} · {d.DamageType} · {Names.Clean(d.Zone)}";
        }
        else
        {
            LastDeath = null;
            LastDeathDetail = null;
        }

        var log = _state.CombatLog;
        Feed.Clear();
        foreach (var c in log.Where(c => !OnlyMine || c.PlayerIsVictim || c.PlayerIsAttacker).Reverse().Take(200))
            Feed.Add(new FeedRow(c.Time.ToString("HH:mm:ss"), c.Kind, Names.Clean(c.Victim), Names.Clean(c.Attacker),
                Names.Clean(c.Weapon), c.DamageType, Names.Clean(c.Zone),
                c.PlayerIsVictim ? "bad" : c.PlayerIsAttacker ? "good" : ""));

        Nemeses.Clear();
        foreach (var g in log.Where(c => c.PlayerIsVictim && c.Kind == "Death")
                     .GroupBy(c => Names.Clean(c.Attacker)).OrderByDescending(g => g.Count()).Take(5))
            Nemeses.Add(new Tally(g.Key, g.Count()));

        WeaponsAgainst.Clear();
        foreach (var g in log.Where(c => c.PlayerIsVictim && c.Weapon.Length > 0)
                     .GroupBy(c => Names.Clean(c.Weapon)).OrderByDescending(g => g.Count()).Take(5))
            WeaponsAgainst.Add(new Tally(g.Key, g.Count()));

        Defence.Clear();
        if (InShip && _ship.Spec is { } spec)
            foreach (var kv in spec.Specs.Where(s => DefenceKeys.Any(k => s.Key.Contains(k, StringComparison.OrdinalIgnoreCase))).Take(20))
                Defence.Add(new SpecLine(kv.Key, kv.Value));
    }

    private void OnOcr(TelemetryEvent e)
    {
        var purpose = e.Get("purpose");
        var item = Live.FirstOrDefault(l => l.Purpose == purpose);
        if (item is null) Live.Add(item = new LiveValue { Purpose = purpose });
        item.Name = e.Get("region", purpose);
        item.Text = e.Get("text").Replace('\n', ' ').Trim();
        item.Time = e.Timestamp.ToString("HH:mm:ss");
    }
}
