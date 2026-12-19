using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.App.Theme;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry;
using Microsoft.Win32;

namespace Irregulars.App.Features.Settings;

public sealed partial class SettingsViewModel : FeatureViewModel
{
    private readonly SettingsStore _settings;
    private readonly GameLogSource _log;
    private readonly ThemeManager _theme;
    private readonly OcrService _ocr;
    private readonly OcrScheduler _scheduler;
    private readonly DataFiles _data;
    private readonly AppPaths _paths;
    private readonly OcrSetup _setup;

    public SettingsViewModel(SettingsStore settings, GameLogSource log, ThemeManager theme, ModuleRegistry registry,
        OcrService ocr, OcrScheduler scheduler, DataFiles data, AppPaths paths, OcrSetup setup)
    {
        _settings = settings;
        _log = log;
        _theme = theme;
        _ocr = ocr;
        _scheduler = scheduler;
        _data = data;
        _paths = paths;
        _setup = setup;
        Action onSetup = () => OnUi(ReloadRegions);
        setup.Changed += onSetup;
        OnCleanup(() => setup.Changed -= onSetup);

        var s = settings.Current;
        _gameLogPath = s.GameLogPath ?? "";
        _channel = s.GameChannel;
        _replay = s.ReplayLogOnStart;
        _autoSwitch = s.AutoSwitchContext;
        _watchClipboard = s.WatchClipboardForLocation;
        _fetchProfile = s.FetchRsiProfile;
        _uexToken = s.UexToken ?? "";
        _preset = s.Theme.Preset;
        _uiFont = s.Theme.UiFont;
        _monoFont = s.Theme.MonoFont;
        _fontSize = s.Theme.FontSize;
        _cornerRadius = s.Theme.CornerRadius;

        foreach (var m in registry.All.Where(m => m.CanDisable)) Modules.Add(new ModuleToggle(m, settings));
        LoadColors();
        foreach (var r in s.OcrRegions) Regions.Add(new RegionItem(r, settings));
        SelectedRegion = Regions.FirstOrDefault();
        foreach (var f in OcrFeatures.All) FeatureKeys.Add(new FeatureKeyRow(f, settings, scheduler));
        Action onKeys = () => OnUi(() => { foreach (var k in FeatureKeys) k.Refresh(); });
        scheduler.KeysChanged += onKeys;
        OnCleanup(() => scheduler.KeysChanged -= onKeys);

        Fonts = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(f => f).ToList();

        Action onLog = () => OnUi(RefreshLogStatus);
        log.StatusChanged += onLog;
        OnCleanup(() => log.StatusChanged -= onLog);
        RefreshLogStatus();
    }

    // ---------- General ----------
    public IReadOnlyList<string> Channels => GameLogLocator.Channels;

    [ObservableProperty] private string _gameLogPath;
    [ObservableProperty] private string _channel;
    [ObservableProperty] private bool _replay;
    [ObservableProperty] private bool _autoSwitch;
    [ObservableProperty] private bool _watchClipboard;
    [ObservableProperty] private bool _fetchProfile;
    [ObservableProperty] private string _uexToken;
    [ObservableProperty] private string _logStatus = "";
    [ObservableProperty] private string _logStats = "";
    [ObservableProperty] private string _testLine = "";
    [ObservableProperty] private string _testResult = "";

