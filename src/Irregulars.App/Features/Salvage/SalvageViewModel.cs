using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Events;
using Irregulars.Core.External;
using Irregulars.Core.Mining;
using Irregulars.Core.Missions;
using Irregulars.Core.State;
using Irregulars.Core.Trading;

namespace Irregulars.App.Features.Salvage;

public sealed record MaterialRow(string Material, string BestPrice, string Where, string HoldValue);
public sealed record SalvageContractRow(string Title, string Objectives, string Accepted);

public sealed partial class SalvageViewModel : FeatureViewModel
{
    public const string ScanPurpose = "salvage.scan";

    // UEX commodity names for salvage outputs.
    private static readonly string[] Materials = { "Recycled Material Composite", "Construction Materials", "Scrap" };

    private readonly SignatureClassifier _classifier;
    private readonly PriceBook _prices;
    private readonly ContractTracker _contracts;
    private readonly ShipCatalog _ships;
    private readonly ActiveShip _active;
    private readonly OcrScheduler _ocr;

    public SalvageViewModel(SignatureClassifier classifier, PriceBook prices, ContractTracker contracts,
        ShipCatalog ships, ActiveShip active, OcrScheduler ocr, EventBus bus)
    {
        _classifier = classifier;
        _prices = prices;
        _contracts = contracts;
        _ships = ships;
        _active = active;
        _ocr = ocr;

        var refresh = Debounced(Refresh);
        prices.Updated += refresh;
        contracts.Changed += refresh;
        active.Changed += refresh;
        OnCleanup(() =>
        {
            prices.Updated -= refresh;
            contracts.Changed -= refresh;
            active.Changed -= refresh;
        });
        Listen(bus, e => e.Type == EventTypes.OcrRead && e.Get("purpose") == ScanPurpose, e => Analyse(e.Get("text")));
        Refresh();
    }

    [ObservableProperty] private string _signalInput = "";
    [ObservableProperty] private string? _signalResult;
    [ObservableProperty] private string? _target;
    [ObservableProperty] private string? _targetDetail;
    [ObservableProperty] private string? _rawText;
    [ObservableProperty] private string? _holdInfo;

    public ObservableCollection<MaterialRow> MaterialPrices { get; } = new();
    public ObservableCollection<SalvageContractRow> Contracts { get; } = new();

    [RelayCommand] private Task ReadScan() => _ocr.TriggerAsync(ScanPurpose, offerSetup: true);

    [RelayCommand]
    private void Classify() => Analyse(SignalInput);

    private void Analyse(string text)
    {
        RawText = text;
        var signal = ScanParser.ExtractSignal(text) ?? (int.TryParse(text.Replace(",", "").Trim(), out var n) ? n : null);
        if (signal is not null)
        {
            var salvage = _classifier.Classify(signal.Value).Where(m => m.Entry.Method == "Salvage").ToList();
            SignalResult = salvage.Count > 0
                ? $"{signal:N0} = {salvage[0].Label}"
                : $"{signal:N0}: not a hull-panel signature (could be a ship, a derelict, or another object).";
        }

        // Try to recognise a ship name in the scan text (derelicts and disabled ships).
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ship = lines.Select(l => _ships.Resolve(l)).FirstOrDefault(v => v is not null);
        if (ship is not null)
        {
            Target = ship.Label;
            TargetDetail = $"Mass {ship.Mass:N0} kg · {ship.Length:N0} × {ship.Width:N0} × {ship.Height:N0} m · bigger hulls yield more material";
        }
    }

    private void Refresh()
    {
        var cap = _active.ForPlanning?.Scu ?? 0;
        HoldInfo = cap > 0 ? $"{_active.ForPlanning!.Label}: {cap:N0} SCU hold" : "No ship selected; hold value not calculated.";

        MaterialPrices.Clear();
        foreach (var mat in Materials)
        {
            var best = _prices.BestSells(mat).FirstOrDefault();
            MaterialPrices.Add(new MaterialRow(mat,
                best is null ? "—" : $"{best.Sell:N0}",
                best?.TerminalName ?? "No data",
                best is null || cap <= 0 ? "—" : $"{best.Sell * cap:N0}"));
        }

        Contracts.Clear();
        foreach (var c in _contracts.Active.Where(c => c.Kind == ContractKind.Salvage))
            Contracts.Add(new SalvageContractRow(c.Title,
                string.Join("\n", c.Objectives.Select(o => (o.Completed ? "✓ " : "· ") + o.Text)),
                c.Accepted.ToString("ddd HH:mm")));
    }
}
