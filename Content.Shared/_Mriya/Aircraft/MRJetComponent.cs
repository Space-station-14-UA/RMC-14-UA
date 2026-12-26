using System.Numerics;
using Content.Shared.Whitelist;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Content.Shared.Chemistry.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Tools;
using Robust.Shared.Physics;

namespace Content.Shared._Mriya.Aircraft;

/// <summary>
/// A jet: its own top-down flight model instead of RMC vehicle tile movement.
/// Altitude is a number (meters) on the same map, split into pseudo z-levels (<see cref="MRAltitudeBand"/>):
/// ground, low (seen translucent + heard from the ground), mid (only heard), high (neither).
/// Server moves it; the client only reads this state for visuals, sound, arrows and the HUD.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetComponent : Component
{
    #region Config

    /// <summary>
    /// Who can climb in. Null = anyone.
    /// </summary>
    [DataField]
    public EntityWhitelist? PilotWhitelist;

    /// <summary>Tiles per second at full throttle.</summary>
    [DataField]
    public float MaxSpeed = 14f;

    /// <summary>Tiles per second², speeding up.</summary>
    [DataField]
    public float Acceleration = 2.5f;

    /// <summary>Tiles per second², slowing down (less throttle, dead engine).</summary>
    [DataField]
    public float Drag = 1.2f;

    /// <summary>Throttle change per second while Shift / Ctrl is held.</summary>
    [DataField]
    public float ThrottleRate = 0.5f;

    /// <summary>Ground speed needed before pulling up (W) lifts off.</summary>
    [DataField]
    public float TakeoffSpeed = 7f;

    /// <summary>Below this airborne, the jet stalls and drops.</summary>
    [DataField]
    public float StallSpeed = 6f;

    /// <summary>Meters per second lost at zero speed while stalled (less, closer to stall speed).</summary>
    [DataField]
    public float StallSink = 60f;

    /// <summary>Touching down faster than this (tiles/s) is a crash.</summary>
    [DataField]
    public float LandingMaxSpeed = 8f;

    /// <summary>Touching down sinking faster than this (m/s) is a crash.</summary>
    [DataField]
    public float LandingMaxSink = 40f;

    /// <summary>Hitting a wall while taxiing at this speed or more is a crash; slower just stops.</summary>
    [DataField]
    public float TaxiCrashSpeed = 5f;

    /// <summary>Degrees per second in the air.</summary>
    [DataField]
    public float TurnRate = 90f;

    /// <summary>Degrees per second on the ground (scaled down when barely moving).</summary>
    [DataField]
    public float TaxiTurnRate = 60f;

    /// <summary>Meters per second climbing / diving at full pitch and max speed.</summary>
    [DataField]
    public float ClimbRate = 120f;

    /// <summary>Below this altitude nose-down input is scaled down for easier landings.</summary>
    [DataField]
    public float LandingPitchAltitude = 150f;

    /// <summary>Nose-down multiplier at the ground; blends to 1 at <see cref="LandingPitchAltitude"/>.</summary>
    [DataField]
    public float LandingPitchScale = 0.1f;

    /// <summary>Meters per second lost gliding with a dead engine.</summary>
    [DataField]
    public float GlideSink = 8f;

    /// <summary>Top of the low band (meters). Ground observers see and hear jets below this.</summary>
    [DataField]
    public float LowMax = 200f;

    /// <summary>Top of the mid band (meters). Ground observers only hear jets below this.</summary>
    [DataField]
    public float MidMax = 2000f;

    [DataField]
    public float MaxAltitude = 8000f;

    /// <summary>Half size (tiles) of the area checked for walls when taxiing / landing.</summary>
    [DataField]
    public float FootprintRadius = 0.9f;

    /// <summary>Two airborne jets closer than this (tiles) ...</summary>
    [DataField]
    public float CollisionRadius = 1.5f;

    /// <summary>... and within this many meters of altitude collide.</summary>
    [DataField]
    public float CollisionAltitude = 25f;

    /// <summary>Mid-air collision outcome weights.</summary>
    [DataField]
    public int CollisionExplodeWeight = 1;

    [DataField]
    public int CollisionEngineWeight = 1;

    [DataField]
    public int CollisionFuselageWeight = 1;

    /// <summary>Broken fuselage: degrees per second of spin and meters per second of altitude lost.</summary>
    [DataField]
    public float SpinRate = 240f;

    [DataField]
    public float SpinSink = 45f;

    /// <summary>
    /// Pilot's camera zoom per band: higher up, the ground looks smaller (the client keeps jets their size).
    /// </summary>
    [DataField]
    public Vector2 PilotZoom = new(1.75f, 1.75f);

    [DataField]
    public Vector2 MidZoom = new(2.25f, 2.25f);

    [DataField]
    public Vector2 HighZoom = new(2.75f, 2.75f);

    /// <summary>
    /// Spawned on the jet: the seat (Strap) and what's drawn over the cockpit. Only its own pixels are clickable.
    /// </summary>
    [DataField]
    public EntProtoId? Canopy;

    [DataField, AutoNetworkedField]
    public EntityUid? CanopyEntity;

    /// <summary>
    /// Where the canopy (and the seat) sits, from the jet's centre, nose = south.
    /// The canopy sprite gets the opposite offset so it still lines up with the jet.
    /// </summary>
    [DataField]
    public Vector2 CanopyOffset = new(0, -2);

    /// <summary>Ground crash explosion (RMC explosion type).</summary>
    [DataField]
    public string CrashExplosion = "RMC";

    [DataField]
    public float CrashIntensity = 150f;

    [DataField]
    public float CrashSlope = 10f;

    [DataField]
    public float CrashMaxTileIntensity = 30f;

    /// <summary>0 = the crash doesn't break floor tiles.</summary>
    [DataField]
    public float CrashTileBreakScale;

    [DataField]
    public EntProtoId? Wreck;

    [DataField]
    public SoundSpecifier? CrashSound = new SoundPathSpecifier("/Audio/_RMC14/Dropship/dropship_crash.ogg");

    [DataField]
    public SoundSpecifier? CollisionSound = new SoundPathSpecifier("/Audio/Effects/Shuttle/shuttle_impact1.ogg");

    [DataField]
    public SoundSpecifier? StartupSound = new SoundPathSpecifier("/Audio/_RMC14/Machines/Shuttle/engine_startup.ogg");

    [DataField]
    public SoundSpecifier? EjectSound = new SoundPathSpecifier("/Audio/_RMC14/Items/fulton.ogg");

    /// <summary>Client: loop only the pilot hears (the outside engine sound is off at high altitude).</summary>
    [DataField]
    public SoundSpecifier? CockpitSound = new SoundPathSpecifier("/Audio/Ambience/Objects/engine_hum.ogg");

    /// <summary>AmbientSound range / volume per band. High = off.</summary>
    [DataField]
    public float GroundSoundRange = 12f;

    [DataField]
    public float LowSoundRange = 25f;

    [DataField]
    public float MidSoundRange = 40f;

    [DataField]
    public float MidSoundVolume = -10f;

    /// <summary>Ground crash: this many fire patches at random spots within CrashFireRadius tiles.</summary>
    [DataField]
    public int CrashFireCount = 6;

    [DataField]
    public float CrashFireRadius = 3f;

    /// <summary>Size of each patch (RMC fire diamond range; 0 = one tile).</summary>
    [DataField]
    public int CrashFireRange = 1;

    [DataField]
    public EntProtoId CrashFire = "RMCTileFire";

    /// <summary>Null = the fire prototype's own intensity / duration.</summary>
    [DataField]
    public int? CrashFireIntensity;

    [DataField]
    public int? CrashFireDuration;

    #endregion

    #region State

    [DataField, AutoNetworkedField]
    public EntityUid? Pilot;

    [DataField, AutoNetworkedField]
    public MRJetState State = MRJetState.Grounded;

    /// <summary>0..1.</summary>
    [DataField, AutoNetworkedField]
    public float Throttle;

    /// <summary>Tiles per second along the heading (= the entity's world rotation).</summary>
    [DataField, AutoNetworkedField]
    public float Speed;

    /// <summary>Meters above the ground.</summary>
    [DataField, AutoNetworkedField]
    public float Altitude;

    /// <summary>Meters per second, for the HUD.</summary>
    [DataField, AutoNetworkedField]
    public float VerticalSpeed;

    [DataField, AutoNetworkedField]
    public bool EngineFailed;

    [DataField, AutoNetworkedField]
    public bool FuselageBroken;

    /// <summary>Server: what the pilot is holding right now.</summary>
    [ViewVariables]
    public MRJetButtons Buttons;

    /// <summary>How fast turn/pitch input grows toward a held key, per second (1 = full in 1 s).</summary>
    [DataField]
    public float InputRampUp = 2.5f;

    /// <summary>How fast turn/pitch input returns to centre after letting go, per second.</summary>
    [DataField]
    public float InputRampDown = 4f;

    /// <summary>Server: smoothed turn input, -1..1 (positive = left).</summary>
    [ViewVariables]
    public float TurnInput;

    /// <summary>Server: smoothed pitch input, -1..1 (positive = nose up).</summary>
    [ViewVariables]
    public float PitchInput;

    [ViewVariables]
    public bool PilotHadFov = true;

    [ViewVariables]
    public TimeSpan NextCollision;

    [ViewVariables]
    public MRAltitudeBand LastBand = MRAltitudeBand.Ground;

    [ViewVariables]
    public bool LastEngineOn;

    [DataField, AutoNetworkedField]
    public bool AirbrakeOpen;

    /// <summary>Extra deceleration per second while the airbrake is open.</summary>
    [DataField]
    public float AirbrakeDrag = 2.5f;

    /// <summary>Top speed multiplier while the airbrake is open.</summary>
    [DataField]
    public float AirbrakeSpeedFactor = 0.6f;

    [DataField]
    public string AirbrakeOpenState = "f223_airbreak-open";

    [DataField]
    public string AirbrakeClosedState = "f223_airbreak-closed";

    [DataField]
    public SoundSpecifier? AirbrakeSound;

    /// <summary>Autopilot: nose returns to level when pitch keys are released. Off = nose holds where it was left.</summary>
    [DataField, AutoNetworkedField]
    public bool AutoLevel = true;

    /// <summary>Autopilot: fly to and hold <see cref="TargetAltitude"/>; pitch keys move the target.</summary>
    [DataField, AutoNetworkedField]
    public bool AltitudeHold;

    [DataField, AutoNetworkedField]
    public float TargetAltitude;

    /// <summary>Pitch per meter of altitude error.</summary>
    [DataField]
    public float AltitudeHoldGain = 0.01f;

    /// <summary>How fast pitch keys move the target altitude, m/s.</summary>
    [DataField]
    public float TargetAltitudeRate = 200f;

    /// <summary>Altitude hold never targets lower than this.</summary>
    [DataField]
    public float AltitudeHoldMin = 50f;

    [DataField, AutoNetworkedField]
    public MRJetEngineState EngineState;

    /// <summary>Length of the startup sound; the engine runs after this.</summary>
    [DataField]
    public TimeSpan StartupTime = TimeSpan.FromSeconds(12);

    [DataField, AutoNetworkedField]
    public TimeSpan EngineReadyAt;

    [DataField]
    public SoundSpecifier? AfterburnerSound;

    [DataField]
    public float AfterburnerThreshold = 0.99f;

    [ViewVariables]
    public EntityUid? StartupStream;

    [ViewVariables]
    public EntityUid? AfterburnerStream;

    [DataField]
    public Dictionary<MRJetPart, float> PartMaxHealth = new()
    {
        { MRJetPart.Fuselage, 300f },
        { MRJetPart.Engine, 150f },
        { MRJetPart.FuelTank, 100f },
        { MRJetPart.Radar, 80f },
        { MRJetPart.Optics, 60f },
        { MRJetPart.Steering, 100f },
    };

    [DataField, AutoNetworkedField]
    public Dictionary<MRJetPart, float> PartHealth = new();

    /// <summary>Dice weights for what a nearby warhead hits.</summary>
    [DataField]
    public Dictionary<MRJetHit, int> HitWeights = new()
    {
        { MRJetHit.Nothing, 3 },
        { MRJetHit.Fuselage, 4 },
        { MRJetHit.Engine, 2 },
        { MRJetHit.FuelTank, 2 },
        { MRJetHit.Electronics, 2 },
        { MRJetHit.Steering, 2 },
        { MRJetHit.Pilot, 1 },
    };

    /// <summary>Fuselage pushed this far below 0 (fraction of max) explodes instead of spinning down.</summary>
    [DataField]
    public float FuselageOverkill = 0.5f;

    /// <summary>Multiplier for damage taken on the ground (bullets, explosions) before it hits the fuselage.</summary>
    [DataField]
    public float GroundDamageScale = 0.5f;

    [DataField]
    public ProtoId<DamageTypePrototype> PilotDamageType = "Piercing";

    [DataField]
    public float PilotDamageScale = 0.5f;

    /// <summary>Thrust at 0 engine health (just before it fails).</summary>
    [DataField]
    public float DamagedEngineThrust = 0.5f;

    /// <summary>Turn rate at 0 steering health.</summary>
    [DataField]
    public float DamagedSteeringFactor = 0.3f;

    [ViewVariables]
    public bool Crashed;

    [DataField]
    public string FuelSolution = "tank";

    [DataField]
    public string FuelReagent = "WeldingFuel";

    /// <summary>0..1 of the tank, for the HUD.</summary>
    [DataField, AutoNetworkedField]
    public float FuelFraction;

    [DataField]
    public float CruiseThrottle = 0.6f;

    /// <summary>Units/s while the engine runs, on top of throttle burn.</summary>
    [DataField]
    public float FuelBurnIdle = 0.05f;

    /// <summary>Units/s at full throttle, before the off-cruise penalty.</summary>
    [DataField]
    public float FuelBurnRate = 0.3f;

    /// <summary>Extra burn at idle or full throttle (×(1 + this)); 0 at cruise.</summary>
    [DataField]
    public float OffCruisePenalty = 1.5f;

    [DataField]
    public float AfterburnerFuelMultiplier = 4f;

    /// <summary>Units/s lost with the fuel tank at 0 health.</summary>
    [DataField]
    public float FuelLeakRate = 3f;

    [ViewVariables]
    public float FuelBurnAccumulator;

    [ViewVariables]
    public Entity<SolutionComponent>? FuelSolutionEnt;

    [DataField]
    public ProtoId<ToolQualityPrototype> RepairQuality = "Welding";

    [DataField]
    public TimeSpan RepairDelay = TimeSpan.FromSeconds(4);

    [DataField]
    public float RepairAmount = 50f;

    [DataField]
    public FixedPoint2 RepairFuel = FixedPoint2.New(2);

    [DataField]
    public SoundSpecifier? RepairSound = new SoundPathSpecifier("/Audio/Items/welder.ogg");

    /// <summary>Two-seater: the second person buckled into the canopy is the weapons officer.</summary>
    [DataField]
    public bool HasWso;

    [DataField, AutoNetworkedField]
    public EntityUid? Wso;

    /// <summary>Server: what the WSO is holding.</summary>
    [ViewVariables]
    public MRJetButtons WsoButtons;

    [ViewVariables]
    public bool WsoHadFov = true;

    /// <summary>Below this altitude ground damage (explosions etc.) still reaches the flying jet.</summary>
    [DataField]
    public float GroundHitAltitude = 50f;

    #endregion
}

