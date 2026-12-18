using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Features.Personal;
using Irregulars.App.Modules;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;

namespace Irregulars.App.Features.Flight;

public sealed class FlightReference
{
    public List<RefSection> Sections { get; set; } = new();
}

public sealed class RefSection
{
    public string Title { get; set; } = "";
    public List<string> Items { get; set; } = new();
}

public sealed partial class LiveValue : ObservableObject
{
    public required string Purpose { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _text = "—";
    [ObservableProperty] private string _tone = "";
    [ObservableProperty] private string _time = "";
}

public sealed record DamageLine(string Time, string Text, string Tone);

public sealed partial class FlightViewModel : FeatureViewModel
{
    private const string ReferenceFile = "flight_reference.json";
    private static readonly string[] FlightKeys =
        { "speed", "scm", "afterburner", "pitch", "yaw", "roll", "accel", "fuel", "quantum", "health", "hull", "shield", "armor", "mass" };

    private readonly GameState _state;
    private readonly ActiveShip _ship;
    private readonly DataFiles _data;

    public FlightViewModel(GameState state, ActiveShip ship, DataFiles data, EventBus bus)
    {
        _state = state;
        _ship = ship;
        _data = data;

        var refresh = Debounced(Refresh);
        Action<StateArea> onState = a => { if (a is StateArea.Vehicle or StateArea.Combat) refresh(); };
        state.Changed += onState;
        ship.Changed += refresh;
        Action<string> onData = f => { if (f == ReferenceFile) OnUi(LoadReference); };
        data.Changed += onData;
        OnCleanup(() =>
        {
            state.Changed -= onState;
            ship.Changed -= refresh;
            data.Changed -= onData;
        });

        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose").StartsWith("flight.", StringComparison.Ordinal), OnOcr);

        LoadReference();
        Refresh();
    }

    [ObservableProperty] private bool _inShip;
    [ObservableProperty] private string? _shipName;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _statusTone = "good";
    [ObservableProperty] private string? _quantumFuel;
    [ObservableProperty] private string? _hydrogenFuel;
    [ObservableProperty] private string? _pad;
    [ObservableProperty] private string? _size;

    public ObservableCollection<SpecLine> Specs { get; } = new();
    public ObservableCollection<LiveValue> Live { get; } = new();
    public ObservableCollection<DamageLine> Damage { get; } = new();
    public ObservableCollection<RefSection> Reference { get; } = new();

    private void LoadReference()
    {
        Reference.Clear();
        foreach (var s in _data.Load<FlightReference>(ReferenceFile).Sections) Reference.Add(s);
    }

    private void Refresh()
    {
        var v = _state.Vehicle;
        InShip = v is not null;
        ShipName = _ship.Current?.Label ?? v?.DisplayName;
        if (v is not null)
        {
            (Status, StatusTone) = v.DestroyLevel switch
            {
                0 => ("Systems nominal", "good"),
                1 => ("VEHICLE DISABLED: soft death. Evacuate or call for help.", "bad"),
                _ => ("VEHICLE DESTROYED", "bad")
            };
        }
        var u = _ship.Current;
        QuantumFuel = u?.FuelQuantum is > 0 ? $"{u.FuelQuantum:N0}" : null;
        HydrogenFuel = u?.FuelHydrogen is > 0 ? $"{u.FuelHydrogen:N0}" : null;
        Pad = u?.PadType;
        Size = u is null ? null : $"{u.Length:N0} × {u.Width:N0} × {u.Height:N0} m";

        Specs.Clear();
        if (_ship.Spec is { } spec)
            foreach (var kv in spec.Specs.Where(s => FlightKeys.Any(k => s.Key.Contains(k, StringComparison.OrdinalIgnoreCase))).Take(30))
                Specs.Add(new SpecLine(kv.Key, kv.Value));

        Damage.Clear();
        var mine = _state.CombatLog.Where(c => c.Kind == "Vehicle" && c.PlayerIsVictim).Reverse().Take(10);
        foreach (var d in mine)
            Damage.Add(new DamageLine(d.Time.ToString("HH:mm:ss"),
                $"Hit by {Names.Clean(d.Attacker)} ({d.DamageType})", "warn"));
    }

    private static readonly Regex Number = new(@"-?\d+(?:[.,]\d+)?", RegexOptions.Compiled);

    private void OnOcr(TelemetryEvent e)
    {
        var purpose = e.Get("purpose");
        var item = Live.FirstOrDefault(l => l.Purpose == purpose);
        if (item is null)
        {
            item = new LiveValue { Purpose = purpose };
            Live.Add(item);
        }
        item.Name = e.Get("region", purpose);
        var text = e.Get("text").Replace('\n', ' ').Trim();
        item.Text = text.Length == 0 ? "(nothing read)" : text;
        item.Time = e.Timestamp.ToString("HH:mm:ss");

        // Simple warning colours for health-like values given as percentages.
        item.Tone = "";
        var m = Number.Match(text);
        if (m.Success && double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var n) &&
            (purpose.Contains("shield") || purpose.Contains("hull") || purpose.Contains("fuel")) && n <= 100)
            item.Tone = n <= 25 ? "bad" : n <= 50 ? "warn" : "good";
    }
}
