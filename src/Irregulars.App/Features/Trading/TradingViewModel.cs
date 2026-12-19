using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Controls;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Cargo;
using Irregulars.Core.Events;
using Irregulars.Core.External;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Trading;

namespace Irregulars.App.Features.Trading;

public sealed record PlanStep(int Number, string Text, string Detail, Brush Color);

/// <summary>A step of the route being flown.</summary>
public sealed record RunStepRow(int Number, string Title, string Detail, bool Done, bool IsCurrent, string DoneNote, Brush Color, TradeRunStep Step);

public sealed partial class CapturedPrice : ObservableObject
{
    public required string Commodity { get; init; }
    [ObservableProperty] private double _price;
    [ObservableProperty] private bool _keep = true;
    public string Line { get; init; } = "";
}

public sealed partial class TradingViewModel : FeatureViewModel
{
    public const string TerminalPurpose = "trading.terminal";
    private const string AnySystem = "Any system";

    private readonly PriceBook _prices;
    private readonly ShipCatalog _ships;
    private readonly ActiveShip _active;
    private readonly TerminalDirectory _terminals;
    private readonly CargoGridLibrary _grids;
    private readonly GameState _state;
    private readonly SettingsStore _settings;
    private readonly OcrScheduler _ocr;
    private readonly TradeRunStore _run;
    private List<TradeOption> _legsShown = new();
    private bool _loading;

    public TradingViewModel(PriceBook prices, ShipCatalog ships, ActiveShip active, TerminalDirectory terminals,
        CargoGridLibrary grids, GameState state, SettingsStore settings, OcrScheduler ocr, EventBus bus, TradeRunStore run)
    {
        _prices = prices;
        _ships = ships;
        _active = active;
        _terminals = terminals;
        _grids = grids;
        _state = state;
        _settings = settings;
        _ocr = ocr;
        _run = run;
        Action onRun = () => OnUi(ShowRun);
        run.Changed += onRun;
        OnCleanup(() => run.Changed -= onRun);

        var search = Debounced(Search, 300);
        Action onPrices = () => OnUi(() => { LoadSystems(); UpdateStatus(); search(); });
        Action onShips = () => OnUi(LoadShips);
        prices.Updated += onPrices;
        ships.Updated += onShips;
        OnCleanup(() =>
        {
            prices.Updated -= onPrices;
            ships.Updated -= onShips;
        });
        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose") == TerminalPurpose, e => ParseCapture(e.Get("text")));

        LoadShips();
        LoadSystems();
        UpdateStatus();
        Search();
        ShowRun();
    }

    public ObservableCollection<UexVehicle> Ships { get; } = new();
    public ObservableCollection<string> Systems { get; } = new();
    public ObservableCollection<TradeOption> Results { get; } = new();
    public ObservableCollection<PlanStep> Plan { get; } = new();
    public ObservableCollection<RunStepRow> RunSteps { get; } = new();
    [ObservableProperty] private bool _hasRun;
    [ObservableProperty] private double _runProgress;
    [ObservableProperty] private string _runText = "";
    [ObservableProperty] private string? _runCurrent;
    [ObservableProperty] private PackResult? _runLoadPlan;

    // ---------- Flying a route ----------

    [RelayCommand]
    private void StartRun()
    {
        if (_legsShown.Count == 0) return;
        var run = new TradeRun { ExpectedProfit = _legsShown.Sum(l => l.Profit) };
        var n = 0;
        foreach (var leg in _legsShown)
        {
            n++;
            run.Steps.Add(new TradeRunStep { Leg = n, Side = "Buy", Terminal = leg.BuyAt.TerminalName, Commodity = leg.Commodity, Scu = leg.Scu, Price = leg.BuyAt.Buy, BoxLimit = leg.BoxLimit });
            run.Steps.Add(new TradeRunStep { Leg = n, Side = "Sell", Terminal = leg.SellAt.TerminalName, Commodity = leg.Commodity, Scu = leg.Scu, Price = leg.SellAt.Sell, BoxLimit = leg.BoxLimit });
        }
        _run.Start(run);
    }

    [RelayCommand] private void CompleteStep(RunStepRow? row) { if (row is not null) _run.Complete(row.Step); }
    [RelayCommand] private void UndoStep() => _run.UndoLast();
    [RelayCommand] private void EndRun() => _run.End();

