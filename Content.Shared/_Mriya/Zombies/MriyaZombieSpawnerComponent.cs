using Content.Shared.Roles;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mriya.Zombies;

[DataDefinition, Serializable, NetSerializable]
public sealed partial record MriyaZombieOutfit
{
    [DataField(required: true)]
    public ProtoId<StartingGearPrototype> Gear;

    [DataField]
    public float Weight = 1f;
}

[DataDefinition, Serializable, NetSerializable]
public sealed partial record MriyaZombieWave
{
    [DataField]
    public float Minute;

    [DataField]
    public int Count = 3;

    public static List<MriyaZombieWave> DefaultSchedule() => new()
    {
        new() { Minute = 15.1f, Count = 2 },
        new() { Minute = 16.5f, Count = 2 },
        new() { Minute = 18f, Count = 3 },
        new() { Minute = 19.5f, Count = 3 },
        new() { Minute = 21f, Count = 3 },
        new() { Minute = 22.5f, Count = 4 },
        new() { Minute = 24f, Count = 4 },
        new() { Minute = 25.5f, Count = 4 },
        new() { Minute = 27f, Count = 5 },
        new() { Minute = 28.5f, Count = 5 },
        new() { Minute = 30.05f, Count = 5 },
        new() { Minute = 31.2f, Count = 5 },
        new() { Minute = 32.4f, Count = 6 },
        new() { Minute = 33.6f, Count = 6 },
        new() { Minute = 34.8f, Count = 7 },
        new() { Minute = 36f, Count = 7 },
        new() { Minute = 37.2f, Count = 7 },
        new() { Minute = 38.4f, Count = 8 },
        new() { Minute = 39.3f, Count = 8 },
    };
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MriyaZombieSpawnerComponent : Component
{
    [DataField]
    public List<EntProtoId> Prototypes = [];

    [DataField]
    public List<MriyaZombieOutfit> Outfits = new()
    {
        new() { Gear = "RMCGearCorpseColonist", Weight = 60f },
        new() { Gear = "RMCGearCorpseEngineer", Weight = 20f },
        new() { Gear = "RMCGearCorpseDoctor", Weight = 20f },
        new() { Gear = "MRGearCorpseSanta", Weight = 10f },
    };

    [DataField]
    public List<MriyaZombieWave> Schedule = MriyaZombieWave.DefaultSchedule();

    [DataField]
    public float ScheduleJitter = 0.4f;

    [DataField, AutoNetworkedField]
    public int FiredWaves;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan BornAt = TimeSpan.Zero;

    [DataField, AutoNetworkedField]
    public float SpawnRadius = 2f;

    [DataField, AutoNetworkedField]
    public int MaxAlive = 30;

    [DataField]
    public TimeSpan BonusDelay = TimeSpan.FromSeconds(15);

    [DataField]
    public TimeSpan BonusDelayVariance = TimeSpan.FromSeconds(5);

    [DataField]
    public float VisibilityRange = 20f;
}
