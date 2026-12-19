using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Events;
using Irregulars.Core.External;
using System.Globalization;
using Irregulars.Core.Mining;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Trading;

namespace Irregulars.App.Features.Mining;

public sealed record MatchRow(string Label, string Kind, string Method, string Detail, string Tone);
public sealed record OreRow(string Name, double Percent, string Tier, string Price, string Note, string Tone);

/// <summary>One slice of the composition bar.</summary>
public sealed record CompositionSegment(string Name, double Percent, string Tone);

public sealed partial class MiningViewModel : FeatureViewModel
{
    public const string ScanPurpose = "mining.scan";
    public const string SignalPurpose = "mining.signal";

    private readonly SignatureClassifier _classifier;
    private readonly MiningData _data;
    private readonly PriceBook _prices;
    private readonly OcrScheduler _ocr;
    private readonly TerminalDirectory _terminals;
    private readonly GameState _state;
    private readonly DispatcherTimer _timer;
    private DateTimeOffset? _volatileStart;
    private readonly MiningEquipmentCatalog _catalog;

    public MiningViewModel(SignatureClassifier classifier, MiningData data, PriceBook prices, OcrScheduler ocr,
        TerminalDirectory terminals, GameState state, EventBus bus, MiningEquipmentCatalog catalog, SettingsStore settings,
        Irregulars.Core.Telemetry.Live.GameTelemetryClient live)
    {
        _catalog = catalog;
        Loadout = new MiningLoadoutViewModel(catalog, settings);

        // In a mining seat, read the fitted lasers from live telemetry (checked about once a second).
        var lastLive = DateTimeOffset.MinValue;
        Action<Irregulars.Core.Telemetry.Live.LiveSnapshot> onLive = snap =>
        {
            var now = DateTimeOffset.Now;
            if (now - lastLive < TimeSpan.FromSeconds(1)) return;
            lastLive = now;
            OnUi(() => Loadout.OnLive(snap));
        };
        live.Updated += onLive;
        OnCleanup(() => live.Updated -= onLive);
        Loadout.Changed += Recalculate;
        Action onCatalog = () => OnUi(Loadout.OnCatalogUpdated);
        catalog.Updated += onCatalog;
        OnCleanup(() => { catalog.Updated -= onCatalog; Loadout.Changed -= Recalculate; });
        if (!catalog.Loaded && catalog.Error is null) _ = catalog.LoadAsync();

        _classifier = classifier;
        _data = data;
        _prices = prices;
        _ocr = ocr;
        _terminals = terminals;
        _state = state;

        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose") is ScanPurpose or SignalPurpose, OnOcr);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickTimer(), Ui);
        OnCleanup(_timer.Stop);

        var refreshRefineries = Debounced(LoadRefineries);
        terminals.Updated += refreshRefineries;
        OnCleanup(() => terminals.Updated -= refreshRefineries);
        LoadRefineries();
        Recalculate();
    }

    [ObservableProperty] private string _signalInput = "";
    [ObservableProperty] private string? _signalResult;
    [ObservableProperty] private string? _rockType;
    [ObservableProperty] private string? _mass;
    [ObservableProperty] private string? _resistance;
    [ObservableProperty] private string _resistanceTone = "";
    [ObservableProperty] private string? _instability;
    [ObservableProperty] private string _instabilityTone = "";
    [ObservableProperty] private string? _verdict;
    [ObservableProperty] private string _verdictTone = "";
    [ObservableProperty] private string? _rawText;
    [ObservableProperty] private int _scansThisSession;
    [ObservableProperty] private string _volatileTime = "";
    [ObservableProperty] private bool _volatileRunning;
    [ObservableProperty] private string _volatileTone = "";

    public ObservableCollection<MatchRow> Matches { get; } = new();
    public ObservableCollection<OreRow> Ores { get; } = new();
    public ObservableCollection<CompositionSegment> Composition { get; } = new();
    [ObservableProperty] private double? _resistanceValue;
    [ObservableProperty] private double? _instabilityValue;
    public ObservableCollection<string> Refineries { get; } = new();