/// <summary>
/// On the pilot while they sit in a jet: the client reads it to send input, draw the HUD and the arrows.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetPilotComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Jet;

    [DataField, AutoNetworkedField]
    public MRJetSeat Seat;

    /// <summary>Server: body type before boarding; the crew is Static while seated so nothing can throw them out.</summary>
    [ViewVariables]
    public BodyType PreviousBodyType = BodyType.KinematicController;
}

[Serializable, NetSerializable]
public enum MRJetState : byte
{
    Grounded,
    Airborne,
}

/// <summary>
/// Pseudo z-levels. Ground = on the map like anything else.
/// </summary>
[Serializable, NetSerializable]
public enum MRAltitudeBand : byte
{
    Ground,
    Low,
    Mid,
    High,
}

[Flags, Serializable, NetSerializable]
public enum MRJetButtons : uint 
{
    None = 0,
    ThrottleUp = 1 << 0,
    ThrottleDown = 1 << 1,
    PitchUp = 1 << 2,
    PitchDown = 1 << 3,
    Left = 1 << 4,
    Right = 1 << 5,
    Airbrake = 1 << 6,
    AutoLevel = 1 << 7,
    AltitudeHold = 1 << 8,
    Engine = 1 << 9,
    Radar = 1 << 10,
    RadarMode = 1 << 11,
    RadarLock = 1 << 12,
    RadarUnlock = 1 << 13,
    WeaponCycle = 1 << 14,
    Fire = 1 << 15,
    Flare = 1 << 16,
    Chaff = 1 << 17,
}

