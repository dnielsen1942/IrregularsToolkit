using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mining;
using Irregulars.Core.Refinery;
using Irregulars.Core.State;
using Irregulars.Core.Trading;

namespace Irregulars.App.Features.Refinery;

public sealed partial class JobRow : ObservableObject
{
    public JobRow(RefineryJob job) => Job = job;

    public RefineryJob Job { get; private set; }
    public string Id => Job.Id;
    public string Location => string.IsNullOrWhiteSpace(Job.Location) ? "Unknown refinery" : Job.Location;
    public string Ores => Job.Summary;
    public string Detail => string.Join("  ·  ", new[]
    {
        Job.Method, Job.Cost is { } c ? $"cost {c:N0} aUEC" : null, Value, Job.Source == "OCR" ? "read from screen" : null
    }.Where(s => !string.IsNullOrEmpty(s)));
    public string ReadyText => Job.Collected
        ? $"Collected {Job.CollectedAt?.ToLocalTime():ddd d MMM HH:mm}"
        : $"Ready {Job.ReadyAt.ToLocalTime():ddd HH:mm}";

    public string? Value { get; set; }

    [ObservableProperty] private string _remaining = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _tone = "";
    [ObservableProperty] private bool _ready;

    public void Tick(DateTimeOffset now)
    {
        Ready = Job.IsReady(now);
        Progress = Job.Progress(now) * 100;
        var left = Job.Remaining(now);
        Remaining = Job.Collected ? "Collected" : Ready ? "READY" : Format(left);
        Tone = Job.Collected ? "dim" : Ready ? "good" : left.TotalMinutes <= 10 ? "warn" : "info";
    }

    public static string Format(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes:00}m"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m {t.Seconds:00}s"
        : $"{t.Minutes}m {t.Seconds:00}s";
}

/// <summary>
/// Refinery jobs: read a work order off the refinery terminal (OCR, since telemetry doesn't carry
/// refinery data) or type it in, then track it to completion. Saved to disk with an absolute ready
/// time, so countdowns are right after the app (or PC) has been closed.
/// </summary>
public sealed partial class RefineryViewModel : FeatureViewModel
{
    public const string JobsPurpose = "refinery.jobs";

    private readonly RefineryJobStore _store;
    private readonly OcrScheduler _ocr;
    private readonly GameState _state;
    private readonly MiningData _mining;
    private readonly PriceBook _prices;
    private readonly DataFiles _data;
    private RefineryDataFile _file;

