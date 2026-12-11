using Content.Shared._RMC14.Rules;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._Mriya.Rules.PlanetOnly;

[RegisterComponent]
public sealed partial class MriyaPlanetOnlyRuleComponent : Component
{
    [DataField]
    public bool DisableShipMap = true;

    [DataField]
    public EntProtoId<RMCPlanetMapPrototypeComponent>? Planet;

    [DataField]
    public ResPath? PlanetMap;

    [DataField]
    public bool CreateStation = true;

    [DataField]
    public EntProtoId? StationPrototype;

    [DataField]
    public string? StationName;

    public EntityUid? PlanetMapUid;

    public EntityUid? PlanetGrid;

    public EntityUid? PlanetStation;
}
