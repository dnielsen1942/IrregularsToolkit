using Irregulars.Core.Events;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Mayday;

/// <summary>A tripped rule, offered to the player. Never sent without their OK.</summary>
public sealed record MaydayPrompt(MaydayRule Rule, string Reason, MaydayReport Report);

/// <summary>
/// Watches live telemetry and Game.log against the MAYDAY rules and raises <see cref="PromptRequested"/>
/// when one trips. It has no way to send anything: the UI shows the prompt and only the player's
/// Send click posts a MAYDAY.
/// </summary>
public sealed class MaydayMonitor : IDisposable
{
    private readonly GameState _state;
    private readonly GameTelemetryClient _live;
    private readonly SettingsStore _settings;
    private readonly IDisposable _sub;
    private readonly Dictionary<string, DateTimeOffset> _since = new();   // rule id -> condition started
    private readonly HashSet<string> _latched = new();                    // fired; waits for the condition to clear
    private readonly object _gate = new();
    private DateTimeOffset _quietUntil;

    public MaydayMonitor(EventBus bus, GameState state, GameTelemetryClient live, SettingsStore settings)
    {
        _state = state;
        _live = live;
        _settings = settings;
        _live.Updated += Evaluate;
        _sub = bus.Subscribe(OnEvent, e => !e.IsReplay &&
            e.Type is EventTypes.PlayerDowned or EventTypes.VehicleDamaged or EventTypes.PlayerRespawned or EventTypes.MaydaySent);
    }

    /// <summary>Raised on a background thread.</summary>
    public event Action<MaydayPrompt>? PromptRequested;

    public DateTimeOffset? LastSent { get; private set; }

    public TimeSpan CooldownLeft =>
        LastSent is { } t && t.AddMinutes(_settings.Current.Mayday.CooldownMinutes) > DateTimeOffset.Now
            ? t.AddMinutes(_settings.Current.Mayday.CooldownMinutes) - DateTimeOffset.Now
            : TimeSpan.Zero;

    /// <summary>The player dismissed a prompt: stay quiet for the snooze time.</summary>
    public void Snooze() => _quietUntil = DateTimeOffset.Now.AddMinutes(Math.Max(0, _settings.Current.Mayday.SnoozeMinutes));

    public void MarkSent()
    {
        LastSent = DateTimeOffset.Now;
        _quietUntil = LastSent.Value.AddMinutes(_settings.Current.Mayday.CooldownMinutes);
    }

    private void OnEvent(TelemetryEvent e)
    {
        switch (e.Type)
        {
            case EventTypes.PlayerDowned:
                Fire(MaydayMetric.PlayerDowned, "You were downed");
                break;

            case EventTypes.VehicleDamaged:
                // Game.log: your own ship going from intact to disabled (soft death) or destroyed.
                var mine = _state.Vehicle is { } v && Names.StripEntityId(e.Get("vehicle")) == v.BaseClass;
                if (mine && int.TryParse(e.Get("to"), out var lvl) && lvl >= 1)
                    Fire(MaydayMetric.ShipDisabled, lvl >= 2 ? "Ship destroyed" : "Ship disabled");
                break;

            case EventTypes.PlayerRespawned:
                lock (_gate) { _latched.Clear(); _since.Clear(); }
                break;

            case EventTypes.MaydaySent:
                MarkSent();
                break;
        }
    }

    private void Fire(MaydayMetric metric, string reason)
    {
        var rule = _settings.Current.Mayday.Rules.FirstOrDefault(r => r.Enabled && r.Metric == metric);
        if (rule is null || !CanPrompt()) return;
        Raise(rule, reason);
    }