    [RelayCommand]
    private void Classify()
    {
        var n = ScanParser.ExtractSignal(SignalInput);
        if (n is null) n = int.TryParse(SignalInput.Replace(",", "").Trim(), out var v) ? v : null;
        ShowSignal(n);
    }

    [RelayCommand] private Task ReadScan() => _ocr.TriggerAsync(ScanPurpose, offerSetup: true);
    [RelayCommand] private Task ReadSignal() => _ocr.TriggerAsync(SignalPurpose, offerSetup: true);

    [RelayCommand]
    private void ToggleVolatile()
    {
        if (VolatileRunning)
        {
            VolatileRunning = false;
            _volatileStart = null;
            _timer.Stop();
            VolatileTime = "";
            return;
        }
        _volatileStart = DateTimeOffset.Now;
        VolatileRunning = true;
        _timer.Start();
        TickTimer();
    }

    private void TickTimer()
    {
        if (_volatileStart is null) return;
        var left = TimeSpan.FromMinutes(_data.Current.VolatileTimerMinutes) - (DateTimeOffset.Now - _volatileStart.Value);
        VolatileTime = left <= TimeSpan.Zero ? "UNSTABLE: sell or jettison" : left.ToString(@"mm\:ss");
        VolatileTone = left.TotalMinutes <= 2 ? "bad" : left.TotalMinutes <= 5 ? "warn" : "good";
    }

    private void OnOcr(Irregulars.Core.Events.TelemetryEvent e)
    {
        var text = e.Get("text");
        RawText = text;
        if (e.Get("purpose") == SignalPurpose)
        {
            ShowSignal(ScanParser.ExtractSignal(text));
            return;
        }

        var scan = ScanParser.Parse(text, _data.Current.Ores.Select(o => o.Name), _data.Current.RockTypes);
        if (!scan.HasAnything) return;
        ScansThisSession++;
        if (scan.Signal is not null) ShowSignal(scan.Signal);
        ShowScan(scan);
    }

    private void ShowSignal(int? signal)
    {
        Matches.Clear();
        if (signal is null)
        {
            SignalResult = "No signal number found.";
            return;
        }
        SignalInput = signal.Value.ToString("N0");
        var matches = _classifier.Classify(signal.Value);
        SignalResult = matches.Count switch
        {
            0 => $"{signal:N0}: no known signature matches. It may be a ship, a new rock type, or an OCR misread.",
            1 => $"{signal:N0} = {matches[0].Label}",
            _ => $"{signal:N0}: {matches.Count} possible matches, most likely first"
        };
        foreach (var m in matches)
            Matches.Add(new MatchRow(m.Label, m.Entry.Kind, m.Entry.Method,
                m.Error == 0 ? m.Entry.Notes ?? "" : $"off by {m.Error} · {m.Entry.Notes}",
                m.Error == 0 ? "good" : ""));
    }

