using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Cargo;

/// <summary>One rectangular cargo grid, measured in SCU cells (1 SCU = 1.25 m cube).</summary>
public sealed class CargoGridDef
{
    public string Name { get; set; } = "Main";

    /// <summary>Cells across the ship (x).</summary>
    public int Width { get; set; }

    /// <summary>Cells from the loading door inward (y). Row 0 is at the door.</summary>
    public int Length { get; set; }

    /// <summary>Cells stacked vertically (z).</summary>
    public int Height { get; set; } = 1;

    public int MaxBox { get; set; } = 32;

    public int Capacity => Width * Length * Height;
}

public sealed class ShipGrids
{
    /// <summary>Ship name as UEX lists it (e.g. "Cutlass Black"). Matching is fuzzy.</summary>
    public string Ship { get; set; } = "";
    public List<CargoGridDef> Grids { get; set; } = new();

    /// <summary>True when the layout is an estimate that hasn't been checked in game.</summary>
    public bool Approximate { get; set; } = true;
    public string? Notes { get; set; }

    public int Capacity => Grids.Sum(g => g.Capacity);
}

public sealed class CargoGridFile
{
    public List<ShipGrids> Ships { get; set; } = new();
}

/// <summary>Loads ship cargo grid layouts from cargo_grids.json.</summary>
public sealed class CargoGridLibrary
{
    public const string File = "cargo_grids.json";
    private readonly DataFiles _data;
    private List<ShipGrids> _ships = new();

    public CargoGridLibrary(DataFiles data)
    {
        _data = data;
        Reload();
        data.Changed += f => { if (f.Equals(File, StringComparison.OrdinalIgnoreCase)) Reload(); };
    }

    public IReadOnlyList<ShipGrids> Ships => _ships;
    public event Action? Updated;

    private void Reload()
    {
        _ships = _data.Load<CargoGridFile>(File).Ships;
        Updated?.Invoke();
    }

    /// <summary>Find a known layout, or synthesize a single generic grid of the given capacity.</summary>
    public ShipGrids For(string? shipName, double scuFallback, int maxBoxFallback = 32)
    {
        var n = Names.Normalize(shipName);
        if (n.Length > 0)
        {
            var hit = _ships.FirstOrDefault(s => Names.Normalize(s.Ship) == n)
                      ?? _ships.FirstOrDefault(s => n.EndsWith(Names.Normalize(s.Ship)) || Names.Normalize(s.Ship).EndsWith(n));
            if (hit is not null) return hit;
        }
        return Generic(shipName ?? "Ship", (int)Math.Round(scuFallback), maxBoxFallback);
    }

    /// <summary>The listed layout for a ship, or null when it isn't in cargo_grids.json.</summary>
    public ShipGrids? Find(string? shipName)
    {
        var n = Names.Normalize(shipName);
        if (n.Length == 0) return null;
        return _ships.FirstOrDefault(s => Names.Normalize(s.Ship) == n)
               ?? _ships.FirstOrDefault(s => n.EndsWith(Names.Normalize(s.Ship)) || Names.Normalize(s.Ship).EndsWith(n));
    }

    /// <summary>
    /// Saves a ship's layout into the user's copy of cargo_grids.json (replacing any entry with
    /// the same ship name). The bundled file is never touched.
    /// </summary>
    public void Save(ShipGrids ship)
    {
        var path = _data.EnsureOverride(File);
        var file = System.IO.File.Exists(path) ? Json.Read<CargoGridFile>(path) ?? new CargoGridFile() : new CargoGridFile();
        var key = Names.Normalize(ship.Ship);
        file.Ships.RemoveAll(s => Names.Normalize(s.Ship) == key);
        file.Ships.Add(ship);
        file.Ships.Sort((a, b) => string.Compare(a.Ship, b.Ship, StringComparison.OrdinalIgnoreCase));
        Json.Write(path, file);
        Reload();
    }

    /// <summary>A box-shaped grid of roughly the right size, used when a ship's layout is unknown.</summary>
    public static ShipGrids Generic(string name, int scu, int maxBox)
    {
        scu = Math.Max(scu, 1);
        var height = scu >= 64 ? 2 : 1;
        var width = scu >= 16 ? 2 * (int)Math.Max(1, Math.Round(Math.Sqrt(scu / (double)height) / 2.5)) : 1;
        var length = (int)Math.Ceiling(scu / (double)(width * height));
        return new ShipGrids
        {
            Ship = name,
            Approximate = true,
            Notes = "Generic layout: this ship's real grid isn't in cargo_grids.json yet.",
            Grids = { new CargoGridDef { Name = "Hold", Width = width, Length = length, Height = height, MaxBox = maxBox } }
        };
    }
}
