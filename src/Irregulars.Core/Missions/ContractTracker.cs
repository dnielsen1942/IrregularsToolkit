using System.Text.RegularExpressions;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Missions;

public sealed class HaulingPatterns
{
    /// <summary>Regexes for "deliver" objectives. Groups: commodity, delivered, total, destination.</summary>
    public List<string> Deliver { get; set; } = new();

    /// <summary>Regexes for "pick up" objectives. Groups: commodity, origin, total (optional).</summary>
    public List<string> Pickup { get; set; } = new();
}

/// <summary>
/// Keeps the list of contracts from Game.log notifications (plus any added by hand),
/// and extracts cargo lines from hauling objectives. Persists between app runs because
/// contracts outlive a single Game.log.
/// </summary>
public sealed class ContractTracker
{
    public const string PatternsFile = "hauling_patterns.json";

    private readonly AppPaths _paths;
    private readonly DataFiles _data;
    private readonly object _gate = new();
    private List<Contract> _contracts = new();
    private Regex[] _deliver = Array.Empty<Regex>();
    private Regex[] _pickup = Array.Empty<Regex>();
    private Timer? _saveTimer;

    public ContractTracker(EventBus bus, AppPaths paths, DataFiles data)
    {
        _paths = paths;
        _data = data;
        LoadPatterns();
        data.Changed += f => { if (f.Equals(PatternsFile, StringComparison.OrdinalIgnoreCase)) LoadPatterns(); };
        Load();
        bus.Subscribe(Handled, Apply);
    }

    private static readonly string[] Handled =
    {
        EventTypes.ContractAccepted, EventTypes.ContractCompleted, EventTypes.ContractFailed,
        EventTypes.ContractAbandoned, EventTypes.ObjectiveAdded, EventTypes.ObjectiveCompleted,
        EventTypes.ObjectiveMarker
    };

    /// <summary>True for the event types this tracker reads (used to filter a log rescan).</summary>
    public static bool Handles(string type) => Handled.Contains(type);

    // Markers are logged a moment before "Contract Accepted"; hold them until the contract exists.
    private readonly Dictionary<string, (string? Generator, HashSet<string> Ids)> _pendingMarkers = new();
    // The contract the game last logged anything for: objectives without a MissionId belong to it.
    private string? _lastMissionId;
    // Last tracked-contract objective seen from telemetry, so each new one is read once.
    private string? _lastTracked;

    public event Action? Changed;

    /// <summary>Every contract still kept, except ones the user removed.</summary>
    public IReadOnlyList<Contract> All
    {
        get { lock (_gate) return _contracts.Where(c => !c.Dismissed).ToList(); }
    }

    public IReadOnlyList<Contract> Active => All.Where(c => c.Status == ContractStatus.Active).ToList();

    public IReadOnlyList<CargoLine> ActiveCargo =>
        Active.SelectMany(c => c.Cargo).Where(l => !l.Done).ToList();

    public Contract AddManual(string title)
    {
        var c = new Contract { Title = title, Manual = true };
        lock (_gate) _contracts.Add(c);
        Touch();
        return c;
    }

    public void Remove(Contract c)
    {
        lock (_gate)
        {
            if (c.Manual) _contracts.Remove(c);
            else
            {
                // Keep it hidden so rescanning Game.log doesn't add it again; dropped after a week like any ended contract.
                c.Dismissed = true;
                if (c.Status == ContractStatus.Active) c.Status = ContractStatus.Abandoned;
                c.Ended ??= DateTimeOffset.Now;
            }
        }
        Touch();
    }

    public void SetStatus(Contract c, ContractStatus status)
    {
        c.Status = status;
        c.Ended = status == ContractStatus.Active ? null : DateTimeOffset.Now;
        Touch();
    }

    /// <summary>Call after editing contracts or cargo lines from the UI.</summary>
    public void Touch()
    {
        Changed?.Invoke();
        lock (_gate)
        {
            _saveTimer?.Dispose();
            _saveTimer = new Timer(_ => Save(), null, 500, Timeout.Infinite);
        }
    }

    public void Apply(TelemetryEvent e)
    {
        if (ApplyCore(e)) Touch();
    }

