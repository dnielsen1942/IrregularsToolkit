using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.Core.Mining;
using Irregulars.Core.Settings;

namespace Irregulars.App.Features.Mining;

public sealed record StatChip(string Label, string Value, string Tone);

public sealed partial class ModuleSlot : ObservableObject
{
    private readonly LaserRow _owner;
    public ModuleSlot(LaserRow owner, int index, string? module, bool engaged)
    {
        _owner = owner;
        Index = index;
        _module = module ?? LaserRow.Empty;
        _engaged = engaged;
    }

    public int Index { get; }
    public IReadOnlyList<string> Choices => _owner.ModuleChoices;
    [ObservableProperty] private string _module;
    [ObservableProperty] private bool _engaged;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _info = "";

    partial void OnModuleChanged(string value) => _owner.SlotChanged();
    partial void OnEngagedChanged(bool value) => _owner.SlotChanged();
}

public sealed partial class LaserRow : ObservableObject
{
    public const string Empty = "(empty)";
    private readonly MiningLoadoutViewModel _owner;
    private bool _loading;

    public LaserRow(MiningLoadoutViewModel owner, int index, LaserSetup setup, IReadOnlyList<string> heads)
    {
        _owner = owner;
        Index = index;
        Setup = setup;
        Heads = heads;
        _loading = true;
        _head = setup.Head;
        _firing = setup.Firing;
        _loading = false;
        BuildSlots();
    }

    public int Index { get; }
    public string Title => $"Laser {Index + 1}";
    public LaserSetup Setup { get; }
    public IReadOnlyList<string> Heads { get; }
    public IReadOnlyList<string> ModuleChoices => _owner.ModuleChoices;
    public ObservableCollection<ModuleSlot> Slots { get; } = new();
    public ObservableCollection<StatChip> Stats { get; } = new();

    [ObservableProperty] private string _head;
    [ObservableProperty] private bool _firing;
    [ObservableProperty] private string _power = "";
    [ObservableProperty] private string _headInfo = "";

    partial void OnHeadChanged(string value)
    {
        if (_loading) return;
        Setup.Head = value;
        BuildSlots();
        _owner.Save();
    }

    partial void OnFiringChanged(bool value)
    {
        if (_loading) return;
        Setup.Firing = value;
        _owner.Save();
    }

    private void BuildSlots()
    {
        Slots.Clear();
        var head = _owner.Catalog.Head(Head);
        var n = head?.ModuleSlots ?? 0;
        // Keep the modules that still fit; drop the rest.
        if (Setup.Modules.Count > n) Setup.Modules.RemoveRange(n, Setup.Modules.Count - n);
        for (var i = 0; i < n; i++)
        {
            var m = i < Setup.Modules.Count ? Setup.Modules[i] : null;
            Slots.Add(new ModuleSlot(this, i, m, m is not null && Setup.Engaged.Contains(m, StringComparer.OrdinalIgnoreCase)));
        }
        Refresh();
    }

    internal void SlotChanged()
    {
        Setup.Modules = Slots.Select(s => s.Module).Where(m => m != Empty).ToList();
        Setup.Engaged = Slots.Where(s => s.Engaged && s.Module != Empty).Select(s => s.Module).ToList();
        Refresh();
        _owner.Save();
    }

    public void Refresh()
    {
        var head = _owner.Catalog.Head(Head);
        HeadInfo = head is null
            ? (string.IsNullOrEmpty(Head) ? "Pick a laser head" : $"\"{Head}\" isn't in the equipment data")
            : $"S{head.Size} · {head.ModuleSlots} module slot(s) · optimal {head.OptimalRange:0} m, max {head.MaxRange:0} m";
        foreach (var s in Slots)
        {
            var m = _owner.Catalog.Module(s.Module);
            s.IsActive = m?.Active == true;
            s.Info = m is null ? "" : MiningLoadoutViewModel.Describe(m);
        }
        var r = BreakCalculator.Resolve(Setup, _owner.Catalog);
        Power = r.MaxPower > 0 ? $"{r.MaxPower:N0} MW" : "—";
        Stats.Clear();
        foreach (var chip in MiningLoadoutViewModel.Chips(r.Multipliers)) Stats.Add(chip);
    }
}

