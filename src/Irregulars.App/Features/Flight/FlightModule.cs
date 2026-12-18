using Irregulars.App.Modules;

namespace Irregulars.App.Features.Flight;

public sealed class FlightModule : FeatureModule<FlightView, FlightViewModel>
{
    public override string Id => "flight";
    public override string Title => "Flight";
    public override string Code => "FL";
    public override string Description => "Ship readouts and warnings, live HUD values via OCR, and flight/landing checklists.";
    public override int Order => 20;
}
