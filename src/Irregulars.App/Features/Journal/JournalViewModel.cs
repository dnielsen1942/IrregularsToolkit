using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.Core.Events;
using Irregulars.Core.Storage;
using Microsoft.Win32;

namespace Irregulars.App.Features.Journal;

public sealed record EventRow(string Time, string Category, string Type, string Summary, string Source, string Fields);

/// <summary>One slice of the income or expense bar.</summary>
public sealed record CategorySlice(string Name, double Percent, string Tone, string Amount);

public sealed partial class JournalViewModel : FeatureViewModel
{
    private const string AllCategories = "All";
    private readonly Database _db;

    public JournalViewModel(Database db, JournalRecorder recorder, PayoutRecorder payouts)
    {
        _db = db;
        var reloadEvents = Debounced(LoadEvents, 500);
        var reloadLedger = Debounced(LoadLedger, 500);
        recorder.Written += reloadEvents;
        recorder.LedgerChanged += reloadLedger;
        payouts.LedgerChanged += reloadLedger;
        OnCleanup(() =>
        {
            recorder.Written -= reloadEvents;
            recorder.LedgerChanged -= reloadLedger;
            payouts.LedgerChanged -= reloadLedger;
        });
        LoadEvents();
        LoadLedger();
    }

    public IReadOnlyList<string> Categories { get; } =
        new[] { AllCategories }.Concat(Enum.GetNames<EventCategory>()).ToList();

    public IReadOnlyList<string> Periods { get; } = new[] { "Today", "Last 7 days", "Last 30 days", "All time" };
    public IReadOnlyList<LedgerKind> Kinds { get; } = Enum.GetValues<LedgerKind>();

    public ObservableCollection<EventRow> Events { get; } = new();
    public ObservableCollection<LedgerEntry> Ledger { get; } = new();
    public ObservableCollection<CategorySlice> IncomeSlices { get; } = new();
    public ObservableCollection<CategorySlice> ExpenseSlices { get; } = new();
    [ObservableProperty] private double _incomeShare;
    [ObservableProperty] private double _expenseShare;
    public IReadOnlyList<string> LedgerCategories { get; } = new[] { "Contract", "Trading", "Mining", "Salvage", "Bounty", "Repairs & fuel", "Shopping", "Fines", "Other" };

    /// <summary>Called by the view after a row's Category or Description was edited in the table.</summary>
    public void SaveEntry(LedgerEntry e)
    {
        e.Category = string.IsNullOrWhiteSpace(e.Category) ? "Other" : e.Category.Trim();
        e.Description = e.Description?.Trim() ?? "";
        _db.UpdateLedger(e);
        Summarize(Ledger.ToList());
    }

    [ObservableProperty] private string _category = AllCategories;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _period = "Today";
    [ObservableProperty] private EventRow? _selectedEvent;
    [ObservableProperty] private string _eventCount = "";

    [ObservableProperty] private string _ledgerPeriod = "Last 7 days";
    [ObservableProperty] private string _income = "0";
    [ObservableProperty] private string _expenses = "0";
    [ObservableProperty] private string _net = "0";
    [ObservableProperty] private string _netTone = "";
    [ObservableProperty] private LedgerEntry? _selectedEntry;

    [ObservableProperty] private LedgerKind _newKind = LedgerKind.Income;
    [ObservableProperty] private string _newAmount = "";
    [ObservableProperty] private string _newCategory = "Contract";
    [ObservableProperty] private string _newDescription = "";

    partial void OnCategoryChanged(string value) => LoadEvents();
    partial void OnPeriodChanged(string value) => LoadEvents();
    partial void OnSearchChanged(string value) => LoadEvents();
    partial void OnLedgerPeriodChanged(string value) => LoadLedger();

    private static DateTimeOffset? Since(string period) => period switch
    {
        "Today" => DateTimeOffset.Now.Date,
        "Last 7 days" => DateTimeOffset.Now.AddDays(-7),
        "Last 30 days" => DateTimeOffset.Now.AddDays(-30),
        _ => null
    };

