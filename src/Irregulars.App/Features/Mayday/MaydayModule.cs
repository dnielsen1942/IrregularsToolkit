using Irregulars.App.Modules;

namespace Irregulars.App.Features.Mayday;

public sealed class MaydayModule : FeatureModule<MaydayView, MaydayViewModel>
{
    public override string Id => "mayday";
    public override string Title => "MAYDAY";
    public override string Code => "MD";
    public override string Description => "Prompts to send a MAYDAY to the org Discord when your health, hull, shields or fuel get critical, filled in from live telemetry. Never sends without your OK.";
    public override int Order => 25;
}
