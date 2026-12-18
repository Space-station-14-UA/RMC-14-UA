using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mriya.Aircraft;
using Content.Shared._RMC14.Atmos;
using Content.Shared._RMC14.Rangefinder;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Bombs and unguided rockets after release. Ballistic in pseudo altitude; explode where altitude hits 0.
/// Laser-guided bombs steer sideways toward the nearest laser spot they can see (jet lasers or RMC ground lasers).
/// </summary>
public sealed class MRBombSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IPrototypeManager _prototype = default!;
    [Dependency] private readonly IComponentFactory _compFactory = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly ExplosionSystem _explosion = default!;
    [Dependency] private readonly SharedRMCFlammableSystem _flammable = default!;

    public void Release(EntProtoId proto, Entity<MRJetComponent> jet)
    {
        var xform = Transform(jet);
        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var forward = rot.ToWorldVec();

        var uid = Spawn(proto, new MapCoordinates(pos, xform.MapID));
        var bomb = EnsureComp<MRBombComponent>(uid);
        var speed = jet.Comp.Speed + bomb.LaunchSpeed;

        bomb.Launcher = jet;
        bomb.LaunchedAt = _timing.CurTime;
        bomb.Altitude = jet.Comp.Altitude;
        bomb.Velocity = forward * speed;
        bomb.VerticalSpeed = MRBallistics.LaunchVerticalSpeed(jet.Comp.Speed, jet.Comp.VerticalSpeed, speed, bomb.FollowNose);
        _transform.SetWorldRotation(uid, rot);
        Dirty(uid, bomb);
    }

    public bool IsLaserGuided(EntProtoId proto)
    {
        return _prototype.TryIndex(proto, out var entProto) &&
               entProto.TryGetComponent(out MRBombComponent? bomb, _compFactory) &&
               bomb.LaserGuided;
    }

    /// <summary>Any laser spot on this jet's map: its own, another jet's or a ground laser designator.</summary>
    public bool HasLaserSpot(EntityUid jet)
    {
        var map = Transform(jet).MapID;
        var spots = EntityQueryEnumerator<MRJetLaserSpotComponent, TransformComponent>();
        while (spots.MoveNext(out _, out _, out var xform))
        {
            if (xform.MapID == map)
                return true;
        }

        var lasers = EntityQueryEnumerator<LaserDesignatorTargetComponent, TransformComponent>();
        while (lasers.MoveNext(out _, out _, out var xform))
        {
            if (xform.MapID == map)
                return true;
        }

        return false;
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MRBombComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var bomb, out var xform))
        {
            if (now - bomb.LaunchedAt > bomb.Lifetime)
            {
                QueueDel(uid);
                continue;
            }

            var pos = _transform.GetWorldPosition(xform);
            if (bomb.LaserGuided)
                Steer(bomb, pos, xform.MapID, frameTime);

            bomb.VerticalSpeed -= bomb.Gravity * frameTime;
            bomb.Altitude += bomb.VerticalSpeed * frameTime;
            pos += bomb.Velocity * frameTime;

            _transform.SetMapCoordinates((uid, xform), new MapCoordinates(pos, xform.MapID));
            if (bomb.Velocity.LengthSquared() > 0.01f)
                _transform.SetWorldRotation(uid, new Angle(new Angle(bomb.Velocity).Theta + Math.PI / 2));

            Dirty(uid, bomb);

            if (bomb.Altitude <= 0f)
                Impact((uid, bomb), new MapCoordinates(pos, xform.MapID));
        }
    }

    /// <summary>
    /// Works out the horizontal velocity that lands it on the spot in the time it has left to fall,
    /// and corrects toward it at most <see cref="MRBombComponent.MaxSteer"/>. Wrong course or height → can't make it.
    /// </summary>
    private void Steer(MRBombComponent bomb, Vector2 pos, MapId map, float dt)
    {
        if (FindSpot(bomb, pos, map) is not { } spot ||
            !MRBallistics.TimeToGround(bomb.Altitude, bomb.VerticalSpeed, bomb.Gravity, out var time) ||
            time < 0.05f)
        {
            return;
        }

        var wanted = (spot - pos) / time;
        var correction = wanted - bomb.Velocity;
        var max = bomb.MaxSteer * dt;
        if (correction.Length() > max)
            correction = Vector2.Normalize(correction) * max;

        bomb.Velocity += correction;
    }

    /// <summary>Nearest visible laser spot; the launcher's own spot wins over everyone else's.</summary>
    private Vector2? FindSpot(MRBombComponent bomb, Vector2 pos, MapId map)
    {
        var heading = bomb.Velocity.LengthSquared() > 0.01f ? Vector2.Normalize(bomb.Velocity) : Vector2.Zero;
        var cos = MathF.Cos(bomb.SeekerHalfAngle * MathF.PI / 180f);
        Vector2? own = null;
        Vector2? any = null;
        var ownDistance = float.MaxValue;
        var anyDistance = float.MaxValue;

        bool Visible(Vector2 spot, out float distance)
        {
            var delta = spot - pos;
            distance = delta.Length();
            if (distance > bomb.SeekerRange)
                return false;

            return distance < 0.5f || heading == Vector2.Zero || Vector2.Dot(heading, delta / distance) >= cos;
        }

        var spots = EntityQueryEnumerator<MRJetLaserSpotComponent, TransformComponent>();
        while (spots.MoveNext(out _, out var spot, out var xform))
        {
            if (xform.MapID != map)
                continue;

            var at = _transform.GetWorldPosition(xform);
            if (!Visible(at, out var distance))
                continue;

            if (spot.Jet == bomb.Launcher && distance < ownDistance)
            {
                own = at;
                ownDistance = distance;
            }
            else if (distance < anyDistance)
            {
                any = at;
                anyDistance = distance;
            }
        }

        var lasers = EntityQueryEnumerator<LaserDesignatorTargetComponent, TransformComponent>();
        while (lasers.MoveNext(out _, out _, out var xform))
        {
            if (xform.MapID != map)
                continue;

            var at = _transform.GetWorldPosition(xform);
            if (Visible(at, out var distance) && distance < anyDistance)
            {
                any = at;
                anyDistance = distance;
            }
        }

        return own ?? any;
    }

    private void Impact(Entity<MRBombComponent> bomb, MapCoordinates coords)
    {
        var c = bomb.Comp;
        if (c.Fire is { } fire && _map.TryFindGridAt(coords, out var gridUid, out var grid))
        {
            var tile = _map.TileIndicesFor(gridUid, grid, coords);
            _flammable.SpawnFireDiamond(fire, _map.GridTileToLocal(gridUid, grid, tile), c.FireRange);
        }

        _explosion.QueueExplosion(coords, c.Explosion, c.Intensity, c.Slope, c.MaxTileIntensity,
            cause: bomb.Comp.Launcher, tileBreakScale: c.TileBreakScale, canCreateVacuum: false);

        QueueDel(bomb);
    }
}