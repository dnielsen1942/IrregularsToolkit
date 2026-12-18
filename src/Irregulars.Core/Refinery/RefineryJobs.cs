using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Refinery;

public sealed class RefineryOre
{
    public string Name { get; set; } = "";
    /// <summary>Refined yield in SCU, if known.</summary>
    public double? Scu { get; set; }
}

/// <summary>
/// One refinery work order. Times are stored as absolute UTC instants, so the countdown is right
/// however long the app was closed (refinery jobs run in real time, online or not).
/// </summary>
public sealed class RefineryJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Location { get; set; } = "";
    public string? Method { get; set; }
    public List<RefineryOre> Ores { get; set; } = new();
    public double? Cost { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ReadyAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Collected { get; set; }
    public DateTimeOffset? CollectedAt { get; set; }
    /// <summary>Set once the "ready" alert has fired, so it fires once even across restarts.</summary>
    public bool Notified { get; set; }
    public string Source { get; set; } = "Manual";
    public string? Notes { get; set; }

    public bool IsReady(DateTimeOffset now) => now >= ReadyAt;
    public TimeSpan Remaining(DateTimeOffset now) => ReadyAt > now ? ReadyAt - now : TimeSpan.Zero;

    public double Progress(DateTimeOffset now)
    {
        var total = (ReadyAt - StartedAt).TotalSeconds;
        return total <= 0 ? 1 : Math.Clamp((now - StartedAt).TotalSeconds / total, 0, 1);
    }

    public string Summary => Ores.Count == 0 ? "(no ores listed)" :
        string.Join(", ", Ores.Select(o => o.Scu is { } s ? $"{o.Name} {s:0.##} SCU" : o.Name));
}

