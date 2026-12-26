using System.Numerics;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Aircraft;

/// <summary>
/// Pylons (container slots holding missile items), the selected weapon and countermeasures.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetWeaponsComponent : Component
{
    /// <summary>Container slot ids, one per pylon.</summary>
    [DataField]
    public List<string> Pylons = new() { "pylon_1", "pylon_2", "pylon_3", "pylon_4", "pylon_5", "pylon_6" };

    /// <summary>The built-in gun is selected (it's first in the Q cycle).</summary>
    [DataField, AutoNetworkedField]
    public bool GunSelected = true;

    /// <summary>Pylon item prototype currently selected (Q cycles through what's loaded).</summary>
    [DataField, AutoNetworkedField]
    public EntProtoId? Selected;

    /// <summary>How many of <see cref="Selected"/> are on the pylons.</summary>
    [ViewVariables, AutoNetworkedField]
    public int SelectedCount;

    /// <summary>Launch conditions for the selected missile are met (IR tone / radar lock).</summary>
    [ViewVariables, AutoNetworkedField]
    public bool Ready;

    // Mriya. autocannon

    [DataField, AutoNetworkedField]
    public int GunAmmo = 500;

    [DataField, AutoNetworkedField]
    public int GunMaxAmmo = 500;

    /// <summary>Rounds per second while Space is held.</summary>
    [DataField]
    public float GunRate = 15f;

    /// <summary>Added to the jet's speed, tiles/s.</summary>
    [DataField]
    public float GunMuzzleSpeed = 40f;

    /// <summary>Round drop, m/s².</summary>
    [DataField]
    public float GunGravity = 30f;

    [DataField]
    public float GunLifetime = 1.3f;

    /// <summary>Degrees of random spread.</summary>
    [DataField]
    public float GunSpread = 1.5f;

    /// <summary>Warhead strength per round against jets (MRJetSystem.HitJet).</summary>
    [DataField]
    public float GunAirHE = 12f;

    /// <summary>Hits on a jet within this many tiles / meters.</summary>
    [DataField]
    public float GunAirRadius = 1.2f;

    [DataField]
    public float GunAirAltitude = 30f;

    /// <summary>Damage to everything damageable around a ground impact.</summary>
    [DataField]
    public DamageSpecifier GunGroundDamage = new() { DamageDict = new() { { "Piercing", 30 } } };

    [DataField]
    public float GunGroundRadius = 0.6f;

    [DataField]
    public SoundSpecifier? GunSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Gunshots/minigun.ogg");

    [DataField]
    public EntProtoId? GunImpactEffect;

    [ViewVariables]
    public float GunAccumulator;

    [ViewVariables]
    public TimeSpan NextGunSound;

    // Mriya. targeting pod / laser

    [DataField, AutoNetworkedField]
    public bool LaserOn;

    /// <summary>
    /// Designated, but the pod can't see the spot right now (turned away / out of range).
    /// The spot comes back by itself once it can.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool LaserMasked;

    /// <summary>Map position of the laser spot.</summary>
    [DataField, AutoNetworkedField]
    public Vector2 LaserPosition;

    /// <summary>Targeting pod range (look and laser), tiles.</summary>
    [DataField]
    public float TgpRange = 120f;

    /// <summary>Targeting pod camera, while the pod window is open. Clients render its eye.</summary>
    [DataField, AutoNetworkedField]
    public EntityUid? TgpCamera;

    [DataField]
    public EntProtoId TgpCameraProto = "MRJetTgpCamera";

    [DataField]
    public float TgpMinZoom = 0.4f;

    [DataField]
    public float TgpMaxZoom = 1.5f;

    /// <summary>Targeting pod gimbal, degrees either side of the nose (it can look well behind).</summary>
    [DataField]
    public float TgpHalfAngle = 150f;

    [DataField]
    public EntProtoId LaserSpot = "MRJetLaserSpot";

    [ViewVariables]
    public EntityUid? LaserSpotEntity;

    [DataField, AutoNetworkedField]
    public int Flares = 30;

    [DataField, AutoNetworkedField]
    public int MaxFlares = 30;

    [DataField, AutoNetworkedField]
    public int Chaff = 30;

    [DataField, AutoNetworkedField]
    public int MaxChaff = 30;

    [DataField]
    public EntProtoId Flare = "MRJetFlare";

    [DataField]
    public EntProtoId ChaffCloud = "MRJetChaff";

    [DataField]
    public TimeSpan LoadDelay = TimeSpan.FromSeconds(3);

    [DataField]
    public TimeSpan CountermeasureCooldown = TimeSpan.FromSeconds(0.3);

    [ViewVariables]
    public TimeSpan NextCountermeasure;

    [DataField]
    public SoundSpecifier? LoadSound = new SoundPathSpecifier("/Audio/Weapons/Guns/MagIn/batrifle_magin.ogg");

    [DataField]
    public SoundSpecifier? CountermeasureSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Gunshots/grenade_launcher.ogg");

    /// <summary>Played to the pilot while an IR missile is selected and has a tone.</summary>
    [DataField]
    public SoundSpecifier? IrToneSound;
}