    private void ShowScan(RockScan scan)
    {
        RockType = scan.RockType;
        // Feed the break calculator; a field the scan didn't read keeps what was there.
        if (scan.Mass is { } sm) CalcMass = sm.ToString("0", CultureInfo.InvariantCulture);
        if (scan.Resistance is { } sr) CalcResistance = sr.ToString("0.#", CultureInfo.InvariantCulture);
        if (scan.Instability is { } si) CalcInstability = si.ToString("0.##", CultureInfo.InvariantCulture);
        Mass = scan.Mass is { } m ? $"{m:N0}" : null;
        Resistance = scan.Resistance is { } r ? $"{r:0}%" : null;
        ResistanceValue = scan.Resistance;
        InstabilityValue = scan.Instability;
        ResistanceTone = scan.Resistance switch { >= 60 => "bad", >= 35 => "warn", not null => "good", _ => "" };
        Instability = scan.Instability is { } i ? $"{i:0.##}" : null;
        InstabilityTone = scan.Instability switch { >= 70 => "bad", >= 40 => "warn", not null => "good", _ => "" };

        Ores.Clear();
        var highlight = _data.Current.HighlightPercent;
        var best = 0.0;
        var hasVolatile = false;
        Composition.Clear();
        var slot = 0;
        foreach (var share in scan.Composition.OrderByDescending(c => c.Percent))
        {
            var inert = share.Name.Contains("inert", StringComparison.OrdinalIgnoreCase) || _data.Ore(share.Name)?.Tier == "-";
            Composition.Add(new CompositionSegment(share.Name, share.Percent,
                inert ? "dim" : Irregulars.App.Controls.StackedBar.Palette[slot++ % Irregulars.App.Controls.StackedBar.Palette.Length]));
        }
        foreach (var share in scan.Composition.OrderByDescending(c => c.Percent))
        {
            var info = _data.Ore(share.Name);
            var commodity = info?.RefinedCommodity ?? info?.RawCommodity ?? share.Name;
            var sell = _prices.BestSells(commodity).FirstOrDefault();
            var tier = info?.Tier ?? "?";
            var good = tier is "S" or "A" && share.Percent >= highlight;
            hasVolatile |= info?.Volatile == true;
            if (sell is not null) best = Math.Max(best, sell.Sell * share.Percent / 100);
            Ores.Add(new OreRow(share.Name, share.Percent, tier,
                sell is null ? "—" : $"{sell.Sell:N0}",
                sell is null ? "" : $"best: {sell.TerminalName}" + (info?.Volatile == true ? " · VOLATILE" : ""),
                good ? "good" : tier == "-" ? "dim" : ""));
        }

        var top = scan.Composition.Where(c => _data.Ore(c.Name)?.Tier is "S" or "A").Sum(c => c.Percent);
        (Verdict, VerdictTone) = scan.Composition.Count == 0
            ? ("Composition not read. Check the OCR box covers the ore list.", "")
            : top >= highlight
                ? ($"Worth it: {top:0.#}% high-value ore" + (hasVolatile ? ". Volatile cargo: start the timer once it's aboard." : ""), "good")
                : top > 0
                    ? ($"Marginal: {top:0.#}% high-value ore", "warn")
                    : ("Low value: no tier S/A ore", "bad");
    }

    private void LoadRefineries()
    {
        Refineries.Clear();
        var system = _terminals.Resolve(_state.LocationDisplay)?.StarSystem;
        var list = _terminals.All
            .Where(t => t.IsRefinery == 1 && (system is null || t.StarSystem == system))
            .Select(t => $"{t.Label}  ({t.StarSystem})")
            .Distinct()
            .OrderBy(s => s)
            .Take(20);
        foreach (var r in list) Refineries.Add(r);
    }

    // ---------------- Break calculator ----------------
    public MiningLoadoutViewModel Loadout { get; }

    [ObservableProperty] private string _calcMass = "";
    [ObservableProperty] private string _calcResistance = "";
    [ObservableProperty] private string _calcInstability = "";
    [ObservableProperty] private string _breakVerdict = "Enter the rock's mass and resistance, or read a scan.";
    [ObservableProperty] private string _breakTone = "dim";
    [ObservableProperty] private string _requiredPower = "";
    [ObservableProperty] private string _availablePower = "";
    [ObservableProperty] private string _utilization = "";
    [ObservableProperty] private double _utilizationBar;
    /// <summary>Load for the gauge: empty until there's a rock to work out.</summary>
    public double? UtilizationGauge => string.IsNullOrEmpty(Utilization) ? null : UtilizationBar;
    partial void OnUtilizationChanged(string value) => OnPropertyChanged(nameof(UtilizationGauge));
    partial void OnUtilizationBarChanged(double value) => OnPropertyChanged(nameof(UtilizationGauge));
    [ObservableProperty] private string _utilizationTone = "";
    [ObservableProperty] private string _effectiveResistance = "";
    [ObservableProperty] private string _maxMass = "";
    [ObservableProperty] private string _lasersNeeded = "";
    [ObservableProperty] private string _estInstability = "";
    [ObservableProperty] private string _breakAdvice = "";