    private void ShowRun()
    {
        RunSteps.Clear();
        var run = _run.Current;
        HasRun = run is not null;
        if (run is null)
        {
            RunLoadPlan = null;
            RunCurrent = null;
            return;
        }
        var current = run.Current;
        var n = 0;
        foreach (var s in run.Steps)
        {
            n++;
            var title = $"{(s.Side == "Buy" ? "Buy" : "Sell")} {s.Scu} SCU {s.Commodity}";
            var detail = $"at {s.Terminal} · {s.Price:N2}/SCU = {s.Total:N0} aUEC" + (s.Side == "Buy" ? $" · boxes ≤ {s.BoxLimit} SCU" : "");
            var note = s.Done ? $"done {s.DoneAt:HH:mm}" + (s.DoneBy == "Game.log" ? " (seen in game)" : "") : "";
            RunSteps.Add(new RunStepRow(n, title, detail, s.Done, ReferenceEquals(s, current), note, CargoGridView.StopBrush(s.Leg), s));
        }
        RunProgress = run.Steps.Count == 0 ? 0 : 100.0 * run.DoneCount / run.Steps.Count;
        RunText = run.Finished ? $"Route finished · expected profit {run.ExpectedProfit:N0} aUEC" : $"{run.DoneCount} of {run.Steps.Count} steps";
        RunCurrent = current is null ? null : $"Next: fly to {current.Terminal} and {current.Side.ToLowerInvariant()} {current.Scu} SCU {current.Commodity}";

        // Loading plan for the cargo of the leg in progress.
        var leg = current is null ? null : run.Steps.First(s => s.Leg == current.Leg && s.Side == "Buy");
        if (leg is null) { RunLoadPlan = null; return; }
        var sell = run.Steps.FirstOrDefault(s => s.Leg == leg.Leg && s.Side == "Sell");
        var ship = _grids.For(SelectedShip?.Label, Math.Max(Capacity, leg.Scu), SelectedShip?.MaxContainer ?? 32);
        RunLoadPlan = CargoPacker.Pack(ship, new[] { new PackItem(leg.Commodity, leg.Scu, leg.BoxLimit, 1, sell?.Terminal ?? "") });
    }
    public ObservableCollection<CapturedPrice> Captured { get; } = new();
    public IReadOnlyList<string> Sides { get; } = new[] { "Buy", "Sell" };

    [ObservableProperty] private UexVehicle? _selectedShip;
    [ObservableProperty] private int _capacity = 32;
    [ObservableProperty] private double _budget = 100_000;
    [ObservableProperty] private string _starSystem = AnySystem;
    [ObservableProperty] private bool _includeIllegal;
    [ObservableProperty] private double _minProfit = 2_000;
    [ObservableProperty] private int _legs = 1;
    [ObservableProperty] private TradeOption? _selected;
    [ObservableProperty] private string _dataStatus = "Loading prices…";
    [ObservableProperty] private string _dataTone = "dim";
    [ObservableProperty] private string? _planSummary;
    [ObservableProperty] private PackResult? _loadPlan;
    [ObservableProperty] private string _captureSide = "Sell";
    [ObservableProperty] private string _captureTerminal = "";
    [ObservableProperty] private string? _captureNote;

    partial void OnSelectedShipChanged(UexVehicle? value)
    {
        if (_loading || value is null) return;
        Capacity = (int)(value.Scu ?? 0);
        _settings.Current.SelectedShip = value.Label;
        _settings.Update("trading");
    }

    partial void OnSelectedChanged(TradeOption? value) => BuildPlan(value is null ? new List<TradeOption>() : new List<TradeOption> { value });

    private void LoadShips()
    {
        _loading = true;
        Ships.Clear();
        foreach (var v in _ships.Vehicles.Where(v => v.Scu > 0)) Ships.Add(v);
        var pick = _active.ForPlanning;
        SelectedShip = pick is null ? null : Ships.FirstOrDefault(s => s.Id == pick.Id);
        if (SelectedShip is not null) Capacity = (int)(SelectedShip.Scu ?? Capacity);
        _loading = false;
    }

