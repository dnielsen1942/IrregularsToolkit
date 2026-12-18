using Irregulars.App.Modules;

namespace Irregulars.App.Features.Salvage;

public sealed class SalvageModule : FeatureModule<SalvageView, SalvageViewModel>
{
    public override string Id => "salvage";
    public override string Title => "Salvage";
    public override string Code => "SV";
    public override string Description => "Identifies salvage signatures and scan targets, tracks salvage contracts, and prices RMC / CMAT.";
    public override int Order => 50;
}
