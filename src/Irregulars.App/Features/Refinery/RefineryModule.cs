using Irregulars.App.Modules;

namespace Irregulars.App.Features.Refinery;

public sealed class RefineryModule : FeatureModule<RefineryView, RefineryViewModel>
{
    public override string Id => "refinery";
    public override string Title => "Refinery";
    public override string Code => "RF";
    public override string Description => "Tracks refinery jobs read off the refinery terminal (or typed in), with countdowns that stay right after closing the app.";
    public override int Order => 45;
}