    private void LoadEvents()
    {
        var rows = _db.QueryEvents(Since(Period), Category == AllCategories ? null : Category, Search, 3000);
        Events.Clear();
        foreach (var e in rows)
            Events.Add(new EventRow(e.Time.ToString("MM-dd HH:mm:ss"), e.Category, e.Type,
                e.Summary.Length > 0 ? e.Summary : e.Type, e.Source, e.FieldsJson));
        EventCount = rows.Count >= 3000 ? "Showing newest 3,000" : $"{rows.Count:N0} events";
    }

    private void LoadLedger()
    {
        var rows = _db.QueryLedger(Since(LedgerPeriod));
        Ledger.Clear();
        foreach (var r in rows) Ledger.Add(r);
        Summarize(rows);
    }

    private void Summarize(List<LedgerEntry> rows)
    {
        var inc = rows.Where(r => r.Kind == LedgerKind.Income).Sum(r => r.Amount);
        var exp = rows.Where(r => r.Kind == LedgerKind.Expense).Sum(r => r.Amount);
        Income = inc.ToString("N0");
        Expenses = exp.ToString("N0");
        Net = (inc - exp).ToString("N0");
        NetTone = inc - exp >= 0 ? "good" : "bad";
        var biggest = Math.Max(inc, exp);
        IncomeShare = biggest == 0 ? 0 : (double)(inc / biggest * 100);
        ExpenseShare = biggest == 0 ? 0 : (double)(exp / biggest * 100);
        Slices(IncomeSlices, rows.Where(r => r.Kind == LedgerKind.Income).ToList(), inc);
        Slices(ExpenseSlices, rows.Where(r => r.Kind == LedgerKind.Expense).ToList(), exp);
    }

    private static void Slices(ObservableCollection<CategorySlice> into, List<LedgerEntry> rows, decimal total)
    {
        into.Clear();
        if (total <= 0) return;
        var i = 0;
        foreach (var g in rows.GroupBy(r => r.Category).OrderByDescending(g => g.Sum(r => r.Amount)))
        {
            var sum = g.Sum(r => r.Amount);
            into.Add(new CategorySlice(g.Key, (double)(sum / total * 100), Irregulars.App.Controls.StackedBar.Palette[i++ % Irregulars.App.Controls.StackedBar.Palette.Length], sum.ToString("N0")));
        }
    }

    [RelayCommand]
    private void AddEntry()
    {
        if (!decimal.TryParse(NewAmount.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return;
        _db.AddLedger(new LedgerEntry
        {
            Kind = NewKind,
            Amount = amount,
            Category = string.IsNullOrWhiteSpace(NewCategory) ? "Other" : NewCategory.Trim(),
            Description = NewDescription.Trim(),
            Source = "manual"
        });
        NewAmount = "";
        NewDescription = "";
        LoadLedger();
    }

    [RelayCommand]
    private void DeleteEntry()
    {
        if (SelectedEntry is null) return;
        _db.DeleteLedger(SelectedEntry.Id);
        LoadLedger();
    }

    [RelayCommand]
    private void ExportEvents() => Export("journal.csv", "Time,Category,Type,Summary,Source",
        Events.Select(e => new[] { e.Time, e.Category, e.Type, e.Summary, e.Source }));

    [RelayCommand]
    private void ExportLedger() => Export("ledger.csv", "Time,Kind,Amount,Category,Description,Source",
        Ledger.Select(l => new[]
        {
            l.Time.ToString("yyyy-MM-dd HH:mm"), l.Kind.ToString(), l.Amount.ToString(CultureInfo.InvariantCulture),
            l.Category, l.Description, l.Source
        }));

    private static void Export(string defaultName, string header, IEnumerable<string[]> rows)
    {
        var dlg = new SaveFileDialog { FileName = defaultName, Filter = "CSV files|*.csv" };
        if (dlg.ShowDialog() != true) return;
        var sb = new StringBuilder().AppendLine(header);
        foreach (var r in rows)
            sb.AppendLine(string.Join(',', r.Select(v => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"")));
        File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
    }

    [RelayCommand] private void Reload()
    {
        LoadEvents();
        LoadLedger();
    }
}
