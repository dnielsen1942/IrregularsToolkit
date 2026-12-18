using Irregulars.App.Modules;

namespace Irregulars.App.Features.Journal;

public sealed class JournalModule : FeatureModule<JournalView, JournalViewModel>
{
    public override string Id => "journal";
    public override string Title => "Journal";
    public override string Code => "JR";
    public override string Description => "Searchable log of everything that happened, plus an income/expense ledger.";
    public override int Order => 80;
}