[Serializable, NetSerializable]
public enum MRMissileSeeker : byte
{
    /// <summary>AIM-9: homes on engine heat on its own. Afterburner = easy target. Fooled by flares.</summary>
    Infrared,
    /// <summary>AIM-7: rides the launcher's STT lock the whole way. Lose the lock and it goes dumb.</summary>
    SemiActive,
    /// <summary>AIM-120: launcher's radar guides it, close in its own small radar takes over. Fooled by chaff.</summary>
    Active,
}

[Serializable, NetSerializable]
public enum MRDecoyKind : byte
{
    Flare,
    Chaff,
}

/// <summary>A missile as an item: what gets carried to the jet and clicked into a pylon.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class MRMissileItemComponent : Component
{
    /// <summary>The flying missile spawned on launch.</summary>
    [DataField(required: true)]
    public EntProtoId Missile;

    /// <summary>Short HUD name, e.g. AIM-9.</summary>
    [DataField(required: true)]
    public LocId HudName;

    /// <summary>Can go on an ejector rack. False = only straight on a pylon (big stuff).</summary>
    [DataField]
    public bool Rackable = true;

    /// <summary>Rocket pods: how many times it can fire before the pod is spent.</summary>
    [DataField]
    public int Shots = 1;

    [ViewVariables]
    public int ShotsFired;
}

/// <summary>
/// Double / triple ejector rack: goes on an empty pylon like a munition and holds up to <see cref="Capacity"/>
/// rackable munitions of its own. Comes off only when empty.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class MRJetEjectorRackComponent : Component
{
    [DataField]
    public int Capacity = 3;

    [DataField]
    public string ContainerId = "rack";
}

/// <summary>Refills flares or chaff when used on a jet.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class MRJetCountermeasureRefillComponent : Component
{
    [DataField]
    public MRDecoyKind Kind = MRDecoyKind.Flare;

    [DataField]
    public int Amount = 30;
}

/// <summary>Autocannon ammo box: used on a jet to reload the gun.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class MRJetGunAmmoRefillComponent : Component
{
    [DataField]
    public int Amount = 250;
}