/// <summary>
/// Refinery jobs, saved to %APPDATA%\IrregularsToolkit\refinery_jobs.json after every change.
/// Raises a "RefineryJobReady" event once per job when its time is up (including jobs that finished
/// while the app was closed, on the next start).
/// </summary>
public sealed class RefineryJobStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _file;
    private readonly EventBus? _bus;
    private readonly object _gate = new();
    private readonly Timer? _timer;
    private List<RefineryJob> _jobs = new();

    public RefineryJobStore(AppPaths paths, EventBus bus) : this(Path.Combine(paths.Root, "refinery_jobs.json"), bus, startTimer: true) { }

    internal RefineryJobStore(string file, EventBus? bus, bool startTimer)
    {
        _file = file;
        _bus = bus;
        Load();
        if (startTimer) _timer = new Timer(_ => CheckReady(DateTimeOffset.UtcNow), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
    }

    public event Action? Changed;

    public IReadOnlyList<RefineryJob> Jobs
    {
        get { lock (_gate) return _jobs.ToList(); }
    }

    public IReadOnlyList<RefineryJob> Active => Jobs.Where(j => !j.Collected).OrderBy(j => j.ReadyAt).ToList();

    public void Add(RefineryJob job)
    {
        lock (_gate) _jobs.Add(job);
        Save();
        _bus?.Publish(TelemetryEvent.Create(EventTypes.RefineryJobStarted, EventCategory.Mining, job.Source,
            new Dictionary<string, string> { ["location"] = job.Location, ["ores"] = job.Summary, ["readyAt"] = job.ReadyAt.ToString("O") },
            $"Refinery job at {job.Location}: {job.Summary}, ready {job.ReadyAt.ToLocalTime():ddd HH:mm}"));
    }

    /// <summary>Apply a change to one job and save. Changing ReadyAt re-arms its alert.</summary>
    public void Update(string id, Action<RefineryJob> change)
    {
        lock (_gate)
        {
            var j = _jobs.FirstOrDefault(x => x.Id == id);
            if (j is null) return;
            var ready = j.ReadyAt;
            change(j);
            if (j.ReadyAt != ready && j.ReadyAt > DateTimeOffset.UtcNow) j.Notified = false;
        }
        Save();
    }

    public void MarkCollected(string id) => Update(id, j => { j.Collected = true; j.CollectedAt = DateTimeOffset.UtcNow; j.Notified = true; });

    public void Remove(string id)
    {
        lock (_gate) _jobs.RemoveAll(j => j.Id == id);
        Save();
    }

    /// <summary>Removes collected jobs older than the given age.</summary>
    public void ClearHistory(TimeSpan olderThan)
    {
        var cutoff = DateTimeOffset.UtcNow - olderThan;
        int removed;
        lock (_gate) removed = _jobs.RemoveAll(j => j.Collected && (j.CollectedAt ?? j.ReadyAt) <= cutoff);
        if (removed > 0) Save(); // no save, no Changed event, when there's nothing to clear
    }

    internal void CheckReady(DateTimeOffset now)
    {
        List<RefineryJob> due;
        lock (_gate)
        {
            due = _jobs.Where(j => !j.Collected && !j.Notified && j.IsReady(now)).ToList();
            foreach (var j in due) j.Notified = true;
        }
        if (due.Count == 0) return;
        Save();
        foreach (var j in due)
            _bus?.Publish(TelemetryEvent.Create(EventTypes.RefineryJobReady, EventCategory.Mining, "Refinery",
                new Dictionary<string, string> { ["location"] = j.Location, ["ores"] = j.Summary, ["id"] = j.Id },
                $"Refinery job ready at {j.Location}: {j.Summary}"));
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
                _jobs = JsonSerializer.Deserialize<List<RefineryJob>>(File.ReadAllText(_file), Json) ?? new();
        }
        catch (Exception ex)
        {
            // Keep the unreadable file for inspection rather than overwriting it.
            Log.Error("Refinery jobs file couldn't be read; starting empty", ex);
            try { File.Copy(_file, _file + ".bad", overwrite: true); } catch { }
            _jobs = new();
        }
    }

    private void Save()
    {
        string json;
        lock (_gate) json = JsonSerializer.Serialize(_jobs, Json);
        try
        {
            // Write to a temp file and swap it in, so a crash mid-write can't lose every job.
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving refinery jobs failed", ex);
        }
        Changed?.Invoke();
    }

    public void Dispose() => _timer?.Dispose();
}

/// <summary>What one OCR capture of a refinery work order looked like.</summary>
public sealed record RefineryCapture(
    IReadOnlyList<RefineryOre> Ores,
    string? Method,
    double? Cost,
    TimeSpan? TimeLeft,
    bool TimeIsRemaining,
    string RawText)
{
    public bool HasAnything => Ores.Count > 0 || TimeLeft is not null || Method is not null;
}

/// <summary>
/// Pulls a work order out of OCR text from the refinery terminal: ores (matched against the known ore
/// list, with any SCU figure near them), refining method, cost, and the processing time or time left.
/// Tolerant by design: the layout differs between patches, so everything it finds is shown for checking
/// before it's saved.
/// </summary>
public static partial class RefineryOcrParser
{
    public static RefineryCapture Parse(string text, IEnumerable<string> knownOres, IEnumerable<string> knownMethods)
    {
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var ores = new List<RefineryOre>();
        var oreNames = knownOres.Where(o => o.Length >= 3).OrderByDescending(o => o.Length).ToList();

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var ore = oreNames.FirstOrDefault(o => Regex.IsMatch(line, $@"\b{Regex.Escape(o)}\b", RegexOptions.IgnoreCase));
            if (ore is null || ores.Any(o => o.Name == ore)) continue;
            // "(Raw)"/"Ore" lines are inputs; prefer the figure on the same or next line.
            var scu = Scu(line) ?? (i + 1 < lines.Length && !oreNames.Any(o => lines[i + 1].Contains(o, StringComparison.OrdinalIgnoreCase)) ? Scu(lines[i + 1]) : null);
            ores.Add(new RefineryOre { Name = ore, Scu = scu });
        }

