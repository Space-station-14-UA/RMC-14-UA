using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Paradrop;

[Serializable, NetSerializable]
public enum MriyaParadropBeaconUiKey
{
    Key,
}

[Serializable, NetSerializable]
public sealed class MriyaParadropBeaconState(bool deployed, string? factionName, TimeSpan? arrivesAt) : BoundUserInterfaceState
{
    public bool Deployed = deployed;
    public string? FactionName = factionName;
    public TimeSpan? ArrivesAt = arrivesAt;
}

[Serializable, NetSerializable]
public sealed class MriyaParadropBeaconSelectMessage(string faction) : BoundUserInterfaceMessage
{
    public string Faction = faction;
}
