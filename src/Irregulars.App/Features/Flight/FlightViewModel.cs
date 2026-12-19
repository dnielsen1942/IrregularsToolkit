using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Services;
using Irregulars.Core.Settings;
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

public sealed record OcrTarget(string Purpose, string Title, bool IsSetUp)
{
    public string Label => IsSetUp ? $"{Title} ✓" : $"Set up {Title.ToLowerInvariant()}";
}

/// <summary>One annunciator lamp.</summary>
public sealed partial class LampItem(string label) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] private string _state = "off";
}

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

    private readonly Irregulars.Core.Settings.SettingsStore _settings;

    /// <summary>Checklists panel shown (saved in settings).</summary>
    [ObservableProperty] private bool _showChecklist;

    partial void OnShowChecklistChanged(bool value)
    {
        if (_settings.Current.FlightShowChecklist == value) return;
        _settings.Current.FlightShowChecklist = value;
        _settings.Update("flight");
    }

    [RelayCommand] private void ToggleChecklist() => ShowChecklist = !ShowChecklist;

    public FlightViewModel(GameState state, ActiveShip ship, DataFiles data, EventBus bus, GameTelemetryClient live, OcrSetup setup,
        Irregulars.Core.Settings.SettingsStore settings)
    {
        _settings = settings;
        _showChecklist = settings.Current.FlightShowChecklist;
        _setup = setup;
        Action onSetup = () => OnUi(RefreshOcrTargets);
        setup.Changed += onSetup;
        OnCleanup(() => setup.Changed -= onSetup);
        RefreshOcrTargets();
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

        UpdateSpeedScale();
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

    private readonly OcrSetup _setup;

    /// <summary>HUD values that screen reading can feed, with whether each has a box yet.</summary>
    public ObservableCollection<OcrTarget> OcrTargets { get; } = new();

    private void RefreshOcrTargets()
    {
        OcrTargets.Clear();
        foreach (var f in OcrFeatures.All.Where(f => f.Page == "Flight"))
            OcrTargets.Add(new OcrTarget(f.Purpose, f.Title, _setup.IsSetUp(f.Purpose)));
    }

    [RelayCommand]
    private Task SetUpOcr(OcrTarget? t) => t is null ? Task.CompletedTask : _setup.SetUpAsync(t.Purpose);

    [ObservableProperty] private bool _hasLive;
    [ObservableProperty] private string _liveSource = "";
    [ObservableProperty] private string _liveTone = "dim";

    // ---- Instrument values (telemetry first, screen reading when telemetry isn't live) ----
    [ObservableProperty] private double? _hullPct;
    [ObservableProperty] private double? _shieldFront;
    [ObservableProperty] private double? _shieldBack;
    [ObservableProperty] private double? _shieldLeft;
    [ObservableProperty] private double? _shieldRight;
    [ObservableProperty] private double? _hydrogenPct;
    [ObservableProperty] private double? _quantumFuelPct;
    [ObservableProperty] private double? _speed;
    [ObservableProperty] private double _speedMax = 250;
    [ObservableProperty] private string? _speedCaption;
    [ObservableProperty] private double? _heading;
    [ObservableProperty] private string? _altitude;
    [ObservableProperty] private string? _radarAltitude;
    [ObservableProperty] private string _radarTone = "";
    [ObservableProperty] private string? _quantumText;
    [ObservableProperty] private double? _quantumSpool;
    [ObservableProperty] private bool _masterCaution;
    [ObservableProperty] private string _cautionState = "off";

    partial void OnMasterCautionChanged(bool value) => CautionState = value ? "bad" : "off";

    /// <summary>Warning lamps, in a fixed order so they don't move about. Dark = nominal.</summary>
    public ObservableCollection<LampItem> Warnings { get; } = new(
        new[] { "Power", "Weapons", "Thrusters", "Shields", "Cooling", "Quantum", "Radar", "Proximity", "Hit", "Missile" }
            .Select(n => new LampItem(n)));

    /// <summary>Master mode, gear, landed, spool.</summary>
    public ObservableCollection<LampItem> Modes { get; } = new(
        new[] { "SCM", "NAV", "Stealth", "Spooled", "Gear down", "Landed", "Quantum" }.Select(n => new LampItem(n)));

    /// <summary>Power to each system: lit = powered.</summary>
    public ObservableCollection<LampItem> PowerLamps { get; } = new();

    /// <summary>Values the game's telemetry provides; these replace OCR regions for the same thing.</summary>
    public ObservableCollection<LiveValue> Telemetry { get; } = new();

    private void ApplyLive(LiveSnapshot snap)
    {
        var ship = snap.IsLive ? snap.Ship : null;
        HasLive = ship is not null;
        (LiveSource, LiveTone) = snap.Status switch
        {
            LiveStatus.Live when ship is null => ("Telemetry live · not at a ship's controls", "dim"),
            LiveStatus.Live => ("Telemetry live", "good"),
            LiveStatus.Unauthorized => ("Telemetry needs the passphrase (Settings › Live telemetry)", "warn"),
            _ => ("Telemetry not connected · screen reading if set up", "dim")
        };
        if (ship is null)
        {
            foreach (var l in Warnings.Concat(Modes)) l.State = "off";
            PowerLamps.Clear();
            MasterCaution = false;
            return;
        }

        HullPct = ship.HullPct;
        double? Face(string name) => ship.ShieldFaces.Where(f => f.Face == name).Select(f => (double?)f.Pct).FirstOrDefault() ?? ship.ShieldPct;
        ShieldFront = Face("Front");
        ShieldBack = Face("Back");
        ShieldLeft = Face("Left");
        ShieldRight = Face("Right");
        HydrogenPct = ship.HydrogenPct;
        QuantumFuelPct = ship.QuantumFuelPct;
        Speed = ship.SpeedMs;
        if (_specSpeed is null && ship.SpeedMs > SpeedMax * 0.95) SpeedMax = Math.Ceiling(ship.SpeedMs * 1.25 / 50) * 50;
        Heading = ship.Heading;
        Altitude = ship.Altitude is { } alt ? $"{alt:N0} m" : null;
        RadarAltitude = !ship.IsLanded && ship.RadarAltitude is > 0 and < 5000 ? $"{ship.RadarAltitude:N0} m" : null;
        RadarTone = ship.RadarAltitude < 50 && !ship.IsLanded ? "warn" : "";

        foreach (var lamp in Warnings)
            lamp.State = ship.Annunciators.TryGetValue(lamp.Label, out var w)
                ? w switch { Warning.Major => "bad", Warning.Minor => "warn", _ => "off" }
                : "off";
        MasterCaution = Warnings.Any(l => l.State == "bad");

        var gearDown = ship.Gear is { } gear && !gear.Contains("Retract", StringComparison.OrdinalIgnoreCase);
        var qt = ship.Quantum is { State: not ("Off" or "Idle") } q ? q : null;
        foreach (var lamp in Modes)
            lamp.State = lamp.Label switch
            {
                "SCM" => ship.MasterMode == "Scm" ? "info" : "off",
                "NAV" => ship.MasterMode == "Nav" ? "info" : "off",
                "Stealth" => ship.MasterMode == "Stealth" ? "info" : "off",
                "Spooled" => ship.Spooled ? "good" : ship.MasterMode is null ? "off" : "warn",
                "Gear down" => gearDown ? (ship.IsLanded ? "on" : "warn") : "off",
                "Landed" => ship.IsLanded ? "good" : "off",
                "Quantum" => qt is null ? "off" : "info",
                _ => "off"
            };
        QuantumText = qt is null ? null
            : qt.State + (qt.Destination is { } d ? $" → {d}" : "") + (qt.EtaSeconds is { } eta ? $"  ·  {TimeSpan.FromSeconds(eta):m\\:ss}" : "");
        QuantumSpool = qt is { State: "Aligning" } ? qt.SpoolPct : null;

        if (PowerLamps.Count != ship.Power.Count || PowerLamps.Select(p => p.Label).Except(ship.Power.Keys).Any())
        {
            PowerLamps.Clear();
            foreach (var k in ship.Power.Keys) PowerLamps.Add(new LampItem(k));
        }
        foreach (var lamp in PowerLamps) lamp.State = ship.Power.GetValueOrDefault(lamp.Label) ? "good" : "off";

        if (ship.HullPct is { } h)
            (Status, StatusTone) = h <= 0 ? ("VEHICLE DESTROYED", "bad")
                : h <= 25 ? ($"HULL CRITICAL {h:0}%", "bad")
                : h <= 60 ? ($"Hull damaged {h:0}%", "warn")
                : MasterCaution ? ("Master caution", "bad")
                : ("Systems nominal", "good");
    }

    private double? _specSpeed;

    /// <summary>Scale the speed dial from the ship's spec (SCM or max speed) when the wiki has it.</summary>
    private void UpdateSpeedScale()
    {
        _specSpeed = null;
        if (_ship.Spec is not { } spec) return;
        foreach (var key in new[] { "max", "scm" })
            foreach (var kv in spec.Specs.Where(s => s.Key.Contains("speed", StringComparison.OrdinalIgnoreCase) && s.Key.Contains(key, StringComparison.OrdinalIgnoreCase)))
                if (double.TryParse(kv.Value.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v is > 50 and < 3000)
                {
                    _specSpeed = v;
                    SpeedMax = Math.Ceiling(v / 50) * 50;
                    SpeedCaption = $"max {v:N0}";
                    return;
                }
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

        // Feed the same instruments telemetry would.
        if (!m.Success || !double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v)) return;
        if (purpose.Contains("hull")) HullPct = Math.Clamp(v, 0, 100);
        else if (purpose.Contains("shield")) ShieldFront = ShieldBack = ShieldLeft = ShieldRight = Math.Clamp(v, 0, 100);
        else if (purpose.Contains("quantum")) QuantumFuelPct = Math.Clamp(v, 0, 100);
        else if (purpose.Contains("fuel")) HydrogenPct = Math.Clamp(v, 0, 100);
        else if (purpose.Contains("speed")) Speed = v;
    }
}
