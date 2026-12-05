using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mriya.Zombies;

[DataDefinition, Serializable, NetSerializable]
public sealed partial record MriyaZombieWave
{
    [DataField]
    public float Minute;

    [DataField]
    public int Count = 3;

    public static List<MriyaZombieWave> DefaultSchedule() => new()
    {
        new() { Minute = 10.02f, Count = 3 },
        new() { Minute = 12f, Count = 3 },
        new() { Minute = 14f, Count = 3 },
        new() { Minute = 16f, Count = 3 },
        new() { Minute = 18f, Count = 3 },
        new() { Minute = 20f, Count = 3 },
        new() { Minute = 21f, Count = 3 },
        new() { Minute = 22f, Count = 3 },
        new() { Minute = 23f, Count = 3 },
        new() { Minute = 24f, Count = 3 },
        new() { Minute = 25f, Count = 3 },
        new() { Minute = 26f, Count = 3 },
    };
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MriyaZombieSpawnerComponent : Component
{
    [DataField]
    public List<EntProtoId> Prototypes = [];

    [DataField]
    public List<MriyaZombieWave> Schedule = MriyaZombieWave.DefaultSchedule();

    [DataField, AutoNetworkedField]
    public int FiredWaves;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan BornAt = TimeSpan.Zero;

    [DataField, AutoNetworkedField]
    public float SpawnRadius = 2f;

    [DataField, AutoNetworkedField]
    public int MaxAlive = 40;

    [DataField]
    public TimeSpan BonusDelay = TimeSpan.FromSeconds(15);

    [DataField]
    public float VisibilityRange = 20f;
}