    /// <summary>Applies one event; returns true if anything changed.</summary>
    private bool ApplyCore(TelemetryEvent e)
    {
        var missionId = e.Get("missionId");
        if (missionId.Length > 0) _lastMissionId = missionId;
        switch (e.Type)
        {
            case EventTypes.ContractAccepted:
            {
                var title = e.Get("title");
                lock (_gate)
                {
                    // Same mission id in any state (even ended or removed) = already known; a rescan must not revive it.
                    if (missionId.Length > 0 && _contracts.Any(c => c.Id == missionId)) return false;
                    if (missionId.Length == 0 && Find("", title, activeOnly: true) is not null) return false;
                    var c = new Contract
                    {
                        Id = missionId.Length > 0 ? missionId : Guid.NewGuid().ToString("N"),
                        Title = title,
                        Accepted = e.Timestamp
                    };
                    if (_pendingMarkers.Remove(missionId, out var pending))
                    {
                        c.Generator = pending.Generator;
                        c.Markers.AddRange(pending.Ids);
                    }
                    _contracts.Add(c);
                }
                break;
            }
            case EventTypes.ObjectiveMarker:
            {
                var oid = e.Get("objectiveId");
                if (missionId.Length == 0 || oid.Length == 0) return false;
                var generator = e.Get("generator");
                lock (_gate)
                {
                    var c = _contracts.LastOrDefault(x => x.Id == missionId);
                    if (c is null)
                    {
                        if (!_pendingMarkers.TryGetValue(missionId, out var p))
                            _pendingMarkers[missionId] = p = (generator.Length > 0 ? generator : null, new HashSet<string>());
                        p.Ids.Add(oid);
                        return false;
                    }
                    var changed = false;
                    if (c.Generator is null && generator.Length > 0) { c.Generator = generator; changed = true; }
                    if (!c.Markers.Contains(oid)) { c.Markers.Add(oid); changed = true; }
                    return changed;
                }
            }
            case EventTypes.ContractCompleted:
            case EventTypes.ContractFailed:
            case EventTypes.ContractAbandoned:
            {
                lock (_gate)
                {
                    var c = Find(missionId, e.Get("title"), activeOnly: true);
                    if (c is null) return false;
                    c.Status = e.Type switch
                    {
                        EventTypes.ContractCompleted => ContractStatus.Completed,
                        EventTypes.ContractFailed => ContractStatus.Failed,
                        _ => ContractStatus.Abandoned
                    };
                    c.Ended = e.Timestamp;
                    if (c.Status == ContractStatus.Completed)
                        foreach (var l in c.Cargo) l.Delivered = l.Scu;
                }
                break;
            }
            case EventTypes.ObjectiveAdded:
            case EventTypes.ObjectiveCompleted:
            {
                lock (_gate)
                {
                    // With a mission id: that contract only. Without one (the game sometimes splits the line and
                    // drops it): the contract the game last logged for, not simply the newest one.
                    var c = missionId.Length > 0
                        ? Find(missionId, null, activeOnly: true)
                        : Find(_lastMissionId ?? "", null, activeOnly: true) ?? _contracts.LastOrDefault(x => x.Status == ContractStatus.Active && !x.Dismissed);
                    if (c is null) return false;
                    var text = e.Get("text");
                    var oid = e.Get("objectiveId");
                    UpsertObjective(c, text, e.Type == EventTypes.ObjectiveCompleted, e.Timestamp);
                    ParseCargo(c, text, e.Type == EventTypes.ObjectiveCompleted, oid.Length > 0 ? oid : null);
                }
                break;
            }
            default:
                return false;
        }
        return true;
    }

    /// <summary>
    /// The 5.0 telemetry's tracked contract: its current objective is read like a logged one, so a contract
    /// whose objectives Game.log skipped fills in once you track it in the mobiGlas.
    /// </summary>
    public void ApplyTracked(Telemetry.Live.LiveContract? tracked)
    {
        if (tracked?.CurrentObjective is not { Length: > 0 } text) return;
        var key = tracked.Title + "|" + text;
        if (key == _lastTracked) return;
        _lastTracked = key;
        lock (_gate)
        {
            var n = Names.Normalize(tracked.Title);
            // Several active contracts can share a title: prefer the one still missing cargo details.
            var matches = _contracts.Where(c => c.Status == ContractStatus.Active && !c.Dismissed && Names.Normalize(c.Title) == n).ToList();
            var c = matches.FirstOrDefault(m => !m.HasRoutableCargo) ?? matches.LastOrDefault();
            if (c is null) return;
            UpsertObjective(c, text, false, DateTimeOffset.Now);
            ParseCargo(c, text, false, null);
        }
        Touch();
    }

    /// <summary>
    /// Re-applies contract events read again from Game.log files (oldest first). Known contracts are matched
    /// by mission id, so nothing is doubled and removed or finished contracts stay that way.
    /// </summary>
    public RescanResult Rescan(IEnumerable<TelemetryEvent> events)
    {
        int before, linesBefore;
        lock (_gate)
        {
            before = _contracts.Count;
            linesBefore = _contracts.Sum(c => c.Cargo.Count);
        }
        var seen = 0;
        var saved = _lastMissionId;
        _lastMissionId = null;
        foreach (var e in events)
        {
            if (!Handles(e.Type)) continue;
            seen++;
            ApplyCore(e);
        }
        _lastMissionId = saved ?? _lastMissionId;
        int added, lines;
        lock (_gate)
        {
            added = _contracts.Count - before;
            lines = _contracts.Sum(c => c.Cargo.Count) - linesBefore;
        }
        Touch();
        return new RescanResult(seen, added, lines);
    }

