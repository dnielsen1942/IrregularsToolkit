using Irregulars.Core.External;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Missions;

public sealed record RouteAction(string Kind, string Commodity, int Scu, string LineId, string ContractId)
{
    public bool IsPickup => Kind == RoutePlanner.PickUp;
}

public sealed class RouteStop
{
    public required string Location { get; init; }
    public UexTerminal? Terminal { get; init; }
    public List<RouteAction> Actions { get; } = new();
    public double EffortFromPrevious { get; init; }
    public int ScuAboardAfter { get; set; }
    public bool Done { get; set; }
}

public sealed class RoutePlan
{
    public List<RouteStop> Stops { get; } = new();
    public double TotalEffort { get; set; }
    public int PeakScu { get; set; }
    public List<string> Warnings { get; } = new();

    /// <summary>
    /// Ids of the cargo lines aboard after the given stop (1-based; 0 = before the first stop).
    /// A line with no pick-up on the route is aboard from the start.
    /// </summary>
    public IReadOnlySet<string> AboardAfter(int stop)
    {
        var picked = new Dictionary<string, int>();
        var dropped = new Dictionary<string, int>();
        for (var i = 0; i < Stops.Count; i++)
            foreach (var a in Stops[i].Actions)
                (a.IsPickup ? picked : dropped)[a.LineId] = i + 1;

        return dropped.Where(d => picked.GetValueOrDefault(d.Key) <= stop && d.Value > stop)
            .Select(d => d.Key).ToHashSet();
    }
}

/// <summary>
/// Orders pick-ups and deliveries into a route: every pick-up happens before its delivery,
/// the hold never goes over capacity, and total travel effort is kept low. Uses a bounded
/// depth-first search, which is exhaustive for normal contract stacks and degrades to
/// "best found so far" on very large ones.
/// </summary>
public sealed class RoutePlanner
{
    public const string PickUp = "Pick up";
    public const string Deliver = "Deliver";
    private const int NodeBudget = 250_000;

    private readonly Func<string?, UexTerminal?> _resolve;

    public RoutePlanner(Func<string?, UexTerminal?> resolve) => _resolve = resolve;

    public RoutePlan Plan(IEnumerable<CargoLine> lines, string? currentLocation, int capacityScu)
    {
        var plan = new RoutePlan();
        var work = lines.Where(l => !l.Done && l.Remaining > 0 && l.Destination.Length > 0).ToList();
        if (work.Count == 0) return plan;

        var aboard = new List<CargoLine>();
        var pending = new List<CargoLine>();
        foreach (var l in work)
        {
            if (l.Loaded || string.IsNullOrWhiteSpace(l.Origin))
            {
                aboard.Add(l);
                if (!l.Loaded)
                    plan.Warnings.Add($"{l.Commodity}: pick-up location unknown, assuming it's already aboard.");
            }
            else pending.Add(l);
        }

        var start = new Place(currentLocation ?? "Current location", _resolve(currentLocation));
        var places = new Dictionary<string, Place>();
        Place PlaceFor(string text)
        {
            var t = _resolve(text);
            var key = t is not null ? $"t{t.Id}" : Names.Normalize(text);
            if (!places.TryGetValue(key, out var p)) places[key] = p = new Place(t?.Label ?? text, t);
            return p;
        }
        var origin = pending.ToDictionary(l => l, l => PlaceFor(l.Origin!));
        var dest = work.ToDictionary(l => l, l => PlaceFor(l.Destination));

        var used = aboard.Sum(l => l.Remaining);
        if (used > capacityScu)
            plan.Warnings.Add($"Already carrying {used} SCU, more than the {capacityScu} SCU capacity set.");
        var tooBig = pending.Where(l => l.Remaining > capacityScu).ToList();
        foreach (var l in tooBig)
            plan.Warnings.Add($"{l.Commodity} ({l.Remaining} SCU) is bigger than the hold; it will need several trips.");

        // Depth-first search over "which place next".
        List<Visit>? best = null;
        var bestCost = double.MaxValue;
        var nodes = 0;
        var path = new List<Visit>();

        void Dfs(Place at, HashSet<CargoLine> onBoard, HashSet<CargoLine> waiting, int load, double cost)
        {
            if (++nodes > NodeBudget || cost >= bestCost) return;
            if (onBoard.Count == 0 && waiting.Count == 0)
            {
                bestCost = cost;
                best = path.ToList();
                return;
            }

            var candidates = new HashSet<Place>();
            foreach (var l in onBoard) candidates.Add(dest[l]);
            foreach (var l in waiting)
                if (load + Math.Min(l.Remaining, capacityScu) <= capacityScu || onBoard.Count == 0)
                    candidates.Add(origin[l]);

            // Try cheap moves first so good solutions are found early and prune the rest.
            foreach (var next in candidates.OrderBy(p => Effort(at, p)))
            {
                var drops = onBoard.Where(l => dest[l] == next).ToList();
                var newLoad = load - drops.Sum(l => l.Remaining);
                var picks = new List<CargoLine>();
                foreach (var l in waiting.Where(l => origin[l] == next).OrderByDescending(l => l.Remaining))
                {
                    if (newLoad + l.Remaining > capacityScu && !(newLoad == 0 && l.Remaining > capacityScu)) continue;
                    picks.Add(l);
                    newLoad += l.Remaining;
                }
                if (drops.Count == 0 && picks.Count == 0) continue;

                var nb = new HashSet<CargoLine>(onBoard);
                nb.ExceptWith(drops);
                nb.UnionWith(picks);
                var nw = new HashSet<CargoLine>(waiting);
                nw.ExceptWith(picks);

                path.Add(new Visit(next, drops, picks, Effort(at, next), newLoad));
                Dfs(next, nb, nw, newLoad, cost + Effort(at, next));
                path.RemoveAt(path.Count - 1);
            }
        }

        Dfs(start, new HashSet<CargoLine>(aboard), new HashSet<CargoLine>(pending), used, 0);

        if (best is null)
        {
            plan.Warnings.Add("Couldn't find an order that satisfies capacity; check SCU amounts and ship capacity.");
            return plan;
        }
        if (nodes > NodeBudget)
            plan.Warnings.Add("Large contract stack: showing the best route found within the search limit.");

        foreach (var v in best)
        {
            var stop = new RouteStop { Location = v.Place.Name, Terminal = v.Place.Terminal, EffortFromPrevious = v.Effort, ScuAboardAfter = v.LoadAfter };
            stop.Actions.AddRange(v.Drops.Select(l => new RouteAction(Deliver, l.Commodity, l.Remaining, l.Id, l.ContractId)));
            stop.Actions.AddRange(v.Picks.Select(l => new RouteAction(PickUp, l.Commodity, l.Remaining, l.Id, l.ContractId)));
            plan.Stops.Add(stop);
            plan.PeakScu = Math.Max(plan.PeakScu, v.LoadAfter);
        }
        plan.TotalEffort = bestCost;
        return plan;
    }

    private static double Effort(Place a, Place b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a.Terminal is null || b.Terminal is null)
            return Names.Normalize(a.Name) == Names.Normalize(b.Name) ? 0 : 10;
        return TerminalDirectory.Effort(a.Terminal, b.Terminal);
    }

    private sealed class Place(string name, UexTerminal? terminal)
    {
        public string Name { get; } = name;
        public UexTerminal? Terminal { get; } = terminal;
    }

    private sealed record Visit(Place Place, List<CargoLine> Drops, List<CargoLine> Picks, double Effort, int LoadAfter);
}
