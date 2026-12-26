using Content.Shared.Humanoid.Prototypes;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mriya.Paradrop;

[RegisterComponent, NetworkedComponent]
public sealed partial class MriyaParadropBeaconComponent : Component
{
    [DataField]
    public string? Faction;

    [DataField]
    public bool Deployed;

    [DataField]
    public TimeSpan ArrivalTime;

    [DataField]
    public TimeSpan Delay = TimeSpan.FromMinutes(10);

    [DataField]
    public int Radius = 6;

    [DataField]
    public SoundSpecifier SelectSound = new SoundPathSpecifier("/Audio/Machines/high_tech_confirm.ogg");

    [DataField]
    public SoundSpecifier DeploySound = new SoundPathSpecifier("/Audio/Machines/high_tech_confirm.ogg");
}

[RegisterComponent, NetworkedComponent]
public sealed partial class MriyaParadropSpawnComponent : Component
{
    [DataField(required: true)]
    public List<EntProtoId> Roles = [];

    [DataField]
    public ProtoId<RandomHumanoidSettingsPrototype>? RandomHumanoidSettings;
}

[RegisterComponent]
public sealed partial class MriyaParadropOfferComponent : Component
{
    [DataField]
    public ProtoId<RandomHumanoidSettingsPrototype> Settings;

    [DataField]
    public string Name = string.Empty;
}
