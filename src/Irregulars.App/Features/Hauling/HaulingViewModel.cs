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

public sealed record StopRow(int Number, string Location, string Actions, string Aboard, bool IsNext, Brush Color, RouteStop Stop, bool IsHere);
public sealed record DoneStopRow(string Location, string Actions, string Time);

/// <summary>Boxes to load for one stop, with a small picture of each box.</summary>
public sealed record ManifestRow(int Stop, string Destination, int Scu, string Boxes, IReadOnlyList<double> BoxWidths, Brush Color);

/// <summary>One grid of the selected ship, editable on the page.</summary>
public sealed partial class GridEdit : ObservableObject
{
    [ObservableProperty] private string _name = "Hold";
    [ObservableProperty] private int _width = 2;
    [ObservableProperty] private int _length = 4;
    [ObservableProperty] private int _height = 1;
    [ObservableProperty] private int _maxBox = 32;
}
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
    /// <summary>Stops ticked off this session, newest last, with what each changed so they can be undone.</summary>
    public ObservableCollection<DoneStopRow> DoneStops { get; } = new();
    private readonly Stack<List<(CargoLine Line, bool Loaded, int Delivered)>> _undo = new();
    public ObservableCollection<ManifestRow> Manifest { get; } = new();
    public ObservableCollection<GridEdit> GridEdits { get; } = new();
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
    [ObservableProperty] private double _routeProgress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _gridVerified;
    [ObservableProperty] private bool _showGrid;
    [ObservableProperty] private string _gridSource = "";
    [ObservableProperty] private string _gridSourceTone = "dim";
    [ObservableProperty] private bool _editingGrid;
    [ObservableProperty] private string? _gridEditNote;
    [ObservableProperty] private bool _editVerified;

    partial void OnShowGridChanged(bool value)
    {
        if (_plan is not null) BuildLoadPlan(_plan, _cap);
    }

    // ---------- Route progress ----------

    /// <summary>Tick off a stop: its pick-ups are marked aboard and its deliveries delivered.</summary>
    [RelayCommand]
    private void CompleteStop(StopRow? row)
    {
        if (row is null) return;
        var changes = new List<(CargoLine, bool, int)>();
        foreach (var a in row.Stop.Actions)
        {
            var line = Lines.FirstOrDefault(l => l.Id == a.LineId);
            if (line is null) continue;
            changes.Add((line, line.Loaded, line.Delivered));
            if (a.IsPickup) line.Loaded = true;
            else line.Delivered = line.Scu;
        }
        if (changes.Count == 0) return;
        _undo.Push(changes);
        DoneStops.Add(new DoneStopRow(row.Location, row.Actions.Replace("\n", " · "), DateTime.Now.ToString("HH:mm")));
        CanUndo = true;
        _contracts.Touch();
    }

    [RelayCommand]
    private void UndoStop()
    {
        if (_undo.Count == 0) return;
        foreach (var (line, loaded, delivered) in _undo.Pop())
        {
            line.Loaded = loaded;
            line.Delivered = delivered;
        }
        if (DoneStops.Count > 0) DoneStops.RemoveAt(DoneStops.Count - 1);
        CanUndo = _undo.Count > 0;
        _contracts.Touch();
    }

    // ---------- Cargo grid editing ----------

    [RelayCommand]
    private void EditGrid()
    {
        var cap = Capacity > 0 ? Capacity : (int)(SelectedShip?.Scu ?? 0);
        var ship = _grids.For(SelectedShip?.Label, cap, SelectedShip?.MaxContainer ?? 32);
        GridEdits.Clear();
        foreach (var g in ship.Grids)
            GridEdits.Add(new GridEdit { Name = g.Name, Width = g.Width, Length = g.Length, Height = g.Height, MaxBox = g.MaxBox });
        EditVerified = !ship.Approximate;
        GridEditNote = null;
        EditingGrid = true;
    }

    [RelayCommand] private void AddGrid() => GridEdits.Add(new GridEdit { Name = $"Grid {GridEdits.Count + 1}", MaxBox = SelectedShip?.MaxContainer ?? 32 });

    [RelayCommand] private void RemoveGrid(GridEdit? g) { if (g is not null) GridEdits.Remove(g); }

    [RelayCommand] private void CancelGrid() => EditingGrid = false;

    [RelayCommand]
    private void SaveGrid()
    {
        if (SelectedShip is null) { GridEditNote = "Pick a ship first."; return; }
        var grids = GridEdits.Where(g => g.Width > 0 && g.Length > 0 && g.Height > 0).ToList();
        if (grids.Count == 0) { GridEditNote = "Add at least one grid with width, length and height above 0."; return; }
        try
        {
            _grids.Save(new ShipGrids
            {
                Ship = SelectedShip.Label,
                Approximate = !EditVerified,
                Notes = EditVerified ? "Measured in game." : "Edited in the app, not yet checked in game.",
                Grids = grids.Select(g => new CargoGridDef
                {
                    Name = string.IsNullOrWhiteSpace(g.Name) ? "Hold" : g.Name.Trim(),
                    Width = g.Width, Length = g.Length, Height = g.Height,
                    MaxBox = CargoPacker.BoxShapes.Keys.Where(k => k <= Math.Max(1, g.MaxBox)).DefaultIfEmpty(1).Max()
                }).ToList()
            });
            EditingGrid = false;
            if (EditVerified) ShowGrid = true;
        }
        catch (Exception ex)
        {
            GridEditNote = "Couldn't save: " + ex.Message;
        }
    }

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
            var here = CurrentLocation.Length > 0 && (Irregulars.Core.Telemetry.Names.Normalize(CurrentLocation).Contains(Irregulars.Core.Telemetry.Names.Normalize(s.Location))
                                                     || Irregulars.Core.Telemetry.Names.Normalize(s.Location).Contains(Irregulars.Core.Telemetry.Names.Normalize(CurrentLocation)));
            Stops.Add(new StopRow(n, s.Location, actions, $"{s.ScuAboardAfter} SCU aboard", n == 1, CargoGridView.StopBrush(n), s, here));
        }
        var total = DoneStops.Count + plan.Stops.Count;
        RouteProgress = total == 0 ? 0 : 100.0 * DoneStops.Count / total;
        ProgressText = total == 0 ? "" : $"{DoneStops.Count} of {total} stops done";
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
            Manifest.Clear();
            LoadPlan = null;
            PackNote = aboard is not null && cap > 0 && plan.Stops.Count > 0 ? "Hold is empty at this point." : null;
            return;
        }

        var ship = _grids.For(SelectedShip?.Label, cap, SelectedShip?.MaxContainer ?? 32);
        var listed = _grids.Find(SelectedShip?.Label);
        GridVerified = listed is { Approximate: false };
        (GridSource, GridSourceTone) = listed is null
            ? ("No grid on file for this ship: the diagram is a generic box of the right size.", "warn")
            : listed.Approximate
                ? ("Grid on file is an estimate, not measured in game.", "warn")
                : ("Grid measured in game.", "good");

        // Box manifest: always right, whatever the hold's shape.
        Manifest.Clear();
        var shipMax = ship.Grids.Count == 0 ? 32 : ship.Grids.Max(g => g.MaxBox);
        foreach (var g in items.GroupBy(i => i.Stop).OrderByDescending(g => g.Key))
        {
            var boxes = g.SelectMany(i => CargoPacker.SplitIntoBoxes(i.Scu, Math.Min(i.MaxBox, shipMax))).OrderByDescending(b => b).ToList();
            var text = string.Join("  ", boxes.GroupBy(b => b).Select(b => $"{b.Count()}×{b.Key}"));
            Manifest.Add(new ManifestRow(g.Key, g.First().Destination, g.Sum(i => i.Scu), text,
                boxes.Select(b => 8 + Math.Sqrt(b) * 7.0).ToList(), CargoGridView.StopBrush(g.Key)));
        }

        var result = CargoPacker.Pack(ship, items);
        LoadPlan = GridVerified || ShowGrid ? result : null;
        var notes = new List<string>();
        if (result.UnplacedScu > 0) notes.Add($"{result.UnplacedScu} SCU doesn't fit; split the run or use a bigger ship.");
        if (aboard is null && plan.Stops.Any(s => s.Actions.Any(a => a.IsPickup)))
            notes.Add("Shows the hold with everything aboard; cargo picked up mid-route goes in the matching colour's spots. Pick a stop above to see the hold at that point.");
        PackNote = string.Join(" ", notes);
    }
}
