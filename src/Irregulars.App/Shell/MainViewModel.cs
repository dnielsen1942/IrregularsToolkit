using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.Core.External;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;

namespace Irregulars.App.Shell;

public sealed class NavEntry(IFeatureModule module)
{
    public IFeatureModule Module { get; } = module;
    public string Title => Module.Title;
    public string Code => Module.Code;
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ModuleRegistry _registry;
    private readonly SettingsStore _settings;
    private readonly GameState _state;
    private readonly ActiveShip _ship;
    private readonly GameLogSource _log;
    private readonly DataRefresher _data;
    private PlayerContext _lastContext = PlayerContext.OnFoot;
    private bool _updatingSeat;

    public MainViewModel(ModuleRegistry registry, SettingsStore settings, GameState state, ActiveShip ship, GameLogSource log,
        DataRefresher data)
    {
        _registry = registry;
        _settings = settings;
        _state = state;
        _ship = ship;
        _log = log;
        _data = data;

        BuildNav();
        var last = Nav.FirstOrDefault(n => n.Module.Id == settings.Current.LastModule) ?? Nav.FirstOrDefault();
        SelectedNav = last;

        settings.Changed += area => { if (area == "modules") OnUi(BuildNav); };
        state.Changed += _ => OnUi(RefreshStatus);
        ship.Changed += () => OnUi(OnShipChanged);
        log.StatusChanged += () => OnUi(RefreshStatus);
        data.Changed += () => OnUi(RefreshDataStatus);
        RefreshDataStatus();
        RefreshStatus();
    }

    public ObservableCollection<NavEntry> Nav { get; } = new();

    public IReadOnlyList<SeatRole> SeatRoles { get; } = Enum.GetValues<SeatRole>().Where(s => s != SeatRole.None).ToList();

    [ObservableProperty] private NavEntry? _selectedNav;
    [ObservableProperty] private FrameworkElement? _currentView;
    [ObservableProperty] private string _handle = "Not logged in";
    [ObservableProperty] private string _location = "Unknown";
    [ObservableProperty] private string? _shipName;
    [ObservableProperty] private SeatRole _seat;
    [ObservableProperty] private string? _shard;
    [ObservableProperty] private string _logStatus = "";
    [ObservableProperty] private bool _logOk;
    [ObservableProperty] private string _contextText = "On foot";
    [ObservableProperty] private string _dataStatus = "";

    /// <summary>Status-bar button: fetch fresh prices, ships and equipment from every data source.</summary>
    [RelayCommand] private Task UpdateData() => _data.RefreshAllAsync(force: true);

    private void RefreshDataStatus()
    {
        var problems = _data.Sources.Count(s => s.Error is not null);
        var offline = _data.Sources.Count(s => s.Stale);
        DataStatus = _data.Busy is not null ? "Updating data…"
            : problems > 0 ? $"Data: {problems} source(s) had a problem (Settings › Data sources)"
            : offline > 0 ? "Data: offline, using saved copies"
            : _data.LastRun is { } t ? $"Data updated {t.LocalDateTime:HH:mm}" : "";
    }

    partial void OnSelectedNavChanged(NavEntry? value)
    {
        if (value is null) return;
        CurrentView = _registry.GetView(value.Module);
        _settings.Current.LastModule = value.Module.Id;
        _settings.Update("navigation");
    }

    partial void OnSeatChanged(SeatRole value)
    {
        if (_updatingSeat || _state.Vehicle is null || value == _state.Seat) return;
        _state.SetSeat(value, remember: true);
    }

    public void Navigate(string moduleId)
    {
        var entry = Nav.FirstOrDefault(n => n.Module.Id == moduleId);
        if (entry is not null) SelectedNav = entry;
    }

    private void BuildNav()
    {
        var selectedId = SelectedNav?.Module.Id;
        Nav.Clear();
        foreach (var m in _registry.All)
        {
            if (!m.CanDisable || _settings.Current.IsModuleEnabled(m.Id)) Nav.Add(new NavEntry(m));
            else _registry.Release(m);
        }
        SelectedNav = Nav.FirstOrDefault(n => n.Module.Id == selectedId) ?? Nav.FirstOrDefault();
    }

    private void RefreshStatus()
    {
        Handle = string.IsNullOrEmpty(_state.Handle) ? "Not logged in" : _state.Handle;
        Location = _state.LocationDisplay;
        Shard = Features.Personal.PersonalViewModel.ShortId(_state.Shard);
        ShipName = _state.Vehicle is null ? null : (_ship.Current?.Label ?? _state.Vehicle.DisplayName);
        _updatingSeat = true;
        Seat = _state.Seat;
        _updatingSeat = false;
        LogOk = _log.Status.StartsWith("Watching", StringComparison.Ordinal);
        LogStatus = _log.Status;
    }

    private void OnShipChanged()
    {
        RefreshStatus();
        var ctx = _ship.Context;
        ContextText = ctx switch
        {
            PlayerContext.OnFoot => "On foot",
            PlayerContext.Flight => "Flying",
            PlayerContext.Combat => "Gunnery",
            PlayerContext.Mining => "Mining",
            PlayerContext.Salvage => "Salvage",
            PlayerContext.Passenger => "Passenger",
            _ => ctx.ToString()
        };
        if (ctx != _lastContext && _settings.Current.AutoSwitchContext)
        {
            Navigate(ctx switch
            {
                PlayerContext.Flight => "flight",
                PlayerContext.Combat => "combat",
                PlayerContext.Mining => "mining",
                PlayerContext.Salvage => "salvage",
                _ => "personal"
            });
        }
        _lastContext = ctx;
    }

    private static void OnUi(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null) return;
        if (d.CheckAccess()) a();
        else d.BeginInvoke(a);
    }
}
