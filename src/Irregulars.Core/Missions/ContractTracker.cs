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
        bus.Subscribe(new[]
        {
            EventTypes.ContractAccepted, EventTypes.ContractCompleted, EventTypes.ContractFailed,
            EventTypes.ContractAbandoned, EventTypes.ObjectiveAdded, EventTypes.ObjectiveCompleted
        }, Apply);
    }

    public event Action? Changed;

    public IReadOnlyList<Contract> All
    {
        get { lock (_gate) return _contracts.ToList(); }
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
        lock (_gate) _contracts.Remove(c);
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
        var missionId = e.Get("missionId");
        switch (e.Type)
        {
            case EventTypes.ContractAccepted:
            {
                var title = e.Get("title");
                lock (_gate)
                {
                    var existing = Find(missionId, title, activeOnly: true);
                    if (existing is null)
                        _contracts.Add(new Contract
                        {
                            Id = missionId.Length > 0 ? missionId : Guid.NewGuid().ToString("N"),
                            Title = title,
                            Accepted = e.Timestamp
                        });
                }
                break;
            }
            case EventTypes.ContractCompleted:
            case EventTypes.ContractFailed:
            case EventTypes.ContractAbandoned:
            {
                lock (_gate)
                {
                    var c = Find(missionId, e.Get("title"), activeOnly: true);
                    if (c is null) return;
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
                    var c = Find(missionId, null, activeOnly: true)
                            ?? _contracts.LastOrDefault(x => x.Status == ContractStatus.Active);
                    if (c is null) return;
                    var text = e.Get("text");
                    UpsertObjective(c, text, e.Type == EventTypes.ObjectiveCompleted, e.Timestamp);
                    ParseCargo(c, text, e.Type == EventTypes.ObjectiveCompleted);
                }
                break;
            }
            default:
                return;
        }
        Touch();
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

    private void ParseCargo(Contract c, string text, bool completed)
    {
        foreach (var rx in _deliver)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var commodity = m.Groups["commodity"].Value.Trim();
            var dest = m.Groups["destination"].Value.Trim();
            int.TryParse(m.Groups["total"].Value, out var total);
            int.TryParse(m.Groups["delivered"].Value, out var delivered);

            var line = c.Cargo.FirstOrDefault(l =>
                           l.Commodity.Equals(commodity, StringComparison.OrdinalIgnoreCase) &&
                           (l.Destination.Length == 0 || l.Destination.Equals(dest, StringComparison.OrdinalIgnoreCase)))
                       ?? AddLine(c, commodity);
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
