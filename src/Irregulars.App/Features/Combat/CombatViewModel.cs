using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Features.Flight;
using Irregulars.App.Features.Personal;
using Irregulars.App.Modules;
using Irregulars.Core.Events;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;

namespace Irregulars.App.Features.Combat;

public sealed record FeedRow(string Time, string Kind, string Victim, string Attacker, string Weapon, string Damage, string Zone, string Tone);
public sealed record Tally(string Name, int Count);

public sealed partial class CombatViewModel : FeatureViewModel
{
    private static readonly string[] DefenceKeys = { "shield", "health", "hull", "armor", "dps", "damage", "distortion", "signature", "emission", "cross" };
    private readonly GameState _state;
    private readonly ActiveShip _ship;

    public CombatViewModel(GameState state, ActiveShip ship, EventBus bus)
    {
        _state = state;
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
