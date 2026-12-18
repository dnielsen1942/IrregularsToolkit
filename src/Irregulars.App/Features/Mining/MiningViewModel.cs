using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Events;
using Irregulars.Core.External;
using Irregulars.Core.Mining;
using Irregulars.Core.State;
using Irregulars.Core.Trading;

namespace Irregulars.App.Features.Mining;

public sealed record MatchRow(string Label, string Kind, string Method, string Detail, string Tone);
public sealed record OreRow(string Name, double Percent, string Tier, string Price, string Note, string Tone);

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

    public MiningViewModel(SignatureClassifier classifier, MiningData data, PriceBook prices, OcrScheduler ocr,
        TerminalDirectory terminals, GameState state, EventBus bus)
    {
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
    public ObservableCollection<string> Refineries { get; } = new();

    [RelayCommand]
    private void Classify()
    {
        var n = ScanParser.ExtractSignal(SignalInput);
        if (n is null) n = int.TryParse(SignalInput.Replace(",", "").Trim(), out var v) ? v : null;
        ShowSignal(n);
    }

    [RelayCommand] private Task ReadScan() => _ocr.TriggerAsync(ScanPurpose);
    [RelayCommand] private Task ReadSignal() => _ocr.TriggerAsync(SignalPurpose);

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
        Mass = scan.Mass is { } m ? $"{m:N0}" : null;
        Resistance = scan.Resistance is { } r ? $"{r:0}%" : null;
        ResistanceTone = scan.Resistance switch { >= 60 => "bad", >= 35 => "warn", not null => "good", _ => "" };
        Instability = scan.Instability is { } i ? $"{i:0.##}" : null;
        InstabilityTone = scan.Instability switch { >= 70 => "bad", >= 40 => "warn", not null => "good", _ => "" };

        Ores.Clear();
        var highlight = _data.Current.HighlightPercent;
        var best = 0.0;
        var hasVolatile = false;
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
}
