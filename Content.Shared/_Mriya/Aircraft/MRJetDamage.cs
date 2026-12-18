using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Aircraft;

/// <summary>Parts of a jet with their own health.</summary>
[Serializable, NetSerializable]
public enum MRJetPart : byte
{
    Fuselage,
    Engine,
    FuelTank,
    Radar,
    Optics,
    Steering,
}

/// <summary>What a warhead going off near the jet ended up hitting.</summary>
[Serializable, NetSerializable]
public enum MRJetHit : byte
{
    Nothing,
    Fuselage,
    Pilot,
    Engine,
    FuelTank,
    Electronics,
    Steering,
}

[Serializable, NetSerializable]
public sealed partial class MRJetRepairDoAfterEvent : SimpleDoAfterEvent;