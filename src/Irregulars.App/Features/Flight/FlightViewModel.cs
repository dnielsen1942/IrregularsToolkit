using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Features.Personal;
using Irregulars.App.Modules;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;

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
    private readonly GameTelemetryClient _live;
    private DateTimeOffset _lastLive;

    public FlightViewModel(GameState state, ActiveShip ship, DataFiles data, EventBus bus, GameTelemetryClient live)
    {
        _state = state;
        _ship = ship;
        _data = data;
        _live = live;

        Action<LiveSnapshot> onLive = snap =>
        {
            // ~4 UI updates a second is plenty for readouts.
            if (DateTimeOffset.Now - _lastLive < TimeSpan.FromMilliseconds(250)) return;
            _lastLive = DateTimeOffset.Now;
            OnUi(() => ApplyLive(snap));
        };
        live.Updated += onLive;
        OnCleanup(() => live.Updated -= onLive);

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
        ApplyLive(live.Current);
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

    [ObservableProperty] private bool _hasLive;
    [ObservableProperty] private string _liveSource = "";

    /// <summary>Values the game's telemetry provides; these replace OCR regions for the same thing.</summary>
    public ObservableCollection<LiveValue> Telemetry { get; } = new();

    private void ApplyLive(LiveSnapshot snap)
    {
        var ship = snap.IsLive ? snap.Ship : null;
        HasLive = ship is not null;
        LiveSource = snap.Status switch
        {
            LiveStatus.Live when ship is null => "Live telemetry: not at a ship's controls",
            LiveStatus.Live => "Live telemetry",
            LiveStatus.Unauthorized => "Live telemetry needs the passphrase (Settings › Live telemetry)",
            _ => "Live telemetry not connected; using screen reading if set up"
        };
        if (ship is null) { Telemetry.Clear(); return; }

        var rows = new List<(string Key, string Name, string Text, string Tone)>();
        string Tone(double? pct) => pct is null ? "" : pct <= 25 ? "bad" : pct <= 50 ? "warn" : "good";

        if (ship.HullPct is { } hull) rows.Add(("hull", "Hull", $"{hull:0}%", Tone(hull)));
        if (ship.ShieldFaces.Count > 0)
            foreach (var (face, pct) in ship.ShieldFaces) rows.Add(($"shield.{face}", $"Shield {face.ToLowerInvariant()}", $"{pct:0}%", Tone(pct)));
        else if (ship.ShieldPct is { } sh) rows.Add(("shield", "Shields", $"{sh:0}%", Tone(sh)));
        if (ship.HydrogenPct is { } h2) rows.Add(("fuel.h2", "Hydrogen", $"{h2:0}%", Tone(h2)));
        if (ship.QuantumFuelPct is { } qf) rows.Add(("fuel.qt", "Quantum fuel", $"{qf:0}%", Tone(qf)));
        rows.Add(("speed", "Speed", $"{ship.SpeedMs:N0} m/s", ""));
        if (ship.Altitude is { } alt) rows.Add(("alt", "Altitude", $"{alt:N0} m", ""));
        if (!ship.IsLanded && ship.RadarAltitude is > 0 and < 5000) rows.Add(("ralt", "Above ground", $"{ship.RadarAltitude:N0} m", ship.RadarAltitude < 50 ? "warn" : ""));
        rows.Add(("hdg", "Heading", $"{ship.Heading:000}°", ""));
        if (ship.MasterMode is { } mm) rows.Add(("mode", "Master mode", mm + (ship.Spooled ? "" : " (spooling)"), mm == "Scm" ? "warn" : ""));
        if (ship.Gear is { } gear) rows.Add(("gear", "Landing gear", gear.Replace("Deployment", "").ToLowerInvariant(), ""));
        if (ship.Quantum is { State: not ("Off" or "Idle") } q)
            rows.Add(("qt", "Quantum", q.State + (q.Destination is { } d ? $" → {d}" : "") +
                (q.EtaSeconds is { } eta ? $" · {TimeSpan.FromSeconds(eta):m\\:ss}" : "") +
                (q.State == "Aligning" ? $" · spool {q.SpoolPct:0}%" : ""), "info"));
        var warnings = ship.Annunciators.Where(a => a.Value is Warning.Major or Warning.Minor).ToList();
        rows.Add(("warn", "Warnings", warnings.Count == 0 ? "none" : string.Join(", ", warnings.Select(w => w.Key + (w.Value == Warning.Major ? "!" : ""))),
            warnings.Any(w => w.Value == Warning.Major) ? "bad" : warnings.Count > 0 ? "warn" : "good"));
        var off = ship.Power.Where(p => !p.Value).Select(p => p.Key).ToList();
        if (off.Count > 0) rows.Add(("power", "Powered off", string.Join(", ", off), "warn"));

        // Update in place so the list doesn't flicker.
        var time = DateTime.Now.ToString("HH:mm:ss");
        for (var i = 0; i < rows.Count; i++)
        {
            var (key, name, text, tone) = rows[i];
            var item = i < Telemetry.Count && Telemetry[i].Purpose == key ? Telemetry[i] : null;
            if (item is null)
            {
                item = new LiveValue { Purpose = key };
                if (i < Telemetry.Count) Telemetry[i] = item; else Telemetry.Add(item);
            }
            item.Name = name;
            item.Text = text;
            item.Tone = tone;
            item.Time = time;
        }
        while (Telemetry.Count > rows.Count) Telemetry.RemoveAt(Telemetry.Count - 1);

        if (ship.HullPct is { } h)
            (Status, StatusTone) = h <= 0 ? ("VEHICLE DESTROYED", "bad")
                : h <= 25 ? ($"HULL CRITICAL {h:0}%", "bad")
                : h <= 60 ? ($"Hull damaged {h:0}%", "warn")
                : ("Systems nominal", "good");
    }

    /// <summary>True when telemetry already provides what this OCR region reads.</summary>
    private bool CoveredByTelemetry(string purpose) =>
        HasLive && (purpose.Contains("shield") || purpose.Contains("hull") || purpose.Contains("health") ||
                    purpose.Contains("fuel") || purpose.Contains("speed") || purpose.Contains("quantum"));

    private static readonly Regex Number = new(@"-?\d+(?:[.,]\d+)?", RegexOptions.Compiled);

    private void OnOcr(TelemetryEvent e)
    {
        var purpose = e.Get("purpose");
        if (CoveredByTelemetry(purpose)) return; // telemetry wins over screen reading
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
