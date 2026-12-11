using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Zombies;

[RegisterComponent]
public sealed partial class MriyaSeveredPartTintComponent : Component
{
}

[Serializable, NetSerializable]
public enum MriyaSeveredPartVisuals : byte
{
    SkinTint,
}