    partial void OnCalcMassChanged(string value) => Recalculate();
    partial void OnCalcResistanceChanged(string value) => Recalculate();
    partial void OnCalcInstabilityChanged(string value) => Recalculate();

    [RelayCommand]
    private void ClearRock()
    {
        CalcMass = "";
        CalcResistance = "";
        CalcInstability = "";
    }

    private static double? Num(string s) =>
        double.TryParse(s.Replace(",", "").Replace("%", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private void Recalculate()
    {
        if (Loadout is null) return; // property-change callbacks can fire during construction
        var lasers = Loadout.ResolvedFiring();
        var power = lasers.Sum(l => l.MaxPower);
        AvailablePower = power > 0 ? $"{power:N0} MW" : "—";

        if (Num(CalcMass) is not { } mass || mass <= 0 || Num(CalcResistance) is not { } res)
        {
            (BreakVerdict, BreakTone) = ("Enter the rock's mass and resistance, or read a scan.", "dim");
            RequiredPower = Utilization = EffectiveResistance = MaxMass = LasersNeeded = EstInstability = BreakAdvice = "";
            UtilizationBar = 0;
            UtilizationTone = "";
            return;
        }
        if (lasers.Count == 0 || power <= 0)
        {
            (BreakVerdict, BreakTone) = ("No firing laser in this loadout. Pick a laser head on the Loadout tab.", "warn");
            RequiredPower = Utilization = EffectiveResistance = MaxMass = LasersNeeded = EstInstability = BreakAdvice = "";
            UtilizationBar = 0;
            return;
        }

        var c = _catalog.Settings.MassCoefficient;
        var r = BreakCalculator.Calculate(lasers, Loadout.ActiveGadget, new RockInput(mass, res, Num(CalcInstability)), c,
            _catalog.Gadgets, Loadout.ResolvedFiring(engageAllActives: true));

        RequiredPower = r.Impossible ? "∞" : $"{r.RequiredPower:N0} MW";
        EffectiveResistance = $"{r.EffectiveResistancePct:0.#}%" +
                              (Math.Abs(r.ResistanceMultiplier - 1) > 0.001 ? $" (×{r.ResistanceMultiplier:0.###})" : "");
        MaxMass = $"{r.MaxBreakableMass:N0}";
        Utilization = r.Impossible ? "—" : $"{r.Utilization * 100:0}%";
        UtilizationBar = r.Impossible ? 100 : Math.Min(100, r.Utilization * 100);
        UtilizationTone = r.Utilization <= 0.8 ? "good" : r.Utilization <= 1 ? "warn" : "bad";
        EstInstability = r.EstimatedInstability is { } ei ? $"{ei:0.##}" : "";
        LasersNeeded = lasers.Count <= 1 ? "" : r.LasersNeeded is { } n ? $"{n} of {lasers.Count}" : $"more than {lasers.Count}";

        if (r.Breakable)
        {
            BreakVerdict = r.Utilization <= 0.8 ? "Breakable" : "Breakable, but close to your limit";
            BreakTone = r.Utilization <= 0.8 ? "good" : "warn";
            BreakAdvice = lasers.Count > 1 && r.LasersNeeded is { } k && k < lasers.Count
                ? $"{k} laser(s) are enough; the others can stay off the rock."
                : r.Utilization > 0.8 ? "Expect a narrow green zone; ease off near the end of the charge." : "";
        }
        else
        {
            BreakVerdict = r.Impossible ? "Can't break: resistance reaches 100% with this setup" : "Too much for this loadout";
            BreakTone = "bad";
            var tips = new List<string>();
            if (r.WouldBreakWithActives) tips.Add("It breaks if you use your active module(s).");
            if (r.GadgetsThatWouldBreak.Count > 0)
                tips.Add("It breaks with a gadget: " + string.Join(", ", r.GadgetsThatWouldBreak.Take(4)) + ".");
            if (tips.Count == 0) tips.Add("Bring another ship's lasers onto it, or find a smaller or less resistant rock.");
            BreakAdvice = string.Join(" ", tips);
        }
    }
}
