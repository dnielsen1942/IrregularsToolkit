using Irregulars.Core.External;
using Irregulars.Core.Settings;

namespace Irregulars.Core.State;

public enum PlayerContext { OnFoot, Flight, Combat, Mining, Salvage, Passenger }

/// <summary>
/// Joins what the log says (which vehicle, which seat) with ship reference data, and works out
/// what the player is doing right now so pages can adapt.
/// </summary>
public sealed class ActiveShip
{
    private readonly GameState _state;
    private readonly ShipCatalog _catalog;
    private readonly SettingsStore _settings;

    public ActiveShip(GameState state, ShipCatalog catalog, SettingsStore settings)
    {
        _state = state;
        _catalog = catalog;
        _settings = settings;
        state.Changed += a => { if (a is StateArea.Vehicle or StateArea.Session) _ = RefreshAsync(); };
        catalog.Updated += () => _ = RefreshAsync();
    }

    /// <summary>The ship you're sitting in, if any.</summary>
    public UexVehicle? Current { get; private set; }
    public ShipSpec? Spec { get; private set; }
    public PlayerContext Context { get; private set; } = PlayerContext.OnFoot;

    /// <summary>Ship to plan cargo for: the one you're in, else the one picked in the planner.</summary>
    public UexVehicle? ForPlanning => Current ?? _catalog.Resolve(_settings.Current.SelectedShip);

    public event Action? Changed;

    public async Task RefreshAsync()
    {
        var v = _state.Vehicle;
        Current = v is null ? null : _catalog.Resolve(v.ClassName);
        Spec = Current is null ? null : await _catalog.GetSpecAsync(Current);
        Context = Work(v is not null, _state.Seat, Current);
        Changed?.Invoke();
    }

    public static PlayerContext Work(bool inVehicle, SeatRole seat, UexVehicle? ship)
    {
        if (!inVehicle) return PlayerContext.OnFoot;
        var soloCrew = ship?.Crew is null || ship.Crew.Trim().StartsWith('1');
        return seat switch
        {
            SeatRole.Turret => PlayerContext.Combat,
            SeatRole.Mining => PlayerContext.Mining,
            SeatRole.Salvage => PlayerContext.Salvage,
            SeatRole.Passenger => PlayerContext.Passenger,
            SeatRole.Pilot when ship?.IsMining == 1 && soloCrew => PlayerContext.Mining,
            SeatRole.Pilot when ship?.IsSalvage == 1 && soloCrew => PlayerContext.Salvage,
            _ => PlayerContext.Flight
        };
    }
}