/// <summary>
/// Client -> server: the keys the pilot holds, sent when they change.
/// </summary>
[Serializable, NetSerializable]
public sealed class MRJetInputEvent(NetEntity jet, MRJetButtons buttons) : EntityEventArgs
{
    public readonly NetEntity Jet = jet;
    public readonly MRJetButtons Buttons = buttons;
}

/// <summary>
/// The jet's canopy (child entity, a Strap): buckling into it makes you the pilot,
/// unbuckling in the air ejects you. The client draws it like the jet, one layer above.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetCanopyComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Jet;
}

public static class MRJetHelpers
{
    public static Vector2 GetZoom(MRJetComponent jet, MRAltitudeBand band)
    {
        return band switch
        {
            MRAltitudeBand.Mid => jet.MidZoom,
            MRAltitudeBand.High => jet.HighZoom,
            _ => jet.PilotZoom,
        };
    }

    public static MRAltitudeBand GetBand(MRJetComponent jet)
    {
        if (jet.State == MRJetState.Grounded)
            return MRAltitudeBand.Ground;

        if (jet.Altitude < jet.LowMax)
            return MRAltitudeBand.Low;

        return jet.Altitude < jet.MidMax ? MRAltitudeBand.Mid : MRAltitudeBand.High;
    }


    public static float LandingPitchFactor(MRJetComponent jet)
    {
        if (jet.State != MRJetState.Airborne || jet.Altitude >= jet.LandingPitchAltitude)
            return 1f;

        var t = Math.Clamp(jet.Altitude / jet.LandingPitchAltitude, 0f, 1f);
        return MathHelper.Lerp(jet.LandingPitchScale, 1f, t);
    }