    private void LoadSystems()
    {
        var keep = StarSystem;
        Systems.Clear();
        Systems.Add(AnySystem);
        foreach (var s in _terminals.All.Select(t => t.StarSystem).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s))
            Systems.Add(s!);
        StarSystem = Systems.Contains(keep) ? keep : AnySystem;
    }

    private void UpdateStatus()
    {
        if (_prices.Rows.Count == 0)
        {
            DataStatus = "No price data yet. Needs an internet connection to UEX the first time.";
            DataTone = "warn";
            return;
        }
        var age = _prices.FetchedAt is { } t ? DateTimeOffset.Now - t : TimeSpan.Zero;
        DataStatus = $"{_prices.Rows.Count:N0} prices from UEX, fetched {age.TotalMinutes:0} min ago" + (_prices.Stale ? " (offline: cached copy)" : "");
        DataTone = _prices.Stale ? "warn" : "dim";
    }

    private TradeQuery Query() => new()
    {
        CapacityScu = Math.Max(1, Capacity),
        Budget = Budget,
        StarSystem = StarSystem == AnySystem ? null : StarSystem,
        Start = _terminals.Resolve(_state.LocationCode is null ? null : _state.LocationDisplay),
        ShipMaxContainer = SelectedShip?.MaxContainer ?? 32,
        IncludeIllegal = IncludeIllegal,
        MinProfit = MinProfit
    };

    [RelayCommand]
    private void Search()
    {
        Results.Clear();
        foreach (var r in TradeFinder.Find(_prices.Rows, Query(), _prices.IsIllegal)) Results.Add(r);
        Selected = Results.FirstOrDefault();
    }

    [RelayCommand]
    private void BuildLoop()
    {
        var chain = TradeFinder.Chain(_prices.Rows, Query(), Math.Clamp(Legs, 1, 6), _prices.IsIllegal);
        BuildPlan(chain);
    }

    [RelayCommand]
    private async Task RefreshPrices()
    {
        DataStatus = "Refreshing…";
        await _prices.RefreshAsync(force: true);
    }

    private void BuildPlan(List<TradeOption> legs)
    {
        _legsShown = legs;
        Plan.Clear();
        LoadPlan = null;
        if (legs.Count == 0)
        {
            PlanSummary = null;
            return;
        }

        var n = 0;
        var start = _state.LocationCode is null ? null : _state.LocationDisplay;
        if (start is not null)
            Plan.Add(new PlanStep(0, $"Start at {start}", "", CargoGridView.StopBrush(0)));
        foreach (var leg in legs)
        {
            n++;
            Plan.Add(new PlanStep(n, $"Fly to {leg.BuyAt.TerminalName}",
                $"Buy {leg.Scu} SCU {leg.Commodity} @ {leg.BuyAt.Buy:N2} = {leg.Investment:N0} aUEC · boxes ≤ {leg.BoxLimit} SCU" +
                (leg.BuyAt.BuyStock is > 0 ? $" · stock {leg.BuyAt.BuyStock:N0}" : ""), CargoGridView.StopBrush(n)));
            Plan.Add(new PlanStep(n, $"Fly to {leg.SellAt.TerminalName}",
                $"Sell {leg.Scu} SCU @ {leg.SellAt.Sell:N2} = {leg.Scu * leg.SellAt.Sell:N0} aUEC · profit {leg.Profit:N0}" +
                (leg.SellAt.SellDemand is > 0 ? $" · demand {leg.SellAt.SellDemand:N0}" : ""), CargoGridView.StopBrush(n)));
        }
        var total = legs.Sum(l => l.Profit);
        PlanSummary = $"{legs.Count} leg(s) · total profit {total:N0} aUEC · starting capital {legs[0].Investment:N0}";

        // Loading plan for the first leg (one destination, box size limited by both terminals and the ship).
        var first = legs[0];
        var ship = _grids.For(SelectedShip?.Label, Math.Max(Capacity, first.Scu), SelectedShip?.MaxContainer ?? 32);
        LoadPlan = CargoPacker.Pack(ship, new[] { new PackItem(first.Commodity, first.Scu, first.BoxLimit, 1, first.SellAt.TerminalName) });
    }

    // ---------- In-game price capture ----------

    [RelayCommand] private Task Capture() => _ocr.TriggerAsync(TerminalPurpose, offerSetup: true);

    private void ParseCapture(string text)
    {
        Captured.Clear();
        var names = _prices.Commodities.Values.Select(c => c.Name).Where(n => n is not null).Cast<string>().ToList();
        if (names.Count == 0) names = _prices.Rows.Select(r => r.Commodity).Distinct().ToList();
        foreach (var p in TerminalOcrParser.Parse(text, names))
            Captured.Add(new CapturedPrice { Commodity = p.Commodity, Price = p.Price, Line = p.Line });
        if (string.IsNullOrWhiteSpace(CaptureTerminal)) CaptureTerminal = _terminals.Resolve(_state.LocationDisplay)?.Label ?? "";
        CaptureNote = Captured.Count == 0
            ? "No commodity prices recognised in the capture. Check the region covers the list."
            : $"Read {Captured.Count} prices. Check them, then save.";
    }

    [RelayCommand]
    private void SaveCaptured()
    {
        if (string.IsNullOrWhiteSpace(CaptureTerminal))
        {
            CaptureNote = "Set which terminal these prices are from first.";
            return;
        }
        var kept = Captured.Where(c => c.Keep && c.Price > 0).ToList();
        foreach (var c in kept) _prices.Observe(CaptureTerminal, c.Commodity, CaptureSide, c.Price, "OCR");
        CaptureNote = $"Saved {kept.Count} {CaptureSide.ToLowerInvariant()} prices for {CaptureTerminal}. They override UEX for 3 hours.";
        Captured.Clear();
    }
}
