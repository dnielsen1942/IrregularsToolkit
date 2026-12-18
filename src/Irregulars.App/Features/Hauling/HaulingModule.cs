using Irregulars.App.Modules;

namespace Irregulars.App.Features.Hauling;

public sealed class HaulingModule : FeatureModule<HaulingView, HaulingViewModel>
{
    public override string Id => "hauling";
    public override string Title => "Hauling";
    public override string Code => "HL";
    public override string Description => "Reads hauling contracts, plans stop order and cargo grid loading, and updates as you fly the route.";
    public override int Order => 60;
}
