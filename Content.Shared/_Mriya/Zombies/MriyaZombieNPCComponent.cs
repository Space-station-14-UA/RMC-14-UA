using Robust.Shared.GameStates;

namespace Content.Shared._Mriya.Zombies;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MriyaZombieNPCComponent : Component
{
    [DataField, AutoNetworkedField]
    public float DamagePerLimbLoss = 50f;

    [DataField, AutoNetworkedField]
    public float AccumulatedDamage;

    public EntityUid? LastAttacker;
}
