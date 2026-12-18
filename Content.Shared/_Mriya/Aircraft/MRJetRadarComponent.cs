using System.Numerics;
using Content.Shared._RMC14.Weapons.Ranged.IFF;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Aircraft;

/// <summary>
/// Nose radar + radar warning receiver. Lives on the jet next to <see cref="MRJetComponent"/>.
/// The server scans a few times per second and sends contacts (positions included, they are usually outside PVS).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetRadarComponent : Component
{
    [DataField, AutoNetworkedField]
    public bool On;

    [DataField, AutoNetworkedField]
    public MRRadarMode Mode = MRRadarMode.RWS;

    /// <summary>Search mode to fall back to when a lock is dropped.</summary>
    [DataField, AutoNetworkedField]
    public MRRadarMode SearchMode = MRRadarMode.RWS;

    [DataField, AutoNetworkedField]
    public EntityUid? Lock;

    /// <summary>Contacts seen in the last scan. In STT only the locked target.</summary>
    [ViewVariables, AutoNetworkedField]
    public List<MRRadarContact> Contacts = new();

    /// <summary>Radars painting this jet right now.</summary>
    [ViewVariables, AutoNetworkedField]
    public List<MRRwrContact> Rwr = new();

    /// <summary>
    /// IFF transponder code: the faction of whoever last sat in the jet.
    /// Jets with the same code see each other as friendly.
    /// </summary>
    [DataField, AutoNetworkedField]
    public EntProtoId<IFFFactionComponent>? IffFaction;

    /// <summary>
    /// IFF station: friendly jets within this range are shown in every direction (datalink),
    /// even with the radar off. Needs the engine running and the radar part alive.
    /// </summary>
    [DataField]
    public float IffRange = 160f;

    /// <summary>Optical station: sees missiles coming within this range (tiles) in the front hemisphere.</summary>
    [DataField]
    public float OpticsRange = 40f;

    /// <summary>Optical station field of view, degrees either side of the nose.</summary>
    [DataField]
    public float OpticsHalfAngle = 100f;

    /// <summary>Chance per chaff cloud that each radar locked on you loses the lock.</summary>
    [DataField]
    public float ChaffBreakLock = 0.35f;

    /// <summary>Multiplies every mode's range.</summary>
    [DataField]
    public float RangeScale = 1f;

    /// <summary>Range at 0 radar health (just before it dies).</summary>
    [DataField]
    public float DamagedRange = 0.5f;

    /// <summary>
    /// Ground clutter: a target below you has the colony behind it, so it shows up at this fraction of range.
    /// </summary>
    [DataField]
    public float LookDownFactor = 0.6f;

    /// <summary>Extra clutter for targets in the low band (right above the ground), stacks with look-down.</summary>
    [DataField]
    public float LowBandFactor = 0.6f;

    /// <summary>A radar warning receiver hears a beam this many times farther than the radar can see with it.</summary>
    [DataField]
    public float RwrRangeFactor = 1.5f;

    /// <summary>Velocity search only shows targets closing faster than this (tiles/s).</summary>
    [DataField]
    public float VsMinClosure = 1f;

    /// <summary>How long a lock survives without detecting the target.</summary>
    [DataField]
    public TimeSpan LockGrace = TimeSpan.FromSeconds(1.5);

    [ViewVariables]
    public TimeSpan LockLastSeen;

    [ViewVariables]
    public int LockCycle;

    [DataField]
    public SoundSpecifier? RwrSearchSound = new SoundPathSpecifier("/Audio/Machines/twobeep.ogg");

    [DataField]
    public SoundSpecifier? RwrLockSound = new SoundPathSpecifier("/Audio/Machines/Nuke/general_beep.ogg");

    [DataField]
    public TimeSpan RwrLockInterval = TimeSpan.FromSeconds(0.4);
}

[Serializable, NetSerializable]
public enum MRRadarMode : byte
{
    /// <summary>Range While Search: long range, wide, plain blips.</summary>
    RWS,
    /// <summary>Track While Scan: shorter, tracks a few targets (heading shown) while still scanning.</summary>
    TWS,
    /// <summary>Single Target Track: locked on one target. Needed for AIM-7.</summary>
    STT,
    /// <summary>Velocity Search: only closing targets, at extra range; Doppler cuts through clutter.</summary>
    VS,
    /// <summary>Air Combat Maneuvering: short range, locks the first thing it sees.</summary>
    ACM,
    /// <summary>ACM, very narrow, straight ahead.</summary>
    Boresight,
    /// <summary>ACM, narrow strip that covers a tall slice of altitude.</summary>
    VerticalScan,
    /// <summary>ACM, the HUD's field of view.</summary>
    HudScan,
}

