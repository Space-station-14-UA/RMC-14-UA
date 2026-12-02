using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Zombies;

[Serializable, NetSerializable]
public enum MriyaZombieOutbreakPhase : byte
{
    None = 0,
    Preparation = 1,
    Assault = 2,
    AssaultSecond = 3,
    Evacuation = 4,
}

[Serializable, NetSerializable]
public sealed class MriyaZombieOutbreakHudEvent(
    MriyaZombieOutbreakPhase phase,
    int phaseNumber,
    int phaseCount,
    TimeSpan phaseEndsAt,
    TimeSpan phaseDuration,
    NetEntity? evacuationTarget) : EntityEventArgs
{
    public readonly MriyaZombieOutbreakPhase Phase = phase;
    public readonly int PhaseNumber = phaseNumber;
    public readonly int PhaseCount = phaseCount;
    public readonly TimeSpan PhaseEndsAt = phaseEndsAt;
    public readonly TimeSpan PhaseDuration = phaseDuration;

    public readonly NetEntity? EvacuationTarget = evacuationTarget;
}
