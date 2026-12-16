using Content.Shared._Mriya.Zombies;

namespace Content.Server._Mriya.Rules.Zombies;

[RegisterComponent]
public sealed partial class MriyaZombieOutbreakRuleComponent : Component
{
    [DataField]
    public TimeSpan Duration = TimeSpan.FromMinutes(40);

    public EntityUid? PlanetGrid;
    public EntityUid? Station;

    [DataField]
    public bool HadLivingHumans;

    [DataField]
    public bool SurvivorsWon;

    [DataField]
    public List<TimeSpan> PhaseDurations = new()
    {
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(10),
    };

    public MriyaZombieOutbreakPhase Phase = MriyaZombieOutbreakPhase.None;
    public int PhaseIndex;
    public TimeSpan PhaseEndsAt;
    public TimeSpan NextHudUpdate;

    public EntityUid? EvacuationTarget;

    [DataField]
    public float EvacNearRadius = 8f;
}