    public RefineryViewModel(RefineryJobStore store, OcrScheduler ocr, GameState state, MiningData mining,
        PriceBook prices, DataFiles data, EventBus bus)
    {
        _store = store;
        _ocr = ocr;
        _state = state;
        _mining = mining;
        _prices = prices;
        _data = data;
        _file = data.Load<RefineryDataFile>(RefineryDataFile.File);

        Action onChanged = () => OnUi(Reload);
        store.Changed += onChanged;
        prices.Updated += onChanged;
        Action<string> onData = f => { if (f == RefineryDataFile.File) OnUi(() => { _file = data.Load<RefineryDataFile>(RefineryDataFile.File); OnPropertyChanged(nameof(Methods)); }); };
        data.Changed += onData;
        OnCleanup(() => { store.Changed -= onChanged; prices.Updated -= onChanged; data.Changed -= onData; });

        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose") == JobsPurpose, e => FillFromCapture(e.Get("text")));

        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), Ui);
        timer.Start();
        OnCleanup(timer.Stop);

        ResetForm();
        Reload();
    }

    public ObservableCollection<JobRow> Active { get; } = new();
    public ObservableCollection<JobRow> History { get; } = new();
    public IReadOnlyList<string> Methods => _file.Methods;

    [ObservableProperty] private string _summary = "";

    // ---- the add / edit form (filled by a capture, or typed) ----
    [ObservableProperty] private string _formLocation = "";
    [ObservableProperty] private string _formMethod = "";
    [ObservableProperty] private string _formOres = "";
    [ObservableProperty] private string _formTime = "";
    [ObservableProperty] private string _formCost = "";
    [ObservableProperty] private string _formNote = "";
    [ObservableProperty] private string _formNoteTone = "dim";
    [ObservableProperty] private string? _editingId;
    [ObservableProperty] private string? _rawText;
    private string _formSource = "Manual";

    public string FormTitle => EditingId is null ? "Add a job" : "Edit job";
    public string SaveText => EditingId is null ? "Start tracking" : "Save changes";
    partial void OnEditingIdChanged(string? value) { OnPropertyChanged(nameof(FormTitle)); OnPropertyChanged(nameof(SaveText)); }

    [RelayCommand] private Task Capture() => _ocr.TriggerAsync(JobsPurpose, offerSetup: true);

    private void FillFromCapture(string text)
    {
        RawText = text;
        var c = RefineryOcrParser.Parse(text, _mining.Current.Ores.Select(o => o.Name), _file.Methods);
        if (!c.HasAnything)
        {
            FormNote = "Nothing recognised in that capture. Check the region covers the work order (ores, method, time).";
            FormNoteTone = "warn";
            return;
        }
        EditingId = null;
        _formSource = "OCR";
        if (string.IsNullOrWhiteSpace(FormLocation)) FormLocation = _state.LocationDisplay is { Length: > 0 } l && l != "Unknown" ? l : "";
        if (c.Method is not null) FormMethod = c.Method;
        if (c.Ores.Count > 0) FormOres = string.Join(", ", c.Ores.Select(o => o.Scu is { } s ? $"{o.Name} {s.ToString("0.##", CultureInfo.InvariantCulture)}" : o.Name));
        if (c.TimeLeft is { } t) FormTime = JobRow.Format(t);
        if (c.Cost is { } cost) FormCost = cost.ToString("N0", CultureInfo.InvariantCulture);
        var missing = new List<string>();
        if (c.Ores.Count == 0) missing.Add("ores");
        if (c.TimeLeft is null) missing.Add("time");
        FormNote = (missing.Count == 0 ? "Read from screen. Check it, then start tracking." : $"Read from screen, but no {string.Join(" or ", missing)} found; fill that in.")
                   + (c.TimeLeft is not null && !c.TimeIsRemaining ? " The time read was the total processing time, counted from now." : "");
        FormNoteTone = missing.Count == 0 ? "good" : "warn";
    }

    [RelayCommand]
    private void SaveForm()
    {
        var time = RefineryOcrParser.Duration(FormTime);
        if (time is null)
        {
            FormNote = "Enter how long it takes or has left, e.g. \"2h 15m\" or \"01:45:00\".";
            FormNoteTone = "bad";
            return;
        }
        var ores = ParseOres(FormOres);
        double? cost = double.TryParse(FormCost.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var cv) ? cv : null;
        var now = DateTimeOffset.UtcNow;

        if (EditingId is { } id)
        {
            _store.Update(id, j =>
            {
                j.Location = FormLocation.Trim();
                j.Method = Blank(FormMethod);
                j.Ores = ores;
                j.Cost = cost;
                // Only move the timer if the time text was changed from what the job showed.
                var shown = JobRow.Format(j.Remaining(now));
                if (FormTime.Trim() != shown) j.ReadyAt = now + time.Value;
            });
            FormNote = "Saved.";
        }
        else
        {
            _store.Add(new RefineryJob
            {
                Location = FormLocation.Trim(),
                Method = Blank(FormMethod),
                Ores = ores,
                Cost = cost,
                StartedAt = now,
                ReadyAt = now + time.Value,
                Source = _formSource
            });
            FormNote = $"Tracking. Ready {(now + time.Value).ToLocalTime():ddd HH:mm}.";
        }
        FormNoteTone = "good";
        var note = FormNote;
        ResetForm();
        FormNote = note;
        FormNoteTone = "good";
    }

    [RelayCommand]
    private void ResetForm()
    {
        EditingId = null;
        _formSource = "Manual";
        FormLocation = "";
        FormMethod = "";
        FormOres = "";
        FormTime = "";
        FormCost = "";
        FormNote = "Capture a work order from the refinery terminal, or type one in.";
        FormNoteTone = "dim";
    }

    [RelayCommand]
    private void Edit(JobRow? row)
    {
        if (row is null) return;
        var j = row.Job;
        EditingId = j.Id;
        FormLocation = j.Location;
        FormMethod = j.Method ?? "";
        FormOres = string.Join(", ", j.Ores.Select(o => o.Scu is { } s ? $"{o.Name} {s.ToString("0.##", CultureInfo.InvariantCulture)}" : o.Name));
        FormTime = JobRow.Format(j.Remaining(DateTimeOffset.UtcNow));
        FormCost = j.Cost?.ToString("N0", CultureInfo.InvariantCulture) ?? "";
        FormNote = "Change the time to reset the countdown from now; leave it to keep it.";
        FormNoteTone = "dim";
    }

    [RelayCommand] private void Collect(JobRow? row) { if (row is not null) _store.MarkCollected(row.Id); }

    [RelayCommand]
    private void Delete(JobRow? row)
    {
        if (row is null) return;
        if (MessageBox.Show($"Stop tracking this job?\n\n{row.Location}: {row.Ores}", "Refinery",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            _store.Remove(row.Id);
    }

    [RelayCommand] private void ClearHistory() => _store.ClearHistory(TimeSpan.Zero);

    private void Reload()
    {
        _store.ClearHistory(TimeSpan.FromDays(Math.Max(1, _file.HistoryDays)));
        Active.Clear();
        History.Clear();
        foreach (var j in _store.Jobs.OrderBy(j => j.ReadyAt))
        {
            var row = new JobRow(j) { Value = Estimate(j) };
            (j.Collected ? History : Active).Add(row);
        }
        Tick();
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var r in Active) r.Tick(now);
        foreach (var r in History) r.Tick(now);
        var ready = Active.Count(r => r.Ready);
        var next = Active.Where(r => !r.Ready).Select(r => r.Job.ReadyAt).DefaultIfEmpty().Min();
        Summary = Active.Count == 0 ? "No jobs running."
            : $"{Active.Count} job(s) · {ready} ready" + (next != default ? $" · next in {JobRow.Format(next - now)}" : "");
    }

    /// <summary>Rough value of the refined yield at the best sell price UEX or your captures know.</summary>
    private string? Estimate(RefineryJob j)
    {
        double total = 0;
        var any = false;
        foreach (var o in j.Ores.Where(o => o.Scu is > 0))
        {
            var info = _mining.Ore(o.Name);
            var best = _prices.BestSells(info?.RefinedCommodity ?? o.Name).FirstOrDefault();
            if (best is null) continue;
            total += best.Sell * o.Scu!.Value;
            any = true;
        }
        return any ? $"≈ {total:N0} aUEC at best prices" : null;
    }

    private List<RefineryOre> ParseOres(string text)
    {
        var known = _mining.Current.Ores.Select(o => o.Name).ToList();
        var list = new List<RefineryOre>();
        foreach (var part in text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var m = System.Text.RegularExpressions.Regex.Match(part, @"^(?<n>.*?)\s*(?<q>\d+(?:\.\d+)?)?\s*(?:SCU)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var name = m.Groups["n"].Value.Trim();
            if (name.Length == 0) continue;
            name = known.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            double? scu = m.Groups["q"].Success ? double.Parse(m.Groups["q"].Value, CultureInfo.InvariantCulture) : null;
            list.Add(new RefineryOre { Name = name, Scu = scu });
        }
        return list;
    }

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