    public static bool EngineWorking(MRJetComponent jet)
    {
        return jet.EngineState == MRJetEngineState.Running && !jet.EngineFailed;
    }

    public static float PartRatio(MRJetComponent jet, MRJetPart part, bool clamp = true)
    {
        if (!jet.PartMaxHealth.TryGetValue(part, out var max) || max <= 0f)
            return 1f;

        var ratio = jet.PartHealth.GetValueOrDefault(part, max) / max;
        return clamp ? Math.Clamp(ratio, 0f, 1f) : ratio;
    }

    public static float EngineThrust(MRJetComponent jet)
    {
        return MathHelper.Lerp(jet.DamagedEngineThrust, 1f, PartRatio(jet, MRJetPart.Engine));
    }

    public static float SteeringFactor(MRJetComponent jet)
    {
        return MathHelper.Lerp(jet.DamagedSteeringFactor, 1f, PartRatio(jet, MRJetPart.Steering));
    }

    public const MRJetButtons FlightButtons =
        MRJetButtons.ThrottleUp | MRJetButtons.ThrottleDown | MRJetButtons.PitchUp | MRJetButtons.PitchDown |
        MRJetButtons.Left | MRJetButtons.Right | MRJetButtons.Airbrake | MRJetButtons.AutoLevel |
        MRJetButtons.AltitudeHold | MRJetButtons.Engine;

