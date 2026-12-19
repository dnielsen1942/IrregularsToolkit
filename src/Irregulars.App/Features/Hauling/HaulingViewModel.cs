using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Controls;
using Irregulars.App.Modules;
using Irregulars.Core.Cargo;
using Irregulars.Core.External;
using Irregulars.Core.Missions;
using Irregulars.Core.Settings;
using Irregulars.Core.State;

namespace Irregulars.App.Features.Hauling;

public sealed record StopRow(int Number, string Location, string Actions, string Aboard, bool IsNext, Brush Color);
public sealed record LegendRow(string Text, Brush Color);

public sealed partial class HaulingViewModel : FeatureViewModel
{
    private readonly ContractTracker _contracts;
    private readonly ShipCatalog _ships;
    private readonly ActiveShip _active;
    private readonly TerminalDirectory _terminals;
    private readonly CargoGridLibrary _grids;
    private readonly GameState _state;
    private readonly SettingsStore _settings;
    private readonly Action _replan;
    private bool _loading;

    public HaulingViewModel(ContractTracker contracts, ShipCatalog ships, ActiveShip active, TerminalDirectory terminals,
        CargoGridLibrary grids, GameState state, SettingsStore settings)
    {
        _contracts = contracts;
        _ships = ships;
        _active = active;
        _terminals = terminals;
        _grids = grids;
        _state = state;
        _settings = settings;

        _replan = Debounced(Replan, 250);
        Action<StateArea> onState = a => { if (a is StateArea.Location or StateArea.Vehicle) _replan(); };
        Action onShips = () => OnUi(LoadShips);
        contracts.Changed += _replan;
        state.Changed += onState;
        terminals.Updated += _replan;
        grids.Updated += _replan;
        ships.Updated += onShips;
        active.Changed += _replan;
        OnCleanup(() =>
        {
            contracts.Changed -= _replan;
            state.Changed -= onState;
            terminals.Updated -= _replan;
            grids.Updated -= _replan;
            ships.Updated -= onShips;
            active.Changed -= _replan;
        });

        LoadShips();
        Replan();
    }

