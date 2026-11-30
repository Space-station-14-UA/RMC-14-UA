namespace Content.Server._Mriya.Rules.Zombies;

[RegisterComponent]
public sealed partial class MriyaZombieOutbreakRuleComponent : Component
{
    [DataField]
    public TimeSpan Duration = TimeSpan.FromMinutes(60);

    public EntityUid? PlanetGrid;
    public EntityUid? Station;

    [DataField]
    public bool HadLivingHumans;

    [DataField]
    public bool SurvivorsWon;
}
