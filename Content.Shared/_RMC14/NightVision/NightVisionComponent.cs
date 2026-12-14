using Content.Shared.Alert;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._RMC14.NightVision;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
[Access(typeof(SharedNightVisionSystem))]
public sealed partial class NightVisionComponent : Component
{
    [DataField]
    public ProtoId<AlertPrototype>? Alert;

    [DataField, AutoNetworkedField]
    public NightVisionState State = NightVisionState.Full;

    [DataField, AutoNetworkedField]
    public bool Overlay;

    [DataField, AutoNetworkedField]
    public bool Innate;

    [DataField, AutoNetworkedField]
    public bool SeeThroughContainers;

    [DataField, AutoNetworkedField]
    public bool Green;

    [DataField, AutoNetworkedField]
    public bool Mesons;

    [DataField, AutoNetworkedField]
    public bool BlockScopes;

    [DataField, AutoNetworkedField]
    public bool OnlyHalf;
}

[Serializable, NetSerializable]
public enum NightVisionState
{
    Off,
    Half,
    ThreeQuarters,
    Full,
}

[Serializable, NetSerializable]
public enum NightVisionColor
{
    Green,
    Orange,
    White,
    Yellow,
    Red,
    Blue,
}

public static class NightVisionColorExtensions
{
    public static Color ToColor(this NightVisionColor color)
    {
        return color switch
        {
            // Mriya start. Наші власні кольори
            NightVisionColor.Orange => new Color(1.0f, 0.5f, 0.08f), // (0.6f, 0.42f, 0.05f) в оригіналі
            NightVisionColor.White => new Color(0.5f, 0.9f, 1.0f), // (0.35f, 0.35f, 0.35f) в оригіналі
            NightVisionColor.Yellow => new Color(1.0f, 0.92f, 0.08f), // (1.0f, 1.0f, 0.08f) в оригіналі
            NightVisionColor.Red => new Color(1.0f, 0.2f, 0.2f), // (1.0f, 0.08f, 0.08f) в оригіналі
            NightVisionColor.Blue => new Color(0.1f, 0.55f, 1.0f), // (0.08f, 0.45f, 0.42f) в оригіналі
            // Mriya end
            _ => new Color(0.22f, 1.0f, 0.08f),                        // #39FF14 (Green/Default)
        };
    }
}