    public ObservableCollection<UexVehicle> Ships { get; } = new();
    public ObservableCollection<CargoLine> Lines { get; } = new();
    public ObservableCollection<Contract> Contracts { get; } = new();
    public ObservableCollection<StopRow> Stops { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public ObservableCollection<LegendRow> Legend { get; } = new();
    public IReadOnlyList<int> BoxSizes { get; } = new[] { 1, 2, 4, 8, 16, 24, 32 };
    /// <summary>"All cargo", then "Before stop 1", "After stop 1"... for the loading diagram.</summary>
    public ObservableCollection<string> HoldViews { get; } = new();

    private RoutePlan? _plan;
    private int _cap;
    private bool _refillingViews;

    [ObservableProperty] private UexVehicle? _selectedShip;
    [ObservableProperty] private int _capacity;
    [ObservableProperty] private string _shipNote = "";
    [ObservableProperty] private string _currentLocation = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private PackResult? _loadPlan;
    [ObservableProperty] private string? _packNote;
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private int _holdView; // 0 = all cargo, 1 = before stop 1, k + 1 = after stop k

    partial void OnHoldViewChanged(int value)
    {
        if (!_refillingViews && _plan is not null) BuildLoadPlan(_plan, _cap);
    }

    partial void OnSelectedShipChanged(UexVehicle? value)
    {
        if (_loading || value is null) return;
        Capacity = (int)(value.Scu ?? 0);
        _settings.Current.SelectedShip = value.Label;
        _settings.Update("hauling");
        _replan();
    }

    partial void OnCapacityChanged(int value)
    {
        if (!_loading) _replan();
    }

    private void LoadShips()
    {
        _loading = true;
        Ships.Clear();
        foreach (var v in _ships.Vehicles.Where(v => v.Scu > 0)) Ships.Add(v);
        var pick = _active.ForPlanning;
        SelectedShip = pick is null ? null : Ships.FirstOrDefault(s => s.Id == pick.Id);
        if (SelectedShip is not null && Capacity == 0) Capacity = (int)(SelectedShip.Scu ?? 0);
        _loading = false;
    }

    /// <summary>Call after editing a cargo line in the grid.</summary>
    public void LineEdited()
    {
        _contracts.Touch();
    }

    [RelayCommand]
    private void AddContract()
    {
        var c = _contracts.AddManual(string.IsNullOrWhiteSpace(NewTitle) ? "Manual haul" : NewTitle.Trim());
        c.Cargo.Add(new CargoLine { ContractId = c.Id, Commodity = "Commodity", Scu = 1, MaxBox = 32 });
        NewTitle = "";
        _contracts.Touch();
    }

    [RelayCommand]
    private void AddLine(Contract? c)
    {
        c ??= _contracts.Active.LastOrDefault() ?? _contracts.AddManual("Manual haul");
        c.Cargo.Add(new CargoLine { ContractId = c.Id, Commodity = "Commodity", Scu = 1 });
        _contracts.Touch();
    }

    [RelayCommand]
    private void RemoveLine(CargoLine? line)
    {
        if (line is null) return;
        foreach (var c in _contracts.All) c.Cargo.Remove(line);
        _contracts.Touch();
    }

    [RelayCommand]
    private void CompleteContract(Contract? c)
    {
        if (c is not null) _contracts.SetStatus(c, ContractStatus.Completed);
    }

    [RelayCommand]
    private void RemoveContract(Contract? c)
    {
        if (c is not null) _contracts.Remove(c);
    }

    [RelayCommand] private void Refresh() => Replan();

    private void Replan()
    {
        var active = _contracts.Active.Where(c => c.Kind == ContractKind.Hauling || c.Cargo.Count > 0).ToList();
        Contracts.Clear();
        foreach (var c in active) Contracts.Add(c);

        // Only rebuild when lines were added/removed, so an in-progress cell edit isn't disturbed.
        var current = active.SelectMany(c => c.Cargo).ToList();
        if (!current.SequenceEqual(Lines))
        {
            Lines.Clear();
            foreach (var l in current) Lines.Add(l);
        }

        CurrentLocation = _state.LocationDisplay;
        var cap = Capacity > 0 ? Capacity : (int)(SelectedShip?.Scu ?? 0);
        ShipNote = SelectedShip is null ? "Pick a ship to plan cargo." : $"{SelectedShip.Label}: {SelectedShip.Scu:N0} SCU, boxes up to {SelectedShip.MaxContainer} SCU";

        var planner = new RoutePlanner(_terminals.Resolve);
        var plan = planner.Plan(Lines, _state.LocationCode is null ? null : _state.LocationDisplay, Math.Max(cap, 1));

        Warnings.Clear();
        foreach (var w in plan.Warnings) Warnings.Add(w);
        if (cap <= 0) Warnings.Add("No cargo capacity set: choose a ship or enter capacity.");

        Stops.Clear();
        var n = 0;
        foreach (var s in plan.Stops)
        {
            n++;
            var actions = string.Join("\n", s.Actions.Select(a => $"{a.Kind} {a.Scu} SCU {a.Commodity}"));
            Stops.Add(new StopRow(n, s.Location, actions, $"{s.ScuAboardAfter} SCU aboard", n == 1, CargoGridView.StopBrush(n)));
        }
        Summary = plan.Stops.Count == 0
            ? "No undelivered cargo. Accept hauling contracts in game, or add cargo by hand below."
            : $"{plan.Stops.Count} stops · peak load {plan.PeakScu} SCU of {cap} · travel effort {plan.TotalEffort:0.#}";

        // Keep the chosen hold view across re-plans when that stop still exists.
        _refillingViews = true;
        var keep = HoldView;
        HoldViews.Clear();
        HoldViews.Add("All cargo");
        if (plan.Stops.Count > 0)
        {
            HoldViews.Add("Before stop 1");
            for (var i = 1; i <= plan.Stops.Count; i++) HoldViews.Add($"After stop {i}: {plan.Stops[i - 1].Location}");
        }
        HoldView = keep < HoldViews.Count ? keep : 0;
        _refillingViews = false;

        _plan = plan;
        _cap = cap;
        BuildLoadPlan(plan, cap);
    }

    private void BuildLoadPlan(RoutePlan plan, int cap)
    {
        // Pack everything with its delivery stop number, so cargo for stop 1 goes nearest the door.
        var stopOf = new Dictionary<string, int>();
        for (var i = 0; i < plan.Stops.Count; i++)
            foreach (var a in plan.Stops[i].Actions.Where(a => !a.IsPickup))
                stopOf[a.LineId] = i + 1;

        // A chosen stop shows only what's aboard after it; "All cargo" packs every delivery together.
        var afterStop = HoldView - 1;
        var aboard = afterStop >= 0 ? plan.AboardAfter(afterStop) : null;
        var items = Lines.Where(l => !l.Done && stopOf.ContainsKey(l.Id) && (aboard is null || aboard.Contains(l.Id)))
            .Select(l => new PackItem(l.Commodity, l.Remaining, l.MaxBox, stopOf[l.Id], l.Destination)).ToList();

        Legend.Clear();
        foreach (var g in items.GroupBy(i => i.Stop).OrderBy(g => g.Key))
            Legend.Add(new LegendRow($"Stop {g.Key}: {g.First().Destination} ({g.Sum(i => i.Scu)} SCU)", CargoGridView.StopBrush(g.Key)));

        if (items.Count == 0 || cap <= 0)
        {
            LoadPlan = null;
            PackNote = aboard is not null && cap > 0 && plan.Stops.Count > 0 ? "Hold is empty at this point." : null;
            return;
        }

        var ship = _grids.For(SelectedShip?.Label, cap, SelectedShip?.MaxContainer ?? 32);
        var result = CargoPacker.Pack(ship, items);
        LoadPlan = result;
        var notes = new List<string>();
        if (ship.Approximate) notes.Add(ship.Notes ?? "Grid layout is approximate; correct it in cargo_grids.json.");
        if (result.UnplacedScu > 0) notes.Add($"{result.UnplacedScu} SCU doesn't fit; split the run or use a bigger ship.");
        if (aboard is null && plan.Stops.Any(s => s.Actions.Any(a => a.IsPickup)))
            notes.Add("Shows the hold with everything aboard; cargo picked up mid-route goes in the matching colour's spots. Pick a stop above to see the hold at that point.");
        PackNote = string.Join(" ", notes);
    }
}