    public const MRJetButtons WsoButtons =
        MRJetButtons.Radar | MRJetButtons.RadarMode | MRJetButtons.RadarLock | MRJetButtons.RadarUnlock |
        MRJetButtons.WeaponCycle | MRJetButtons.Fire | MRJetButtons.Flare | MRJetButtons.Chaff;

    /// <summary>Alone: everything. With a WSO the pilot keeps flight, the gun trigger and countermeasures.</summary>
    public static MRJetButtons AllowedButtons(MRJetComponent jet, MRJetSeat seat)
    {
        if (seat == MRJetSeat.Wso)
            return WsoButtons;

        return jet.Wso == null
            ? (MRJetButtons) uint.MaxValue
            : FlightButtons | MRJetButtons.Fire | MRJetButtons.Flare | MRJetButtons.Chaff;
    }

    public static bool IsCrew(MRJetComponent jet, EntityUid? who)
    {
        return who != null && (who == jet.Pilot || who == jet.Wso);
    }

    public static bool HasCrew(MRJetComponent jet)
    {
        return jet.Pilot != null || jet.Wso != null;
    }

    public static IEnumerable<EntityUid> Crew(MRJetComponent jet)
    {
        if (jet.Pilot is { } pilot)
            yield return pilot;

        if (jet.Wso is { } wso)
            yield return wso;
    }
}

[Serializable, NetSerializable]
public enum MRJetEngineState : byte
{
    Off,
    Starting,
    Running,
}

[Serializable, NetSerializable]
public enum MRJetSeat : byte
{
    Pilot,
    Wso,
}