/// <summary>
/// A missile in flight. Moves like a jet (pseudo altitude, set position each tick, no physics).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRMissileComponent : Component
{
    [DataField]
    public MRMissileSeeker Seeker;

    /// <summary>Warhead strength, passed to MRJetSystem.HitJet.</summary>
    [DataField]
    public float HE = 60f;

    [DataField, AutoNetworkedField]
    public float Altitude;

    [ViewVariables]
    public float Speed;

    /// <summary>Added to the launcher's speed at launch (tiles/s).</summary>
    [DataField]
    public float LaunchSpeed = 6f;

    [DataField]
    public float MaxSpeed = 32f;

    [DataField]
    public float Acceleration = 20f;

    /// <summary>Speed lost per second after the motor burns out.</summary>
    [DataField]
    public float Drag = 3f;

    /// <summary>Below this the missile falls out of the sky.</summary>
    [DataField]
    public float MinSpeed = 10f;

    [DataField]
    public TimeSpan BurnTime = TimeSpan.FromSeconds(4);

    [DataField]
    public TimeSpan Lifetime = TimeSpan.FromSeconds(14);

    /// <summary>Degrees per second.</summary>
    [DataField]
    public float TurnRate = 140f;

    /// <summary>Meters per second.</summary>
    [DataField]
    public float ClimbRate = 500f;

    /// <summary>
    /// Fuze: goes off when any airborne jet is this close, in tiles, counting the height difference
    /// (<see cref="MRBallistics.MetersPerTile"/> m of height = 1 tile).
    /// </summary>
    [DataField]
    public float ProximityRadius = 2.5f;

    /// <summary>Jets this close (tiles, 3D) to the blast get hit. Ones that aren't the target take half.</summary>
    [DataField]
    public float BlastRadius = 3f;

    /// <summary>Steepest climb as a fraction of its speed (0.8 ≈ 53°).</summary>
    [DataField]
    public float MaxClimbRatio = 0.8f;

    /// <summary>Speed (tiles/s) lost per tile of height climbed.</summary>
    [DataField]
    public float ClimbBleed = 0.3f;

    /// <summary>No fuzing for this long after launch (so it doesn't blow up its own jet).</summary>
    [DataField]
    public TimeSpan ArmTime = TimeSpan.FromSeconds(0.6);

    /// <summary>Seeker cone, degrees either side of the missile's nose (IR seeker / active radar).</summary>
    [DataField]
    public float SeekerHalfAngle = 15f;

    /// <summary>
    /// How far off the nose the seeker keeps tracking once it has the target (degrees).
    /// The lock cone above is only for picking up a target.
    /// </summary>
    [DataField]
    public float SeekerGimbal = 60f;

    /// <summary>Proportional navigation constant: turn this many times the line-of-sight rate (3–5 is typical).</summary>
    [DataField]
    public float Navigation = 4f;

    /// <summary>Extra pull toward the lead point, per second of angle error.</summary>
    [DataField]
    public float PursuitGain = 1.5f;

    [ViewVariables]
    public Angle? LastLos;

    /// <summary>Seeker range in tiles (IR: for an engine at normal heat; active: its own radar).</summary>
    [DataField]
    public float SeekerRange = 25f;

    /// <summary>Semi-active: how far off the nose the missile can still follow the launcher's lock.</summary>
    [DataField]
    public float GuidanceHalfAngle = 70f;

    /// <summary>Active: goes pitbull (own radar) this close to the target's last known position.</summary>
    [DataField]
    public float ActiveRange = 15f;

    /// <summary>Active: chance per chaff cloud to grab the chaff instead.</summary>
    [DataField]
    public float ChaffChance = 0.4f;

    /// <summary>Lead: aim this fraction of time-to-go ahead of the target.</summary>
    [DataField]
    public float Lead = 0.6f;

    [ViewVariables]
    public EntityUid? Launcher;

    [ViewVariables]
    public EntityUid? Target;

    /// <summary>Active: own radar is on (pitbull).</summary>
    [ViewVariables, AutoNetworkedField]
    public bool Pitbull;

    [ViewVariables]
    public Vector2? LastKnown;

    [ViewVariables]
    public float LastKnownAltitude;

    [ViewVariables]
    public TimeSpan LaunchedAt;

    [DataField]
    public float LowMax = 200f;

    [DataField]
    public SoundSpecifier? LaunchSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Gunshots/rocket_launcher.ogg");

    [DataField]
    public SoundSpecifier? ExplodeSound = new SoundPathSpecifier("/Audio/Effects/explosion_small1.ogg");
}

/// <summary>Flare or chaff cloud: drifts, sinks, burns out. Missiles may chase it.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRDecoyComponent : Component
{
    [DataField]
    public MRDecoyKind Kind;

    /// <summary>IR heat (flares). A jet engine is 1, afterburner 3.</summary>
    [DataField]
    public float Heat = 2.5f;

    [DataField, AutoNetworkedField]
    public float Altitude;

    [ViewVariables]
    public Vector2 Velocity;

    [DataField]
    public float SinkRate = 15f;

    /// <summary>Velocity lost per second (fraction).</summary>
    [DataField]
    public float Damping = 0.8f;

    [DataField]
    public TimeSpan Lifetime = TimeSpan.FromSeconds(3);

    [ViewVariables]
    public TimeSpan DieAt;
}

[Serializable, NetSerializable]
public sealed partial class MRJetLoadMissileDoAfterEvent : SimpleDoAfterEvent;

/// <summary>Take one munition (or an empty rack) off the jet into the user's hand.</summary>
[Serializable, NetSerializable]
public sealed partial class MRJetUnloadMissileDoAfterEvent : DoAfterEvent
{
    [DataField]
    public NetEntity Item;

    public MRJetUnloadMissileDoAfterEvent(NetEntity item)
    {
        Item = item;
    }

    public MRJetUnloadMissileDoAfterEvent()
    {
    }

    public override DoAfterEvent Clone() => this;
}