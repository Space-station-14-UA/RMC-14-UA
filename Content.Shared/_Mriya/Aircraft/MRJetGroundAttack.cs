using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Aircraft;

/// <summary>
/// Bomb or unguided rocket in flight. Ballistic: keeps the jet's speed, falls with gravity (pseudo altitude).
/// Rockets start faster and along the flight path, so you have to dive at the target.
/// Laser-guided bombs steer sideways toward a laser spot, but only so much: release from the wrong
/// course or height and they still miss or land short.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRBombComponent : Component
{
    [DataField, AutoNetworkedField]
    public float Altitude;

    /// <summary>Tiles/s.</summary>
    [ViewVariables]
    public Vector2 Velocity;

    /// <summary>m/s, up is positive.</summary>
    [ViewVariables]
    public float VerticalSpeed;

    /// <summary>m/s².</summary>
    [DataField]
    public float Gravity = 120f;

    /// <summary>Added to the jet's speed along the nose at release (rockets).</summary>
    [DataField]
    public float LaunchSpeed;

    /// <summary>Starts along the jet's flight path instead of just inheriting its vertical speed (rockets).</summary>
    [DataField]
    public bool FollowNose;

    [DataField]
    public bool LaserGuided;

    /// <summary>Laser seeker: how far (tiles) and how far off the direction of travel (degrees) it sees a spot.</summary>
    [DataField]
    public float SeekerRange = 45f;

    [DataField]
    public float SeekerHalfAngle = 60f;

    /// <summary>Max sideways correction, tiles/s².</summary>
    [DataField]
    public float MaxSteer = 6f;

    [DataField]
    public string Explosion = "RMC";

    [DataField]
    public float Intensity = 80f;

    [DataField]
    public float Slope = 8f;

    [DataField]
    public float MaxTileIntensity = 20f;

    [DataField]
    public float TileBreakScale = 1f;

    /// <summary>Optional fire on impact (incendiary).</summary>
    [DataField]
    public EntProtoId? Fire;

    [DataField]
    public int FireRange = 2;

    [DataField]
    public TimeSpan Lifetime = TimeSpan.FromSeconds(40);

    [ViewVariables]
    public TimeSpan LaunchedAt;

    [ViewVariables]
    public EntityUid? Launcher;

    [DataField]
    public float LowMax = 200f;
}

/// <summary>A jet's laser spot on the ground (laser-guided bombs home on these and on RMC ground lasers).</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MRJetLaserSpotComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? Jet;
}

/// <summary>Server -> clients on the map: one autocannon round, for tracers. The server simulates the hit itself.</summary>
[Serializable, NetSerializable]
public sealed class MRJetGunShotEvent(MapId map, Vector2 start, Vector2 velocity, float altitude, float verticalSpeed, float gravity, float lifetime)
    : EntityEventArgs
{
    public readonly MapId Map = map;
    public readonly Vector2 Start = start;
    public readonly Vector2 Velocity = velocity;
    public readonly float Altitude = altitude;
    public readonly float VerticalSpeed = verticalSpeed;
    public readonly float Gravity = gravity;
    public readonly float Lifetime = lifetime;
}

/// <summary>Client -> server: laser the spot under the mouse, or switch the laser off (null).</summary>
[Serializable, NetSerializable]
public sealed class MRJetDesignateEvent(NetEntity jet, Vector2? position) : EntityEventArgs
{
    public readonly NetEntity Jet = jet;
    public readonly Vector2? Position = position;
}

/// <summary>
/// Client -> server: targeting pod window. Open = false closes it.
/// Look moves the pod camera (null keeps it); zoom is the camera zoom.
/// </summary>
[Serializable, NetSerializable]
public sealed class MRJetTgpEvent(NetEntity jet, bool open, Vector2? look, float zoom) : EntityEventArgs
{
    public readonly NetEntity Jet = jet;
    public readonly bool Open = open;
    public readonly Vector2? Look = look;
    public readonly float Zoom = zoom;
}

public static class MRBallistics
{
    /// <summary>
    /// How many meters of altitude count as one tile when height and map distance are mixed (3D seeker / fuze range).
    /// </summary>
    public const float MetersPerTile = 20f;

    /// <summary>
    /// Initial vertical speed of something leaving the jet at horizontal speed <paramref name="speed"/>.
    /// Along the nose: the jet's flight path angle (dive = steep). Otherwise: just the jet's vertical speed.
    /// </summary>
    public static float LaunchVerticalSpeed(float jetSpeed, float jetVerticalSpeed, float speed, bool followNose)
    {
        return followNose ? jetVerticalSpeed / MathF.Max(jetSpeed, 1f) * speed : jetVerticalSpeed;
    }

    /// <summary>Seconds until altitude reaches 0: alt + vz·t − g·t²/2 = 0. False if it never comes down.</summary>
    public static bool TimeToGround(float altitude, float verticalSpeed, float gravity, out float time)
    {
        time = 0f;
        if (altitude <= 0f)
            return true;

        if (gravity <= 0.001f)
        {
            if (verticalSpeed >= 0f)
                return false;

            time = altitude / -verticalSpeed;
            return true;
        }

        time = (verticalSpeed + MathF.Sqrt(verticalSpeed * verticalSpeed + 2f * gravity * altitude)) / gravity;
        return true;
    }
}і