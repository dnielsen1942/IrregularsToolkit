namespace Irregulars.Core.Cargo;

/// <summary>Something to load: SCU of a commodity going to the Nth stop.</summary>
public sealed record PackItem(string Commodity, int Scu, int MaxBox, int Stop, string Destination);

public sealed record PlacedBox(
    int GridIndex, int X, int Y, int Z, int Dx, int Dy, int Dz,
    int Size, int Stop, string Commodity, string Destination);

public sealed class PackResult
{
    public required ShipGrids Ship { get; init; }
    public List<PlacedBox> Placed { get; } = new();
    public List<(int Size, PackItem Item)> Unplaced { get; } = new();
    public int PlacedScu => Placed.Sum(b => b.Size);
    public int UnplacedScu => Unplaced.Sum(b => b.Size);
}

/// <summary>
/// Recommends where each box goes so cargo for the first stop sits nearest the door and is
/// never buried behind cargo for later stops. Heuristic, not optimal: it's a starting plan.
/// </summary>
public static class CargoPacker
{
    /// <summary>Standard SCU container footprints as (x, y, z) cells.</summary>
    public static readonly IReadOnlyDictionary<int, (int X, int Y, int Z)> BoxShapes = new Dictionary<int, (int, int, int)>
    {
        [1] = (1, 1, 1),
        [2] = (1, 2, 1),
        [4] = (2, 2, 1),
        [8] = (2, 2, 2),
        [16] = (2, 4, 2),
        [24] = (2, 6, 2),
        [32] = (2, 8, 2)
    };

    private static readonly int[] SizesDesc = { 32, 24, 16, 8, 4, 2, 1 };

    /// <summary>Break an SCU amount into standard boxes no larger than maxBox, biggest first.</summary>
    public static List<int> SplitIntoBoxes(int scu, int maxBox)
    {
        var boxes = new List<int>();
        foreach (var size in SizesDesc.Where(s => s <= maxBox))
            while (scu >= size)
            {
                boxes.Add(size);
                scu -= size;
            }
        return boxes;
    }

    public static PackResult Pack(ShipGrids ship, IEnumerable<PackItem> items)
    {
        var result = new PackResult { Ship = ship };
        var grids = ship.Grids;
        var occupied = grids.Select(g => new bool[g.Width, g.Length, g.Height]).ToList();

        // Last stop first, so it ends up deepest; big boxes before small ones.
        var boxes = items
            .SelectMany(i => SplitIntoBoxes(i.Scu, Math.Min(i.MaxBox, grids.Count == 0 ? 32 : grids.Max(g => g.MaxBox)))
                .Select(size => (size, item: i)))
            .OrderByDescending(b => b.item.Stop)
            .ThenByDescending(b => b.size)
            .ToList();

        foreach (var (size, item) in boxes)
        {
            if (!TryPlace(grids, occupied, result.Placed, size, item, out var placed))
            {
                // Couldn't fit as one box: try again as smaller boxes before giving up.
                if (size > 1)
                {
                    foreach (var s in SplitIntoBoxes(size, SizesDesc.First(s => s < size)))
                    {
                        if (TryPlace(grids, occupied, result.Placed, s, item, out var p)) result.Placed.Add(p!);
                        else result.Unplaced.Add((s, item));
                    }
                }
                else result.Unplaced.Add((size, item));
                continue;
            }
            result.Placed.Add(placed!);
        }
        return result;
    }

    private static bool TryPlace(List<CargoGridDef> grids, List<bool[,,]> occupied, List<PlacedBox> placed,
        int size, PackItem item, out PlacedBox? box)
    {
        box = null;
        var shape = BoxShapes[size];
        var orientations = shape.X == shape.Y
            ? new[] { shape }
            : new[] { shape, (X: shape.Y, Y: shape.X, Z: shape.Z) };

        for (var gi = 0; gi < grids.Count; gi++)
        {
            var g = grids[gi];
            if (size > g.MaxBox) continue;
            var occ = occupied[gi];
            // Deepest rows first (away from the door), bottom layer first, left to right.
            for (var y = g.Length - 1; y >= 0; y--)
            for (var z = 0; z < g.Height; z++)
            for (var x = 0; x < g.Width; x++)
            foreach (var o in orientations)
            {
                if (y + o.Y > g.Length || x + o.X > g.Width || z + o.Z > g.Height) continue;
                if (!Free(occ, x, y, z, o)) continue;
                if (!Supported(occ, x, y, z, o)) continue;
                if (Blocked(placed, gi, x, y, o, item.Stop)) continue;

                Mark(occ, x, y, z, o);
                box = new PlacedBox(gi, x, y, z, o.X, o.Y, o.Z, size, item.Stop, item.Commodity, item.Destination);
                return true;
            }
        }
        return false;
    }

    private static bool Free(bool[,,] occ, int x, int y, int z, (int X, int Y, int Z) o)
    {
        for (var i = x; i < x + o.X; i++)
        for (var j = y; j < y + o.Y; j++)
        for (var k = z; k < z + o.Z; k++)
            if (occ[i, j, k]) return false;
        return true;
    }

    /// <summary>Boxes need something under every cell, unless on the floor.</summary>
    private static bool Supported(bool[,,] occ, int x, int y, int z, (int X, int Y, int Z) o)
    {
        if (z == 0) return true;
        for (var i = x; i < x + o.X; i++)
        for (var j = y; j < y + o.Y; j++)
            if (!occ[i, j, z - 1]) return false;
        return true;
    }

    /// <summary>
    /// True if a box for a later stop is already between this spot and the door,
    /// which would bury this box (it's needed earlier).
    /// </summary>
    private static bool Blocked(List<PlacedBox> placed, int grid, int x, int y, (int X, int Y, int Z) o, int stop)
    {
        foreach (var p in placed)
        {
            if (p.GridIndex != grid || p.Stop <= stop) continue;
            var xOverlap = p.X < x + o.X && x < p.X + p.Dx;
            if (xOverlap && p.Y + p.Dy <= y) return true;
        }
        return false;
    }

    private static void Mark(bool[,,] occ, int x, int y, int z, (int X, int Y, int Z) o)
    {
        for (var i = x; i < x + o.X; i++)
        for (var j = y; j < y + o.Y; j++)
        for (var k = z; k < z + o.Z; k++)
            occ[i, j, k] = true;
    }
}