/// <summary>Settings-backed mining loadouts: ship, laser heads, modules per head, gadget.</summary>
public sealed partial class MiningLoadoutViewModel : ObservableObject
{
    public const string NoGadget = "(no gadget)";
    private readonly SettingsStore _settings;
    private bool _loading;

    public MiningLoadoutViewModel(MiningEquipmentCatalog catalog, SettingsStore settings)
    {
        Catalog = catalog;
        _settings = settings;
        var m = settings.Current.Mining;
        if (m.Loadouts.Count == 0)
        {
            m.Loadouts.Add(NewLoadout("Prospector", "Prospector"));
            m.ActiveLoadoutId = m.Loadouts[0].Id;
            settings.Update("mining");
        }
        foreach (var l in m.Loadouts) Loadouts.Add(l);
        _selected = Loadouts.FirstOrDefault(l => l.Id == m.ActiveLoadoutId) ?? Loadouts[0];
        Rebuild();
    }

    public MiningEquipmentCatalog Catalog { get; }
    public ObservableCollection<MiningLoadout> Loadouts { get; } = new();
    public ObservableCollection<LaserRow> Lasers { get; } = new();
    public ObservableCollection<StatChip> Combined { get; } = new();
    public IReadOnlyList<string> Ships => Catalog.Settings.Ships.Select(s => s.Name).ToList();
    public IReadOnlyList<string> ModuleChoices => new[] { LaserRow.Empty }.Concat(Catalog.Modules.Select(m => m.Name)).ToList();
    public IReadOnlyList<string> GadgetChoices => new[] { NoGadget }.Concat(Catalog.Gadgets.Select(g => g.Name)).ToList();

    /// <summary>Raised whenever the active loadout changes in any way, so the calculator can rerun.</summary>
    public event Action? Changed;

    [ObservableProperty] private MiningLoadout _selected;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _ship = "";
    [ObservableProperty] private string _gadget = NoGadget;
    [ObservableProperty] private string _totalPower = "";
    [ObservableProperty] private string _shipNote = "";
    [ObservableProperty] private string _gadgetInfo = "";
    [ObservableProperty] private string _dataStatus = "";

    partial void OnSelectedChanged(MiningLoadout value)
    {
        if (value is null) return;
        _settings.Current.Mining.ActiveLoadoutId = value.Id;
        _settings.Update("mining");
        Rebuild();
    }

    partial void OnNameChanged(string value)
    {
        if (_loading || Selected is null || string.IsNullOrWhiteSpace(value)) return;
        Selected.Name = value.Trim();
        // Refresh the list entry's text.
        var i = Loadouts.IndexOf(Selected);
        _loading = true;
        if (i >= 0) { Loadouts[i] = Selected; Selected = Loadouts[i]; }
        _loading = false;
        Save();
    }

    partial void OnShipChanged(string value)
    {
        if (_loading || Selected is null) return;
        Selected.Ship = value;
        var ship = Catalog.Settings.Ships.FirstOrDefault(s => s.Name == value);
        var count = ship?.Lasers ?? 1;
        // Keep existing lasers that still fit the hardpoint size; fill the rest with the ship default.
        var keep = Selected.Lasers.Where(l => Catalog.Head(l.Head)?.Size == (ship?.LaserSize ?? 1)).Take(count).ToList();
        while (keep.Count < count) keep.Add(new LaserSetup { Head = ship?.DefaultHead ?? DefaultHead(ship?.LaserSize ?? 1) });
        Selected.Lasers = keep;
        Rebuild();
        Save();
    }

    partial void OnGadgetChanged(string value)
    {
        if (_loading || Selected is null) return;
        Selected.Gadget = value == NoGadget ? null : value;
        RefreshSummary();
        Save();
    }

