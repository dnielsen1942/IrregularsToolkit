using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.App.Modules;
using Irregulars.App.Theme;
using Irregulars.Core.Settings;

namespace Irregulars.App.Features.Settings;

public sealed partial class ModuleToggle : ObservableObject
{
    private readonly SettingsStore _settings;

    public ModuleToggle(IFeatureModule module, SettingsStore settings)
    {
        Module = module;
        _settings = settings;
        _enabled = settings.Current.IsModuleEnabled(module.Id);
    }

    public IFeatureModule Module { get; }
    public string Title => Module.Title;
    public string Code => Module.Code;
    public string Description => Module.Description;

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        _settings.Current.Modules[Module.Id] = value;
        _settings.Update("modules");
    }
}

public sealed partial class ColorRow : ObservableObject
{
    private readonly SettingsStore _settings;
    private bool _silent;

    public ColorRow(string key, string label, string hex, SettingsStore settings)
    {
        Key = key;
        Label = label;
        _settings = settings;
        _hex = hex;
        UpdateSwatch();
    }

    public string Key { get; }
    public string Label { get; }

    [ObservableProperty] private string _hex;
    [ObservableProperty] private Brush _swatch = Brushes.Transparent;

    public void SetSilently(string hex)
    {
        _silent = true;
        Hex = hex;
        _silent = false;
    }

    partial void OnHexChanged(string value)
    {
        UpdateSwatch();
        if (_silent || !ThemeManager.TryColor(value, out _)) return;
        _settings.Current.Theme.Overrides[Key] = value.Trim();
        _settings.Update("theme");
    }

    private void UpdateSwatch()
    {
        if (ThemeManager.TryColor(Hex, out var c)) Swatch = new SolidColorBrush(c);
    }
}

/// <summary>Editable wrapper around an <see cref="OcrRegion"/>; every change is saved.</summary>
public sealed class RegionItem : ObservableObject
{
    private readonly SettingsStore _settings;

    public RegionItem(OcrRegion model, SettingsStore settings)
    {
        Model = model;
        _settings = settings;
    }

    public OcrRegion Model { get; }

    public string Name { get => Model.Name; set => Set(v => Model.Name = v, value); }
    public string Purpose { get => Model.Purpose; set => Set(v => Model.Purpose = v, value); }
    public int X { get => Model.X; set => Set(v => Model.X = v, value); }
    public int Y { get => Model.Y; set => Set(v => Model.Y = v, value); }
    public int Width { get => Model.Width; set => Set(v => Model.Width = v, value); }
    public int Height { get => Model.Height; set => Set(v => Model.Height = v, value); }
    public double Scale { get => Model.Scale; set => Set(v => Model.Scale = v, value); }
    public bool Invert { get => Model.Invert; set => Set(v => Model.Invert = v, value); }
    public int Threshold { get => Model.Threshold; set => Set(v => Model.Threshold = v, value); }
    public int IntervalMs { get => Model.IntervalMs; set => Set(v => Model.IntervalMs = v, value); }
    public string Hotkey { get => Model.Hotkey; set => Set(v => Model.Hotkey = v, value); }
    public bool Enabled { get => Model.Enabled; set => Set(v => Model.Enabled = v, value); }

    public string Bounds => Width > 0 ? $"{Width}×{Height} at {X},{Y}" : "not set";

    private void Set<T>(Action<T> apply, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        apply(value);
        OnPropertyChanged(name);
        OnPropertyChanged(nameof(Bounds));
        _settings.Update("ocr");
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed record DataFileRow(string Name, string Purpose);