    private void Evaluate(LiveSnapshot snap)
    {
        if (!_settings.Current.Mayday.AutoPrompt || !snap.IsLive) return;
        if (snap.Game is { State: not "InGame" }) return;

        var now = DateTimeOffset.Now;
        foreach (var rule in _settings.Current.Mayday.Rules)
        {
            if (!rule.Enabled || MaydayRule.IsEvent(rule.Metric)) continue;

            var value = Read(rule.Metric, snap);
            var tripped = value is { } v && (MaydayRule.IsAbove(rule.Metric) ? v >= rule.Threshold : v <= rule.Threshold);

            lock (_gate)
            {
                if (!tripped)
                {
                    _since.Remove(rule.Id);
                    // Re-arm only once comfortably clear of the threshold (or the value went away).
                    if (value is null || (MaydayRule.IsAbove(rule.Metric) ? value < rule.Threshold : value > rule.Threshold + 5))
                        _latched.Remove(rule.Id);
                    continue;
                }
                if (_latched.Contains(rule.Id)) continue;
                if (!_since.TryGetValue(rule.Id, out var start)) { _since[rule.Id] = now; continue; }
                if ((now - start).TotalSeconds < rule.SustainSeconds) continue;
            }

            if (!CanPrompt()) continue;
            Raise(rule, Describe(rule, value!.Value));
            return; // one prompt at a time
        }
    }

    /// <summary>Current value for a metric, or null when it doesn't apply right now.</summary>
    public static double? Read(MaydayMetric m, LiveSnapshot s) => m switch
    {
        MaydayMetric.PlayerHealth => s.Player?.HealthPct,
        MaydayMetric.Oxygen => s.Player?.OxygenPct,
        MaydayMetric.CrimeStat => s.Player?.CrimeStat,
        MaydayMetric.ShipHull => s.Ship?.HullPct,
        MaydayMetric.ShieldsAverage => s.Ship?.ShieldPct,
        MaydayMetric.ShieldFaceLowest => s.Ship is { ShieldFaces.Count: > 0 } sh ? sh.ShieldFaces.Min(f => f.Pct) : s.Ship?.ShieldPct,
        MaydayMetric.HydrogenFuel => s.Ship is { IsLanded: false } ? s.Ship.HydrogenPct : null,
        MaydayMetric.QuantumFuel => s.Ship is { IsLanded: false } ? s.Ship.QuantumFuelPct : null,
        _ => null
    };

    public static string Label(MaydayMetric m) => m switch
    {
        MaydayMetric.PlayerHealth => "Your health",
        MaydayMetric.PlayerDowned => "You are downed",
        MaydayMetric.Oxygen => "Oxygen",
        MaydayMetric.ShipHull => "Ship hull",
        MaydayMetric.ShieldsAverage => "Shields (average)",
        MaydayMetric.ShieldFaceLowest => "Shields (weakest face)",
        MaydayMetric.HydrogenFuel => "Hydrogen fuel (in flight)",
        MaydayMetric.QuantumFuel => "Quantum fuel (in flight)",
        MaydayMetric.ShipDisabled => "Ship disabled or destroyed",
        MaydayMetric.CrimeStat => "CrimeStat",
        _ => m.ToString()
    };

    private static string Describe(MaydayRule r, double v) => r.Metric == MaydayMetric.CrimeStat
        ? $"CrimeStat {v:0}"
        : $"{Label(r.Metric)} {v:0}%";

    private bool CanPrompt() =>
        _settings.Current.Mayday.AutoPrompt && DateTimeOffset.Now >= _quietUntil && CooldownLeft == TimeSpan.Zero;

    private void Raise(MaydayRule rule, string reason)
    {
        lock (_gate)
        {
            _latched.Add(rule.Id);
            _since.Remove(rule.Id);
        }
        _quietUntil = DateTimeOffset.Now.AddSeconds(30); // the prompt itself decides what happens next
        PromptRequested?.Invoke(new MaydayPrompt(rule, reason, MaydayReport.Build(_state, _live.Current, rule.BeaconType, reason)));
    }

    public void Dispose()
    {
        _live.Updated -= Evaluate;
        _sub.Dispose();
    }
}