[Serializable, NetSerializable]
public enum MRRwrLevel : byte
{
    Search,
    Track,
    /// <summary>Optical station saw a missile coming (any seeker type).</summary>
    Launch,
    Lock,
    /// <summary>An active radar missile's own seeker is painting you.</summary>
    Missile,
}

[Serializable, NetSerializable]
public record struct MRRadarContact(NetEntity Id, Vector2 Position, float Altitude, Angle Heading, float Speed, bool Tracked, bool Friendly);

[Serializable, NetSerializable]
public record struct MRRwrContact(NetEntity Source, Vector2 Position, MRRwrLevel Level);

/// <param name="Range">Tiles.</param>
/// <param name="HalfAngle">Degrees either side of the nose.</param>
/// <param name="AltitudeWindow">Meters above or below you.</param>
/// <param name="Tracks">How many contacts get full tracks (heading/speed).</param>
public readonly record struct MRRadarModeInfo(
    float Range,
    float HalfAngle,
    float AltitudeWindow,
    int Tracks,
    bool AutoLock,
    bool ClosingOnly);

public static class MRRadarModes
{
    /// <summary>What M cycles through. STT is entered by locking.</summary>
    public static readonly MRRadarMode[] Cycle =
    {
        MRRadarMode.RWS,
        MRRadarMode.TWS,
        MRRadarMode.VS,
        MRRadarMode.ACM,
        MRRadarMode.Boresight,
        MRRadarMode.VerticalScan,
        MRRadarMode.HudScan,
    };

    public static MRRadarModeInfo Get(MRRadarMode mode)
    {
        return mode switch
        {
            MRRadarMode.RWS => new MRRadarModeInfo(120f, 60f, 3000f, 0, false, false),
            MRRadarMode.TWS => new MRRadarModeInfo(90f, 40f, 2000f, 4, false, false),
            MRRadarMode.STT => new MRRadarModeInfo(120f, 60f, 4000f, 1, false, false),
            MRRadarMode.VS => new MRRadarModeInfo(160f, 60f, 3000f, 0, false, true),
            MRRadarMode.ACM => new MRRadarModeInfo(20f, 15f, 1000f, 1, true, false),
            MRRadarMode.Boresight => new MRRadarModeInfo(20f, 3f, 500f, 1, true, false),
            MRRadarMode.VerticalScan => new MRRadarModeInfo(20f, 5f, 4000f, 1, true, false),
            MRRadarMode.HudScan => new MRRadarModeInfo(20f, 20f, 1000f, 1, true, false),
            _ => new MRRadarModeInfo(0f, 0f, 0f, 0, false, false),
        };
    }

    public static bool IsSearch(MRRadarMode mode)
    {
        return mode is MRRadarMode.RWS or MRRadarMode.TWS or MRRadarMode.VS;
    }

    /// <summary>Radar works: switched on, engine powering it, radar part alive.</summary>
    public static bool Working(MRJetComponent jet, MRJetRadarComponent radar)
    {
        return radar.On &&
               MRJetHelpers.EngineWorking(jet) &&
               MRJetHelpers.PartRatio(jet, MRJetPart.Radar) > 0f;
    }

    /// <summary>IFF station works: engine powering it, radar part (shared electronics) alive. Radar can be off.</summary>
    public static bool IffWorking(MRJetComponent jet)
    {
        return MRJetHelpers.EngineWorking(jet) && MRJetHelpers.PartRatio(jet, MRJetPart.Radar) > 0f;
    }

    /// <summary>Nominal range of the current mode for this jet (before clutter).</summary>
    public static float Range(MRJetComponent jet, MRJetRadarComponent radar, MRRadarModeInfo info)
    {
        var health = MRJetHelpers.PartRatio(jet, MRJetPart.Radar);
        return info.Range * radar.RangeScale * MathHelper.Lerp(radar.DamagedRange, 1f, health);
    }
}