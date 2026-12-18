using Irregulars.App.Modules;

namespace Irregulars.App.Features.Settings;

public sealed class SettingsModule : FeatureModule<SettingsView, SettingsViewModel>
{
    public override string Id => "settings";
    public override string Title => "Settings";
    public override string Code => "ST";
    public override string Description => "Game log, features, appearance, screen reading and data files.";
    public override int Order => 1000;
    public override bool CanDisable => false;
}