    private Contract? Find(string missionId, string? title, bool activeOnly)
    {
        IEnumerable<Contract> q = _contracts;
        if (activeOnly) q = q.Where(c => c.Status == ContractStatus.Active);
        if (missionId.Length > 0)
        {
            var byId = q.LastOrDefault(c => c.Id == missionId);
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            var n = Names.Normalize(title);
            return q.LastOrDefault(c => Names.Normalize(c.Title) == n);
        }
        return null;
    }

    private static readonly Regex Digits = new(@"\d+", RegexOptions.Compiled);

    private static void UpsertObjective(Contract c, string text, bool completed, DateTimeOffset ts)
    {
        // "Deliver 3/22 SCU..." and "Deliver 4/22 SCU..." are the same objective.
        var key = Digits.Replace(text, "#");
        var o = c.Objectives.FirstOrDefault(x => Digits.Replace(x.Text, "#") == key);
        if (o is null) c.Objectives.Add(new Objective { Text = text, Completed = completed, Time = ts });
        else
        {
            o.Text = text;
            o.Completed |= completed;
            o.Time = ts;
        }
    }

    private void ParseCargo(Contract c, string text, bool completed, string? objectiveId)
    {
        foreach (var rx in _deliver)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var commodity = m.Groups["commodity"].Value.Trim();
            var dest = m.Groups["destination"].Value.Trim();
            int.TryParse(m.Groups["total"].Value, out var total);
            int.TryParse(m.Groups["delivered"].Value, out var delivered);

            // The game can list two identical-looking drop-offs ("Deliver 0/32 SCU of Hydrogen to Pyro System"
            // twice, for two stations); the objective id keeps them apart.
            bool SameGoods(CargoLine l) =>
                l.Commodity.Equals(commodity, StringComparison.OrdinalIgnoreCase) &&
                (l.Destination.Length == 0 || l.Destination.Equals(dest, StringComparison.OrdinalIgnoreCase));
            var line = (objectiveId is null ? null : c.Cargo.FirstOrDefault(l => l.ObjectiveId == objectiveId))
                       ?? c.Cargo.FirstOrDefault(l => SameGoods(l) && (objectiveId is null || l.ObjectiveId is null))
                       ?? AddLine(c, commodity);
            line.ObjectiveId ??= objectiveId;
            line.Destination = dest;
            if (total > 0) line.Scu = total;
            line.Delivered = completed && total > 0 ? total : Math.Max(line.Delivered, delivered);
            if (delivered > 0) line.Loaded = true;
            return;
        }

        foreach (var rx in _pickup)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var commodity = m.Groups["commodity"].Value.Trim();
            var origin = m.Groups["origin"].Value.Trim();
            // The same pick-up shows up again when it's completed: update that row (same commodity
            // and origin), else fill a row that has no origin yet, and only then add one.
            bool Same(CargoLine l) => l.Commodity.Equals(commodity, StringComparison.OrdinalIgnoreCase);
            var line = c.Cargo.FirstOrDefault(l => Same(l) && string.Equals(l.Origin, origin, StringComparison.OrdinalIgnoreCase))
                       ?? c.Cargo.FirstOrDefault(l => Same(l) && string.IsNullOrEmpty(l.Origin))
                       ?? AddLine(c, commodity);
            line.Origin = origin;
            if (int.TryParse(m.Groups["total"].Value, out var t) && t > 0 && line.Scu == 0) line.Scu = t;
            if (completed) line.Loaded = true;
            return;
        }
    }

    public sealed record RescanResult(int EventsRead, int ContractsAdded, int LinesAdded);

    private static CargoLine AddLine(Contract c, string commodity)
    {
        var l = new CargoLine { ContractId = c.Id, Commodity = commodity };
        c.Cargo.Add(l);
        return l;
    }

    private void LoadPatterns()
    {
        var p = _data.Load<HaulingPatterns>(PatternsFile);
        _deliver = Compile(p.Deliver);
        _pickup = Compile(p.Pickup);
    }

    private static Regex[] Compile(IEnumerable<string> patterns)
    {
        var list = new List<Regex>();
        foreach (var s in patterns)
        {
            try { list.Add(new Regex(s, RegexOptions.IgnoreCase | RegexOptions.Compiled)); }
            catch (ArgumentException ex) { Log.Warn($"Bad hauling pattern '{s}': {ex.Message}"); }
        }
        return list.ToArray();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_paths.ContractsFile)) return;
            var list = Json.Read<List<Contract>>(_paths.ContractsFile) ?? new();
            // Keep finished contracts for a week so the journal/ledger can still see them.
            var cutoff = DateTimeOffset.Now.AddDays(-7);
            _contracts = list.Where(c => c.Status == ContractStatus.Active || (c.Ended ?? c.Accepted) > cutoff).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Could not read contracts.json", ex);
        }
    }

    private void Save()
    {
        try
        {
            List<Contract> copy;
            lock (_gate) copy = _contracts.ToList();
            Json.Write(_paths.ContractsFile, copy);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save contracts.json", ex);
        }
    }
}