    [RelayCommand]
    private void NewLoadoutCmd()
    {
        var l = NewLoadout("Prospector", $"Loadout {Loadouts.Count + 1}");
        _settings.Current.Mining.Loadouts.Add(l);
        Loadouts.Add(l);
        Selected = l;
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Selected is null) return;
        var copy = new MiningLoadout
        {
            Name = Selected.Name + " (copy)",
            Ship = Selected.Ship,
            Gadget = Selected.Gadget,
            Lasers = Selected.Lasers.Select(l => new LaserSetup { Head = l.Head, Modules = l.Modules.ToList(), Engaged = l.Engaged.ToList(), Firing = l.Firing }).ToList()
        };
        _settings.Current.Mining.Loadouts.Add(copy);
        Loadouts.Add(copy);
        Selected = copy;
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is null || Loadouts.Count <= 1) return;
        if (MessageBox.Show($"Delete the loadout \"{Selected.Name}\"?", "Mining", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var gone = Selected;
        _settings.Current.Mining.Loadouts.Remove(gone);
        Loadouts.Remove(gone);
        Selected = Loadouts[0];
    }

    [RelayCommand] private Task RefreshData() => Catalog.LoadAsync(force: true);

    // ---------- Reading the fitted lasers from live telemetry ----------

    private string? _detectedKey;
    private string? _detectedShip;
    private List<string> _detectedHeads = new();

    /// <summary>What was read from the game in a mining seat; null when nothing to show.</summary>
    [ObservableProperty] private string? _detectedText;
    [ObservableProperty] private string _detectedTone = "info";
    [ObservableProperty] private bool _canSaveDetected;
    [ObservableProperty] private string _detectedName = "";

    /// <summary>
    /// Called with each live telemetry snapshot (about once a second). In a mining seat the weapons frame lists
    /// the fitted mining lasers by name: a saved loadout with the same ship and lasers is selected, otherwise
    /// the page offers to save it. Modules and gadgets aren't in the telemetry.
    /// </summary>
    public void OnLive(Irregulars.Core.Telemetry.Live.LiveSnapshot snap)
    {
        if (!snap.IsLive || !string.Equals(snap.Player?.OperatorMode, "Mining", StringComparison.OrdinalIgnoreCase)) return;
        var names = snap.Weapons?.Select(w => w.Name).ToList() ?? new List<string>();
        if (names.Count == 0 || !Catalog.Loaded) return;

        var ship = MatchShip(snap.Ship?.Name, snap.Ship?.ClassName);
        var heads = names.Select(MatchHead).ToList();
        var key = (ship ?? "?") + "|" + string.Join("|", names);
        if (key == _detectedKey) return;
        _detectedKey = key;

        var unknown = names.Where((n, i) => heads[i] is null).ToList();
        if (unknown.Count == names.Count)
        {
            CanSaveDetected = false;
            DetectedTone = "warn";
            DetectedText = $"In a mining seat, but the fitted laser{(names.Count == 1 ? "" : "s")} ({string.Join(", ", names)}) " +
                           "aren't in the equipment data yet. Refresh the data on this tab, or set the loadout by hand.";
            return;
        }
        _detectedShip = ship;
        _detectedHeads = heads.Where(h => h is not null).Select(h => h!).ToList();
        var desc = $"{ship ?? "your ship"}: " + string.Join(", ", _detectedHeads.GroupBy(h => h)
            .Select(g => (g.Count() > 1 ? $"{g.Count()}× " : "") + (Catalog.Head(g.Key)?.Short ?? g.Key)));
        var extra = unknown.Count > 0 ? $" Not recognised: {string.Join(", ", unknown)}." : "";

        var match = Loadouts.FirstOrDefault(l => (ship is null || string.Equals(l.Ship, ship, StringComparison.OrdinalIgnoreCase)) &&
            l.Lasers.Select(x => x.Head).OrderBy(x => x).SequenceEqual(_detectedHeads.OrderBy(x => x), StringComparer.OrdinalIgnoreCase));
        if (match is not null)
        {
            if (!ReferenceEquals(Selected, match)) Selected = match;
            CanSaveDetected = false;
            DetectedTone = "good";
            DetectedText = $"Read from the game in {desc}. Matches your loadout \"{match.Name}\", now in use.{extra}";
            return;
        }
        CanSaveDetected = true;
        DetectedTone = "info";
        DetectedName = $"{ship ?? Selected?.Ship ?? "Mining"} - {string.Join(" + ", _detectedHeads.Distinct().Select(h => Catalog.Head(h)?.Short ?? h))}";
        DetectedText = $"Read from the game in {desc}. Save it as a loadout, or update the one in use. " +
                       $"Modules and gadgets aren't in the game's telemetry, so add those after.{extra}";
    }

    /// <summary>Saves what was read as a new loadout and uses it.</summary>
    [RelayCommand]
    private void SaveDetected()
    {
        if (_detectedHeads.Count == 0) return;
        var l = new MiningLoadout
        {
            Name = string.IsNullOrWhiteSpace(DetectedName) ? "Detected loadout" : DetectedName.Trim(),
            Ship = _detectedShip ?? Selected?.Ship ?? "Prospector",
            Lasers = _detectedHeads.Select(h => new LaserSetup { Head = h }).ToList()
        };
        _settings.Current.Mining.Loadouts.Add(l);
        Loadouts.Add(l);
        Selected = l;
        CanSaveDetected = false;
        DetectedTone = "good";
        DetectedText = $"Saved as \"{l.Name}\" and now in use. Add its modules on the Loadout tab.";
    }

    /// <summary>Puts the lasers that were read into the loadout in use, keeping modules where the laser didn't change.</summary>
    [RelayCommand]
    private void UpdateWithDetected()
    {
        if (Selected is null || _detectedHeads.Count == 0) return;
        var old = Selected.Lasers;
        Selected.Ship = _detectedShip ?? Selected.Ship;
        Selected.Lasers = _detectedHeads.Select((h, i) =>
            i < old.Count && string.Equals(old[i].Head, h, StringComparison.OrdinalIgnoreCase) ? old[i] : new LaserSetup { Head = h }).ToList();
        Rebuild();
        Save();
        CanSaveDetected = false;
        DetectedTone = "good";
        DetectedText = $"\"{Selected.Name}\" updated with the lasers read from the game.";
    }

    [RelayCommand] private void DismissDetected() { DetectedText = null; CanSaveDetected = false; }

    private static string Key(string s) =>
        new string(s.Replace("Mining Laser", "", StringComparison.OrdinalIgnoreCase).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>Telemetry display name → catalog laser name: exact first, else the longest catalog name it contains.</summary>
    private string? MatchHead(string name)
    {
        var k = Key(name);
        if (k.Length == 0) return null;
        var exact = Catalog.Heads.FirstOrDefault(h => Key(h.Name) == k);
        if (exact is not null) return exact.Name;
        return Catalog.Heads.Where(h => Key(h.Name).Length > 2 && k.Contains(Key(h.Name)))
            .OrderByDescending(h => Key(h.Name).Length).FirstOrDefault()?.Name;
    }

    private string? MatchShip(string? name, string? className)
    {
        var hay = Key((name ?? "") + " " + (className ?? ""));
        return Catalog.Settings.Ships.Where(s => !s.Name.StartsWith("Custom", StringComparison.OrdinalIgnoreCase) && Key(s.Name).Length > 2 && hay.Contains(Key(s.Name)))
            .OrderByDescending(s => s.Name.Length).FirstOrDefault()?.Name;
    }

    /// <summary>Catalog reloaded (startup fetch, refresh, or data file edit).</summary>
    public void OnCatalogUpdated()
    {
        OnPropertyChanged(nameof(Ships));
        OnPropertyChanged(nameof(ModuleChoices));
        OnPropertyChanged(nameof(GadgetChoices));
        Rebuild();
    }

    internal void Save()
    {
        if (_loading) return;
        _settings.Update("mining");
        RefreshSummary();
    }

    private void Rebuild()
    {
        if (Selected is null) return;
        _loading = true;
        Name = Selected.Name;
        Ship = Selected.Ship;
        Gadget = Selected.Gadget ?? NoGadget;
        _loading = false;

        var ship = Catalog.Settings.Ships.FirstOrDefault(s => s.Name == Selected.Ship);
        var size = ship?.LaserSize ?? 1;
        var heads = Catalog.Heads.Where(h => h.Size == size).Select(h => h.Name).ToList();
        foreach (var l in Selected.Lasers.Where(l => !heads.Contains(l.Head)))
            if (!string.IsNullOrEmpty(l.Head)) heads.Add(l.Head); // keep showing a saved head even if the data lost it

        Lasers.Clear();
        for (var i = 0; i < Selected.Lasers.Count; i++) Lasers.Add(new LaserRow(this, i, Selected.Lasers[i], heads));
        ShipNote = ship?.Notes ?? "";
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        DataStatus = Catalog.Error ?? (Catalog.Loaded
            ? $"{Catalog.Heads.Count} lasers, {Catalog.Modules.Count} modules, {Catalog.Gadgets.Count} gadgets from the Star Citizen Wiki" +
              (Catalog.GameVersion is { } ver ? $" (game {ver.Split('-')[0]})" : "") + (Catalog.Stale ? " · offline copy" : "")
            : "Loading equipment data…");
        var resolved = ResolvedFiring();
        TotalPower = $"{resolved.Sum(r => r.MaxPower):N0} MW";
        var g = Catalog.Gadget(Selected?.Gadget);
        GadgetInfo = g is null ? "Gadgets are placed on the rock and change it for every laser." : Describe(g.Modifiers);

        // Combined effect on the rock: every firing laser's multipliers, times the gadget once.
        var combined = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in resolved)
            foreach (var (k, v) in r.Multipliers) combined[k] = (combined.TryGetValue(k, out var cur) ? cur : 1) * v;
        if (g is not null)
            foreach (var (k, v) in g.Modifiers) combined[k] = (combined.TryGetValue(k, out var cur) ? cur : 1) * (1 + v / 100);
        Combined.Clear();
        foreach (var c in Chips(combined)) Combined.Add(c);
        Changed?.Invoke();
    }

    public IReadOnlyList<ResolvedLaser> ResolvedFiring(bool engageAllActives = false) =>
        Selected?.Lasers.Where(l => l.Firing).Select(l => BreakCalculator.Resolve(l, Catalog, engageAllActives)).ToList()
        ?? new List<ResolvedLaser>();

    public MiningGadget? ActiveGadget => Catalog.Gadget(Selected?.Gadget);

    private MiningLoadout NewLoadout(string ship, string name)
    {
        var s = Catalog.Settings.Ships.FirstOrDefault(x => x.Name == ship);
        return new MiningLoadout
        {
            Name = name,
            Ship = ship,
            Lasers = Enumerable.Range(0, s?.Lasers ?? 1).Select(_ => new LaserSetup { Head = s?.DefaultHead ?? DefaultHead(s?.LaserSize ?? 1) }).ToList()
        };
    }

    private string DefaultHead(int size) => Catalog.Heads.FirstOrDefault(h => h.Size == size)?.Name ?? "";

    internal static IEnumerable<StatChip> Chips(IReadOnlyDictionary<string, double> multipliers)
    {
        foreach (var (key, label) in MiningStat.Shown)
        {
            if (!multipliers.TryGetValue(key, out var m) || Math.Abs(m - 1) < 0.0005) continue;
            var pct = (m - 1) * 100;
            // Lower resistance/instability/inert/overcharge is good; higher everything else is good.
            var lowerIsGood = key is MiningStat.Resistance or MiningStat.Instability or MiningStat.Inert or MiningStat.Overcharge or MiningStat.Shatter;
            var good = lowerIsGood ? pct < 0 : pct > 0;
            yield return new StatChip(label, $"{pct:+0;-0}%", good ? "good" : "warn");
        }
    }

    internal static string Describe(Irregulars.Core.Mining.MiningModule m) =>
        (m.Active ? $"Active · {m.Uses?.ToString() ?? "?"} uses × {m.DurationSeconds?.ToString("0") ?? "?"} s" : "Passive") +
        (m.PowerModifier != 0 ? $" · power {m.PowerModifier * 100:+0;-0}%" : "") +
        (m.Modifiers.Count > 0 ? " · " + Describe(m.Modifiers) : "");

    internal static string Describe(IReadOnlyDictionary<string, double> mods) =>
        string.Join(", ", MiningStat.Shown.Where(s => mods.ContainsKey(s.Key)).Select(s => $"{s.Label.ToLowerInvariant()} {mods[s.Key]:+0.#;-0.#}%"));
}