    partial void OnReplayChanged(bool value) => Save(s => s.ReplayLogOnStart = value);
    partial void OnAutoSwitchChanged(bool value) => Save(s => s.AutoSwitchContext = value);
    partial void OnWatchClipboardChanged(bool value) => Save(s => s.WatchClipboardForLocation = value);
    partial void OnFetchProfileChanged(bool value) => Save(s => s.FetchRsiProfile = value);
    partial void OnUexTokenChanged(string value) => Save(s => s.UexToken = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

    partial void OnChannelChanged(string value)
    {
        Save(s => s.GameChannel = value);
        if (string.IsNullOrWhiteSpace(GameLogPath)) _log.Start();
    }

    private void Save(Action<AppSettings> apply, string area = "general")
    {
        apply(_settings.Current);
        _settings.Update(area);
    }

    private void RefreshLogStatus()
    {
        LogStatus = _log.Status;
        LogStats = $"{_log.RuleCount} rules loaded · {_log.LinesRead:N0} lines read · {_log.EventsEmitted:N0} events";
    }

    [RelayCommand]
    private void BrowseLog()
    {
        var dlg = new OpenFileDialog { Filter = "Game.log|Game.log|Log files|*.log", Title = "Find Star Citizen's Game.log (in the LIVE folder)" };
        if (dlg.ShowDialog() == true) GameLogPath = dlg.FileName;
        ApplyLogPath();
    }

    [RelayCommand]
    private void ApplyLogPath()
    {
        Save(s => s.GameLogPath = string.IsNullOrWhiteSpace(GameLogPath) ? null : GameLogPath.Trim());
        _log.Start();
        RefreshLogStatus();
    }

    [RelayCommand]
    private void AutoDetectLog()
    {
        GameLogPath = "";
        ApplyLogPath();
    }

    [RelayCommand]
    private void TestParse()
    {
        var events = _log.TestParse(TestLine.Trim());
        TestResult = events.Count == 0
            ? "No rule matched this line."
            : string.Join("\n\n", events.Select(e =>
                $"{e.Type} ({e.Category}) via rule '{e.Get("ruleId")}'\n" +
                $"  {e.Summary}\n" +
                string.Join("\n", e.Fields.Where(f => f.Key != "ruleId").Select(f => $"  {f.Key} = {f.Value}"))));
    }

    // ---------- Features ----------
    public ObservableCollection<ModuleToggle> Modules { get; } = new();

    // ---------- Appearance ----------
    public IReadOnlyList<string> Presets => ThemeManager.Presets.Keys.ToList();
    public IReadOnlyList<string> Fonts { get; }
    public ObservableCollection<ColorRow> Colors { get; } = new();

    [ObservableProperty] private string _preset;
    [ObservableProperty] private string _uiFont;
    [ObservableProperty] private string _monoFont;
    [ObservableProperty] private double _fontSize;
    [ObservableProperty] private double _cornerRadius;

    partial void OnPresetChanged(string value)
    {
        _settings.Current.Theme.Preset = value;
        _settings.Current.Theme.Overrides.Clear();
        _settings.Update("theme");
        LoadColors();
    }

    partial void OnUiFontChanged(string value) => Save(s => s.Theme.UiFont = value, "theme");
    partial void OnMonoFontChanged(string value) => Save(s => s.Theme.MonoFont = value, "theme");
    partial void OnFontSizeChanged(double value) => Save(s => s.Theme.FontSize = value, "theme");
    partial void OnCornerRadiusChanged(double value) => Save(s => s.Theme.CornerRadius = value, "theme");

    private void LoadColors()
    {
        var palette = _theme.EffectivePalette();
        if (Colors.Count == 0)
        {
            foreach (var (key, label) in ThemeManager.Keys)
                Colors.Add(new ColorRow(key, label, palette.GetValueOrDefault(key, "#808080"), _settings));
        }
        else
        {
            foreach (var row in Colors) row.SetSilently(palette.GetValueOrDefault(row.Key, "#808080"));
        }
    }

    [RelayCommand]
    private void ResetColors()
    {
        _settings.Current.Theme.Overrides.Clear();
        _settings.Update("theme");
        LoadColors();
    }

    // ---------- Screen reading ----------
    public ObservableCollection<RegionItem> Regions { get; } = new();

    public IReadOnlyList<string> KnownPurposes => OcrFeatures.Purposes;

    public System.Collections.ObjectModel.ObservableCollection<FeatureKeyRow> FeatureKeys { get; } = new();

    public string OcrStatus => _ocr.Available
        ? $"Windows OCR ready ({_ocr.Language}). Run the game in Borderless or Windowed mode so it can be captured."
        : "Windows OCR isn't available: add an English language pack with OCR in Windows Settings → Time & language.";

    [ObservableProperty] private RegionItem? _selectedRegion;
    [ObservableProperty] private string _ocrText = "";
    [ObservableProperty] private ImageSource? _ocrPreview;

    /// <summary>Guided setup for one feature (Quick setup list and OCR keybinds rows).</summary>
    [RelayCommand]
    private async Task SetUpFeature(FeatureKeyRow? row)
    {
        if (row is null) return;
        await _setup.SetUpAsync(row.Purpose);
    }

    private void ReloadRegions()
    {
        var keepId = SelectedRegion?.Model.Id;
        Regions.Clear();
        foreach (var r in _settings.Current.OcrRegions) Regions.Add(new RegionItem(r, _settings));
        SelectedRegion = Regions.FirstOrDefault(r => r.Model.Id == keepId) ?? Regions.LastOrDefault();
        foreach (var k in FeatureKeys) k.Refresh();
    }

    [RelayCommand]
    private void AddRegion()
    {
        var model = new OcrRegion { Name = $"Region {Regions.Count + 1}" };
        _settings.Current.OcrRegions.Add(model);
        _settings.Update("ocr");
        var item = new RegionItem(model, _settings);
        Regions.Add(item);
        SelectedRegion = item;
    }

    [RelayCommand]
    private void RemoveRegion()
    {
        if (SelectedRegion is null) return;
        _settings.Current.OcrRegions.Remove(SelectedRegion.Model);
        _settings.Update("ocr");
        Regions.Remove(SelectedRegion);
        SelectedRegion = Regions.FirstOrDefault();
    }

    [RelayCommand]
    private void PickRegion()
    {
        if (SelectedRegion is null) AddRegion();
        var r = RegionPicker.Pick(Application.Current.MainWindow!);
        if (r is not { } rect || SelectedRegion is null) return;
        SelectedRegion.X = rect.X;
        SelectedRegion.Y = rect.Y;
        SelectedRegion.Width = rect.Width;
        SelectedRegion.Height = rect.Height;
        _ = TestRegion();
    }

    [RelayCommand]
    private async Task TestRegion()
    {
        if (SelectedRegion is null || SelectedRegion.Width <= 0) return;
        try
        {
            var (text, img) = await _ocr.ReadRegionAsync(SelectedRegion.Model);
            using (img) OcrPreview = RegionPicker.ToSource(img);
            OcrText = text.Length == 0 ? "(no text recognised)" : text;
        }
        catch (Exception ex)
        {
            OcrText = $"Capture failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private Task SendRegion() => SelectedRegion is null ? Task.CompletedTask : _scheduler.RunAsync(SelectedRegion.Model);

    // ---------- Data files ----------
    public IReadOnlyList<DataFileRow> DataFileList { get; } = new[]
    {
        new DataFileRow(GameLogSource.RulesFile, "How Game.log lines become events"),
        new DataFileRow("hauling_patterns.json", "How contract objectives become cargo lines"),
        new DataFileRow("mining_signatures.json", "Radar signature values for rocks and salvage"),
        new DataFileRow("mining_ores.json", "Ore names, value tiers, volatile timer"),
        new DataFileRow("mining_equipment.json", "Mining ships, break formula constant, laser/module corrections"),
        new DataFileRow("refinery.json", "Refining method names for the refinery reader"),
        new DataFileRow("cargo_grids.json", "Ship cargo grid layouts"),
        new DataFileRow("locations.json", "Readable names for location codes"),
        new DataFileRow("flight_reference.json", "Flight checklists")
    };

    [RelayCommand]
    private void EditDataFile(DataFileRow? row)
    {
        if (row is null) return;
        var path = _data.EnsureOverride(row.Name);
        Open(path);
    }

    [RelayCommand] private void OpenDataFolder() => Open(_paths.DataOverrides);
    [RelayCommand] private void OpenAppFolder() => Open(_paths.Root);

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Couldn't open"); }
    }
}
