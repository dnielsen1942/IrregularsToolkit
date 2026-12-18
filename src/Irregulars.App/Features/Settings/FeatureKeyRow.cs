using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Services;
using Irregulars.Core.Settings;

namespace Irregulars.App.Features.Settings;

/// <summary>One OCR feature in Settings › OCR keybinds.</summary>
public sealed partial class FeatureKeyRow : ObservableObject
{
    private readonly SettingsStore _settings;
    private readonly OcrScheduler _scheduler;

    public FeatureKeyRow(OcrFeature feature, SettingsStore settings, OcrScheduler scheduler)
    {
        Feature = feature;
        _settings = settings;
        _scheduler = scheduler;
        _gesture = settings.Current.OcrFeatureKeys.GetValueOrDefault(feature.Purpose, "");
        Refresh();
    }

    public OcrFeature Feature { get; }
    public string Title => Feature.Title;
    public string Page => Feature.Page;
    public string Purpose => Feature.Purpose;

    [ObservableProperty] private string _gesture;
    [ObservableProperty] private string? _existing;
    [ObservableProperty] private bool _canSet;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _tone = "dim";

    partial void OnGestureChanged(string value)
    {
        var keys = _settings.Current.OcrFeatureKeys;
        if (string.IsNullOrWhiteSpace(value)) keys.Remove(Purpose);
        else keys[Purpose] = value;
        _settings.Update("ocr"); // re-registers hotkeys; KeysChanged then refreshes every row
    }

    public void Refresh()
    {
        var regions = _settings.Current.OcrRegions.Where(r => r.Enabled && r.Purpose == Purpose).ToList();
        Existing = OcrFeatures.ExistingTrigger(Purpose, _settings.Current.OcrRegions);
        CanSet = Existing is null;

        var (state, detail) = _scheduler.FeatureKeyState(Purpose);
        (Status, Tone) = true switch
        {
            _ when Existing is not null => (Existing + ". No keybind needed.", "dim"),
            _ when regions.Count == 0 && !string.IsNullOrEmpty(Gesture) =>
                ("Set, but there's no screen region for this yet (Screen reading tab)", "warn"),
            _ when regions.Count == 0 => ("No screen region set up yet", "dim"),
            _ => state switch
            {
                KeyState.Registered => (regions.Count == 1 ? "Active" : $"Active · reads {regions.Count} regions", "good"),
                KeyState.Duplicate or KeyState.Failed or KeyState.Invalid => (detail, "bad"),
                _ => ("Not set", "dim")
            }
        };
    }
}
