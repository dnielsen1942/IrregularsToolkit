using Irregulars.App.Modules;

namespace Irregulars.App.Features.Mining;

public sealed class MiningModule : FeatureModule<MiningView, MiningViewModel>
{
    public override string Id => "mining";
    public override string Title => "Mining";
    public override string Code => "MN";
    public override string Description => "Identifies rocks from radar signatures, reads scan composition by OCR, and prices the ores.";
    public override int Order => 40;
}
