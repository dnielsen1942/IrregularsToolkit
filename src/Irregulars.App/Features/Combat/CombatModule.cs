using Irregulars.App.Modules;

namespace Irregulars.App.Features.Combat;

public sealed class CombatModule : FeatureModule<CombatView, CombatViewModel>
{
    public override string Id => "combat";
    public override string Title => "Combat";
    public override string Code => "CB";
    public override string Description => "Kill feed and session stats from the game log; adapts to ship or on-foot combat.";
    public override int Order => 30;
}
