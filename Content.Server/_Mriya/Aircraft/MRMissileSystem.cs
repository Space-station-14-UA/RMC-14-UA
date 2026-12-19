using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mriya.Aircraft;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Missiles and decoys in flight. Pseudo altitude like jets; guidance per seeker type; proximity fuze.
/// </summary>
public sealed class MRMissileSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly ExplosionSystem _explosion = default!;
    [Dependency] private readonly MRJetSystem _jet = default!;

    /// <summary>Engine heat seen by IR seekers.</summary>
    private const float EngineHeat = 1f;
    private const float AfterburnerHeat = 3f;
    private const float ColdEngineHeat = 0.2f;

    private readonly List<Entity<MRMissileComponent, TransformComponent>> _missiles = new();

    #region Launch

    public void Launch(EntProtoId proto, Entity<MRJetComponent> launcher, EntityUid? target)
    {
        var xform = Transform(launcher);
        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var uid = Spawn(proto, new MapCoordinates(pos + rot.ToWorldVec() * 2f, xform.MapID));
        _transform.SetWorldRotation(uid, rot);

        var m = EnsureComp<MRMissileComponent>(uid);
        m.Launcher = launcher;
        m.Target = target;
        m.Altitude = launcher.Comp.Altitude;
        m.Speed = launcher.Comp.Speed + m.LaunchSpeed;
        m.LaunchedAt = _timing.CurTime;

        // AIM-120 without a target goes out "maddog": own radar on from the start
        m.Pitbull = m.Seeker == MRMissileSeeker.Active && target == null;
        if (target != null && TryGetTargetState(target.Value, out var targetPos, out var targetAlt, out _))
        {
            m.LastKnown = targetPos;
            m.LastKnownAltitude = targetAlt;
        }

        Dirty(uid, m);
        _audio.PlayPvs(m.LaunchSound, uid);
    }

    /// <summary>
    /// The hottest-looking jet in the IR seeker cone off the launcher's nose.
    /// Heat stretches the seeker range: afterburner seen from much farther, a cold engine only up close.
    /// </summary>
    public EntityUid? FindIrTarget(Entity<MRJetComponent> launcher, MRMissileComponent missile)
    {
        var xform = Transform(launcher);
        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var forward = rot.ToWorldVec();

        EntityUid? best = null;
        var bestScore = 0f;
        var query = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var otherXform))
        {
            if (uid == launcher.Owner || jet.State != MRJetState.Airborne || otherXform.MapID != xform.MapID)
                continue;

            var heat = Heat(jet);
            var delta = _transform.GetWorldPosition(otherXform) - pos;
            if (!InCone(forward, delta, jet.Altitude - launcher.Comp.Altitude, missile.SeekerHalfAngle,
                    missile.SeekerRange * MathF.Sqrt(heat), out var distance))
            {
                continue;
            }

            var score = heat / MathF.Max(distance, 1f);
            if (score <= bestScore)
                continue;

            best = uid;
            bestScore = score;
        }

        return best;
    }

    #endregion

    #region Countermeasures

    /// <summary>
    /// Flare: every IR missile chasing this jet with the flare in its seeker may switch to it
    /// (chance = flare heat / (flare + engine heat), so afterburner makes flares weaker).
    /// Chaff: active missiles already on their own radar may grab the chaff.
    /// </summary>
    public void OnDecoyReleased(Entity<MRJetComponent> jet, Entity<MRDecoyComponent> decoy)
    {
        var decoyPos = _transform.GetWorldPosition(decoy);
        var query = EntityQueryEnumerator<MRMissileComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var missile, out var xform))
        {
            if (missile.Target != jet.Owner)
                continue;

            var (pos, rot) = _transform.GetWorldPositionRotation(xform);
            if (!InCone(rot.ToWorldVec(), decoyPos - pos, decoy.Comp.Altitude - missile.Altitude, missile.SeekerGimbal,
                    missile.SeekerRange * 2f, out _))
                continue;

            var chance = decoy.Comp.Kind switch
            {
                MRDecoyKind.Flare when missile.Seeker == MRMissileSeeker.Infrared =>
                    decoy.Comp.Heat / (decoy.Comp.Heat + Heat(jet.Comp)),
                MRDecoyKind.Chaff when missile.Seeker == MRMissileSeeker.Active && missile.Pitbull =>
                    missile.ChaffChance,
                _ => 0f,
            };

            if (chance > 0f && _random.Prob(Math.Clamp(chance, 0f, 1f)))
                missile.Target = decoy;
        }
    }

    #endregion

    public override void Update(float frameTime)
    {
        UpdateDecoys(frameTime);

        _missiles.Clear();
        var query = EntityQueryEnumerator<MRMissileComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var missile, out var xform))
        {
            _missiles.Add((uid, missile, xform));
        }

        var now = _timing.CurTime;
        foreach (var ent in _missiles)
        {
            if (!TerminatingOrDeleted(ent))
                Fly(ent, frameTime, now);
        }
    }

    private void Fly(Entity<MRMissileComponent, TransformComponent> ent, float dt, TimeSpan now)
    {
        var (uid, m, xform) = ent;
        var age = now - m.LaunchedAt;
        if (age > m.Lifetime)
        {
            QueueDel(uid);
            return;
        }

        // motor, then coast
        m.Speed = age < m.BurnTime
            ? MathF.Min(m.MaxSpeed, m.Speed + m.Acceleration * dt)
            : m.Speed - m.Drag * dt;

        if (m.Speed < m.MinSpeed)
        {
            QueueDel(uid);
            return;
        }

        var (pos, heading) = _transform.GetWorldPositionRotation(xform);
        var forward = heading.ToWorldVec();

        if (Guide(ent, pos, forward, out var aim, out var targetPos, out var aimAlt))
        {
            // proportional navigation: turn N times as fast as the line of sight rotates (= collision course),
            // plus a little pull toward the lead point so it doesn't drift off when the LOS barely moves
            var los = ToRotation(targetPos - pos);
            var losRate = m.LastLos is { } lastLos && dt > 0f
                ? Angle.ShortestDistance(lastLos, los).Theta / dt
                : 0.0;
            m.LastLos = los;

            var pursuit = Angle.ShortestDistance(heading, ToRotation(aim - pos)).Theta;
            var command = m.Navigation * losRate + m.PursuitGain * pursuit;
            var maxRate = m.TurnRate * Math.PI / 180.0;
            heading = new Angle(heading.Theta + Math.Clamp(command, -maxRate, maxRate) * dt);
            forward = heading.ToWorldVec();

            // climbing is limited by speed (it can't go straight up) and costs speed
            var maxClimb = MathF.Min(m.ClimbRate, m.Speed * MRBallistics.MetersPerTile * m.MaxClimbRatio) * dt;
            var climb = Math.Clamp(aimAlt - m.Altitude, -maxClimb, maxClimb);
            m.Altitude += climb;
            if (climb > 0f)
                m.Speed -= climb / MRBallistics.MetersPerTile * m.ClimbBleed;
        }
        else
        {
            m.LastLos = null;
        }

        var next = pos + forward * m.Speed * dt;
        _transform.SetMapCoordinates((uid, xform), new MapCoordinates(next, xform.MapID));
        _transform.SetWorldRotation(uid, heading);
        Dirty(uid, m);

        if (m.Altitude <= 0f)
        {
            _explosion.QueueExplosion(new MapCoordinates(next, xform.MapID), "RMC", m.HE / 4f, 5f, 10f,
                cause: uid, canCreateVacuum: false);
            QueueDel(uid);
            return;
        }

        // decoy reached: pops harmlessly
        if (m.Target is { } decoyTarget &&
            TryComp(decoyTarget, out MRDecoyComponent? decoy) &&
            Distance3D(pos, next, _transform.GetWorldPosition(decoyTarget), decoy.Altitude - m.Altitude) <= m.ProximityRadius)
        {
            Detonate(ent, next);
            return;
        }

        if (age < m.ArmTime)
            return;

        // proximity fuze: anything airborne close enough
        var jets = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (jets.MoveNext(out var jetUid, out var jet, out var jetXform))
        {
            if (jet.State != MRJetState.Airborne || jet.Crashed || jetXform.MapID != xform.MapID)
                continue;

            // closest approach along this tick's path (height included), so a fast pass can't skip the fuze
            if (Distance3D(pos, next, _transform.GetWorldPosition(jetXform), jet.Altitude - m.Altitude) > m.ProximityRadius)
                continue;

            Detonate(ent, next);
            return;
        }
    }

    /// <summary>Where to steer this tick. False = no guidance, fly straight.</summary>
    /// <summary>
    /// Where to steer this tick: <paramref name="aim"/> = lead point, <paramref name="targetPos"/> = where the target is
    /// (for the line of sight). False = no guidance, fly straight.
    /// </summary>
    private bool Guide(Entity<MRMissileComponent, TransformComponent> ent, Vector2 pos, Vector2 forward,
        out Vector2 aim, out Vector2 targetPos, out float aimAlt)
    {
        var m = ent.Comp1;
        aim = default;
        targetPos = default;
        aimAlt = m.Altitude;

        switch (m.Seeker)
        {
            case MRMissileSeeker.Infrared:
            {
                if (m.Target is not { } target ||
                    !TryGetTargetState(target, out var tPos, out var tAlt, out var tVel, out var tVs))
                {
                    return Lost(m);
                }

                // once locked the seeker head swivels: it tracks well off the nose (gimbal), not just in the lock cone
                var range = m.SeekerRange * MathF.Sqrt(TargetHeat(target));
                if (!InCone(forward, tPos - pos, tAlt - m.Altitude, m.SeekerGimbal, range, out var distance))
                    return Lost(m);

                aim = Lead(m, pos, tPos, tVel, distance);
                targetPos = tPos;
                aimAlt = LeadAltitude(m, tAlt, tVs, distance);
                return true;
            }

            case MRMissileSeeker.SemiActive:
            {
                // rides the launcher's single target track
                if (m.Target is not { } target ||
                    m.Launcher is not { } launcher ||
                    !TryComp(launcher, out MRJetComponent? launcherJet) ||
                    !TryComp(launcher, out MRJetRadarComponent? radar) ||
                    !MRRadarModes.Working(launcherJet, radar) ||
                    radar.Mode != MRRadarMode.STT ||
                    radar.Lock != target ||
                    !TryGetTargetState(target, out var tPos, out var tAlt, out var tVel, out var tVs) ||
                    !InCone(forward, tPos - pos, tAlt - m.Altitude, m.GuidanceHalfAngle, float.MaxValue, out var distance))
                {
                    return false;
                }

                aim = Lead(m, pos, tPos, tVel, distance);
                targetPos = tPos;
                aimAlt = LeadAltitude(m, tAlt, tVs, distance);
                return true;
            }

            case MRMissileSeeker.Active:
            {
                if (!m.Pitbull)
                {
                    // midcourse: the launcher's radar feeds the target position while it still holds a track
                    if (m.Target is { } target &&
                        LauncherHasTrack(m, target) &&
                        TryGetTargetState(target, out var tPos, out var tAlt, out _))
                    {
                        m.LastKnown = tPos;
                        m.LastKnownAltitude = tAlt;
                    }

                    if (m.LastKnown is not { } known)
                        return false;

                    // close enough: own radar on
                    if ((known - pos).Length() <= m.ActiveRange)
                        m.Pitbull = true;

                    aim = known;
                    targetPos = known;
                    aimAlt = m.LastKnownAltitude;
                    return true;
                }

                // pitbull: own small radar, small cone
                if (m.Target is { } own &&
                    TryGetTargetState(own, out var ownPos, out var ownAlt, out var ownVel, out var ownVs) &&
                    InCone(forward, ownPos - pos, ownAlt - m.Altitude, m.SeekerGimbal, m.ActiveRange * 1.5f, out var ownDistance))
                {
                    aim = Lead(m, pos, ownPos, ownVel, ownDistance);
                    targetPos = ownPos;
                    aimAlt = LeadAltitude(m, ownAlt, ownVs, ownDistance);
                    return true;
                }

                // lost it (or maddog): grab whatever jet is in the cone
                m.Target = FindActiveTarget(ent, pos, forward);
                return false;
            }
        }

        return false;
    }

    private static bool Lost(MRMissileComponent m)
    {
        m.Target = null;
        return false;
    }

    private Vector2 Lead(MRMissileComponent m, Vector2 pos, Vector2 targetPos, Vector2 targetVel, float distance)
    {
        var timeToGo = distance / MathF.Max(m.Speed, 1f);
        return targetPos + targetVel * timeToGo * m.Lead;
    }

    /// <summary>Aim where the target's altitude will be on arrival, not where it is now.</summary>
    private static float LeadAltitude(MRMissileComponent m, float targetAltitude, float targetVerticalSpeed, float distance)
    {
        var timeToGo = distance / MathF.Max(m.Speed, 1f);
        return MathF.Max(0f, targetAltitude + targetVerticalSpeed * timeToGo * m.Lead);
    }

    private bool LauncherHasTrack(MRMissileComponent m, EntityUid target)
    {
        if (m.Launcher is not { } launcher ||
            !TryComp(launcher, out MRJetComponent? jet) ||
            !TryComp(launcher, out MRJetRadarComponent? radar) ||
            !MRRadarModes.Working(jet, radar))
        {
            return false;
        }

        if (radar.Lock == target)
            return true;

        var net = GetNetEntity(target);
        foreach (var contact in radar.Contacts)
        {
            if (contact.Id == net && contact.Tracked)
                return true;
        }

        return false;
    }

    private EntityUid? FindActiveTarget(Entity<MRMissileComponent, TransformComponent> ent, Vector2 pos, Vector2 forward)
    {
        var m = ent.Comp1;
        EntityUid? best = null;
        var bestDistance = float.MaxValue;
        var query = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var xform))
        {
            if (uid == m.Launcher || jet.State != MRJetState.Airborne || xform.MapID != ent.Comp2.MapID)
                continue;

            if (!InCone(forward, _transform.GetWorldPosition(xform) - pos, jet.Altitude - m.Altitude, m.SeekerHalfAngle,
                    m.ActiveRange * 1.5f, out var distance) ||
                distance >= bestDistance)
            {
                continue;
            }

            best = uid;
            bestDistance = distance;
        }

        return best;
    }

    private void Detonate(Entity<MRMissileComponent, TransformComponent> ent, Vector2 pos)
    {
        var (uid, m, xform) = ent;
        _audio.PlayPvs(m.ExplodeSound, new EntityCoordinates(xform.MapUid ?? uid, pos));

        var jets = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        var hits = new List<(EntityUid Uid, MRJetComponent Jet, float Scale)>();
        while (jets.MoveNext(out var jetUid, out var jet, out var jetXform))
        {
            if (jet.State != MRJetState.Airborne || jet.Crashed || jetXform.MapID != xform.MapID)
                continue;

            var horizontal = (_transform.GetWorldPosition(jetXform) - pos).Length();
            var vertical = (jet.Altitude - m.Altitude) / MRBallistics.MetersPerTile;
            if (MathF.Sqrt(horizontal * horizontal + vertical * vertical) > m.BlastRadius)
                continue;

            hits.Add((jetUid, jet, jetUid == m.Target ? 1f : 0.5f));
        }

        foreach (var (jetUid, jet, scale) in hits)
        {
            _jet.HitJet((jetUid, jet), m.HE * scale);
        }

        QueueDel(uid);
    }

    #region Decoys

    private void UpdateDecoys(float dt)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MRDecoyComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var decoy, out var xform))
        {
            if (now >= decoy.DieAt)
            {
                QueueDel(uid);
                continue;
            }

            decoy.Velocity *= MathF.Max(0f, 1f - decoy.Damping * dt);
            decoy.Altitude = MathF.Max(0f, decoy.Altitude - decoy.SinkRate * dt);
            var pos = _transform.GetWorldPosition(xform) + decoy.Velocity * dt;
            _transform.SetMapCoordinates((uid, xform), new MapCoordinates(pos, xform.MapID));
            Dirty(uid, decoy);
        }
    }

    #endregion

    #region Helpers

    private static float Heat(MRJetComponent jet)
    {
        if (!MRJetHelpers.EngineWorking(jet))
            return ColdEngineHeat;

        return jet.Throttle >= jet.AfterburnerThreshold ? AfterburnerHeat : EngineHeat;
    }

    private float TargetHeat(EntityUid target)
    {
        if (TryComp(target, out MRDecoyComponent? decoy))
            return decoy.Kind == MRDecoyKind.Flare ? decoy.Heat : 0f;

        return TryComp(target, out MRJetComponent? jet) ? Heat(jet) : 0f;
    }

    /// <summary>Position, altitude and velocity of a jet or a decoy. False if it's gone or landed.</summary>
    private bool TryGetTargetState(EntityUid target, out Vector2 pos, out float altitude, out Vector2 velocity)
    {
        return TryGetTargetState(target, out pos, out altitude, out velocity, out _);
    }

    /// <summary>Position, altitude, velocity and vertical speed (m/s) of a jet or a decoy. False if it's gone or landed.</summary>
    private bool TryGetTargetState(EntityUid target, out Vector2 pos, out float altitude, out Vector2 velocity, out float verticalSpeed)
    {
        pos = default;
        altitude = 0f;
        velocity = default;
        verticalSpeed = 0f;
        if (TerminatingOrDeleted(target) || !TryComp(target, out TransformComponent? xform))
            return false;

        if (TryComp(target, out MRJetComponent? jet))
        {
            if (jet.State != MRJetState.Airborne || jet.Crashed)
                return false;

            var (p, rot) = _transform.GetWorldPositionRotation(xform);
            pos = p;
            altitude = jet.Altitude;
            velocity = rot.ToWorldVec() * jet.Speed;
            verticalSpeed = jet.VerticalSpeed;
            return true;
        }

        if (TryComp(target, out MRDecoyComponent? decoy))
        {
            pos = _transform.GetWorldPosition(xform);
            altitude = decoy.Altitude;
            velocity = decoy.Velocity;
            verticalSpeed = -decoy.SinkRate;
            return true;
        }

        return false;
    }

    /// <summary>World direction -> SS14 rotation (0 = facing south).</summary>
    private static Angle ToRotation(Vector2 direction)
    {
        return new Angle(new Angle(direction).Theta + Math.PI / 2);
    }

    /// <summary>Distance from <paramref name="point"/> to the segment a-b.</summary>
    private static float SegmentDistance(Vector2 a, Vector2 b, Vector2 point)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        var t = lengthSquared < 0.000001f ? 0f : Math.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
        return (a + ab * t - point).Length();
    }

    /// <summary>
    /// Seeker / beam check in 3D: the target must be within <paramref name="halfAngle"/> of the nose both sideways and
    /// up/down (the missile looks level), and within <paramref name="range"/> counting the height difference.
    /// <paramref name="distance"/> is that 3D distance in tiles.
    /// </summary>
    private static bool InCone(Vector2 forward, Vector2 delta, float altitudeDiff, float halfAngle, float range, out float distance)
    {
        var horizontal = delta.Length();
        var vertical = altitudeDiff / MRBallistics.MetersPerTile;
        distance = MathF.Sqrt(horizontal * horizontal + vertical * vertical);
        if (distance > range)
            return false;

        if (distance < 0.01f)
            return true;

        // up/down: elevation angle off the level nose
        var elevation = MathF.Atan2(MathF.Abs(vertical), horizontal) * 180f / MathF.PI;
        if (elevation > halfAngle)
            return false;

        return horizontal < 0.01f || Vector2.Dot(forward, delta / horizontal) >= MathF.Cos(halfAngle * MathF.PI / 180f);
    }

    /// <summary>3D distance in tiles between a point and this tick's path, height difference included.</summary>
    private static float Distance3D(Vector2 a, Vector2 b, Vector2 point, float altitudeDiff)
    {
        var horizontal = SegmentDistance(a, b, point);
        var vertical = altitudeDiff / MRBallistics.MetersPerTile;
        return MathF.Sqrt(horizontal * horizontal + vertical * vertical);
    }

    #endregion
}