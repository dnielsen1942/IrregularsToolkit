using Irregulars.App.Modules;

namespace Irregulars.App.Features.Trading;

public sealed class TradingModule : FeatureModule<TradingView, TradingViewModel>
{
    public override string Id => "trading";
    public override string Title => "Trading";
    public override string Code => "TR";
    public override string Description => "Finds profitable trades from UEX prices plus prices you capture in game, then builds the loading and flight plan.";
    public override int Order => 70;
}
