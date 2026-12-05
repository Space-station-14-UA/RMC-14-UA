using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mriya.Zombies;

public enum MriyaZombieNoisePriority : byte
{
    CloseSteps = 0,
    MediumSteps = 1,
    StructureBreak = 2,
    Gunshot = 3,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MriyaZombieHearingComponent : Component
{
    [DataField, AutoNetworkedField]
    public float CloseStepsRadius = 8f;

    [DataField, AutoNetworkedField]
    public float MediumStepsRadius = 16f;

    [DataField, AutoNetworkedField]
    public float StructureBreakRadius = 25f;

    [DataField, AutoNetworkedField]
    public float GunshotRadius = 35f;

    [DataField, AutoNetworkedField]
    public TimeSpan HearMemory = TimeSpan.FromSeconds(20);

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan HearUntil = TimeSpan.Zero;

    [DataField]
    public TimeSpan NextDrift = TimeSpan.Zero;

    [DataField, AutoNetworkedField]
    public MriyaZombieNoisePriority CurrentPriority = MriyaZombieNoisePriority.Gunshot;

    [DataField, AutoNetworkedField]
    public NetEntity? HeardEntity;
}