        var method = knownMethods.FirstOrDefault(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))
                     ?? knownMethods.FirstOrDefault(m => text.Contains(m.Split(' ')[0], StringComparison.OrdinalIgnoreCase));

        // Time: prefer a line that says remaining/left; otherwise processing/total time.
        TimeSpan? time = null;
        var remaining = false;
        foreach (var line in lines.OrderByDescending(l => RemainingRx().IsMatch(l)).ThenByDescending(l => ProcessingRx().IsMatch(l)))
        {
            if (Duration(line) is not { } d) continue;
            time = d;
            remaining = RemainingRx().IsMatch(line);
            break;
        }

        double? cost = null;
        foreach (var line in lines)
        {
            var m = CostRx().Match(line);
            if (!m.Success) continue;
            if (double.TryParse(m.Groups["v"].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                cost = v;
                if (line.Contains("cost", StringComparison.OrdinalIgnoreCase)) break; // a labelled cost wins
            }
        }

        return new RefineryCapture(ores, method, cost, time, remaining, text);
    }

    /// <summary>"2h 15m", "1d 3h", "45m 10s", "01:23:45", "23:45" (mm:ss only if under an hour is implied).</summary>
    public static TimeSpan? Duration(string line)
    {
        var hms = ClockRx().Match(line);
        if (hms.Success)
        {
            var h = int.Parse(hms.Groups["h"].Value, CultureInfo.InvariantCulture);
            var m = int.Parse(hms.Groups["m"].Value, CultureInfo.InvariantCulture);
            var s = hms.Groups["s"].Success ? int.Parse(hms.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
            if (m < 60 && s < 60) return new TimeSpan(h, m, s);
        }

        var total = TimeSpan.Zero;
        var any = false;
        foreach (Match p in UnitRx().Matches(line))
        {
            var v = double.Parse(p.Groups["v"].Value, CultureInfo.InvariantCulture);
            total += char.ToLowerInvariant(p.Groups["u"].Value[0]) switch
            {
                'd' => TimeSpan.FromDays(v),
                'h' => TimeSpan.FromHours(v),
                'm' => TimeSpan.FromMinutes(v),
                _ => TimeSpan.FromSeconds(v)
            };
            any = true;
        }
        return any && total > TimeSpan.Zero ? total : null;
    }

    private static double? Scu(string line)
    {
        var m = ScuRx().Match(line);
        if (!m.Success || !double.TryParse(m.Groups["v"].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        return m.Groups["u"].Value.StartsWith("c", StringComparison.OrdinalIgnoreCase) ? v / 100 : v; // cSCU = 1/100 SCU
    }

    [GeneratedRegex(@"\b(remaining|left|ready in|time to completion|completes in)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RemainingRx();

    [GeneratedRegex(@"\b(processing|total time|duration|refining time)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessingRx();

    [GeneratedRegex(@"\b(?<h>\d{1,3}):(?<m>\d{2})(?::(?<s>\d{2}))?\b")]
    private static partial Regex ClockRx();

    [GeneratedRegex(@"(?<v>\d+(?:\.\d+)?)\s*(?<u>d(?:ays?)?|h(?:ours?|rs?)?|m(?:in(?:utes?|s)?)?|s(?:ec(?:onds?|s)?)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnitRx();

    [GeneratedRegex(@"(?<v>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?<u>c?SCU)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ScuRx();

    [GeneratedRegex(@"(?:¤|aUEC|UEC|cost)\D{0,6}(?<v>\d{1,3}(?:,\d{3})+|\d+)|(?<v>\d{1,3}(?:,\d{3})+|\d+)\s*(?:a?UEC|¤)", RegexOptions.IgnoreCase)]
    private static partial Regex CostRx();
}

/// <summary>data/refinery.json.</summary>
public sealed class RefineryDataFile
{
    public const string File = "refinery.json";
    public List<string> Methods { get; set; } = new();
    public int HistoryDays { get; set; } = 14;
}