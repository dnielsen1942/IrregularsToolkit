using Irregulars.App.Modules;

namespace Irregulars.App.Features.Personal;

public sealed class PersonalModule : FeatureModule<PersonalView, PersonalViewModel>
{
    public override string Id => "personal";
    public override string Title => "Personal";
    public override string Code => "PR";
    public override string Description => "Character, session and location. Switches to ship and seat details when you're aboard.";
    public override int Order => 10;
}
