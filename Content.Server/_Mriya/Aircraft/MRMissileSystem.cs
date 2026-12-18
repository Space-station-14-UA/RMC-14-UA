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
            if (!InCone(forward, delta, missile.SeekerHalfAngle, missile.SeekerRange * MathF.Sqrt(heat), out var distance) ||
                MathF.Abs(jet.Altitude - launcher.Comp.Altitude) > missile.SeekerRange * 20f)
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
            if (!InCone(rot.ToWorldVec(), decoyPos - pos, missile.SeekerHalfAngle, missile.SeekerRange * 2f, out _))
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

        if (Guide(ent, pos, forward, out var aim, out var aimAlt))
        {
            // turn toward the aim point
            var want = aim - pos;
            if (want.LengthSquared() > 0.0001f)
            {
                var wantAngle = new Angle(new Angle(want).Theta + Math.PI / 2); // world vec -> SS14 rotation (0 = south)
                var diff = Angle.ShortestDistance(heading, wantAngle);
                var maxTurn = Angle.FromDegrees(m.TurnRate * dt);
                heading = new Angle(heading.Theta + Math.Clamp(diff.Theta, -maxTurn.Theta, maxTurn.Theta));
                forward = heading.ToWorldVec();
            }

            var climb = Math.Clamp(aimAlt - m.Altitude, -m.ClimbRate * dt, m.ClimbRate * dt);
            m.Altitude += climb;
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
            (_transform.GetWorldPosition(decoyTarget) - next).Length() <= m.ProximityRadius &&
            MathF.Abs(decoy.Altitude - m.Altitude) <= m.ProximityAltitude)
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

            if ((_transform.GetWorldPosition(jetXform) - next).Length() > m.ProximityRadius ||
                MathF.Abs(jet.Altitude - m.Altitude) > m.ProximityAltitude)
            {
                continue;
            }

            Detonate(ent, next);
            return;
        }
    }

    /// <summary>Where to steer this tick. False = no guidance, fly straight.</summary>
    private bool Guide(Entity<MRMissileComponent, TransformComponent> ent, Vector2 pos, Vector2 forward, out Vector2 aim, out float aimAlt)
    {
        var m = ent.Comp1;
        aim = default;
        aimAlt = m.Altitude;

        switch (m.Seeker)
        {
            case MRMissileSeeker.Infrared:
            {
                if (m.Target is not { } target || !TryGetTargetState(target, out var tPos, out var tAlt, out var tVel))
                    return Lost(m);

                var range = m.SeekerRange * MathF.Sqrt(TargetHeat(target));
                if (!InCone(forward, tPos - pos, m.SeekerHalfAngle, range, out var distance))
                    return Lost(m);

                aim = Lead(m, pos, tPos, tVel, distance);
                aimAlt = tAlt;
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
                    !TryGetTargetState(target, out var tPos, out var tAlt, out var tVel) ||
                    !InCone(forward, tPos - pos, m.GuidanceHalfAngle, float.MaxValue, out var distance))
                {
                    return false;
                }

                aim = Lead(m, pos, tPos, tVel, distance);
                aimAlt = tAlt;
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
                    aimAlt = m.LastKnownAltitude;
                    return true;
                }

                // pitbull: own small radar, small cone
                if (m.Target is { } own &&
                    TryGetTargetState(own, out var ownPos, out var ownAlt, out var ownVel) &&
                    InCone(forward, ownPos - pos, m.SeekerHalfAngle, m.ActiveRange * 1.5f, out var ownDistance))
                {
                    aim = Lead(m, pos, ownPos, ownVel, ownDistance);
                    aimAlt = ownAlt;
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
            if (uid == m.Launcher || jet.State != MRJetState.Airborne || xform.MapID != ent.Comp2.MapID ||
                MathF.Abs(jet.Altitude - m.Altitude) > 1000f)
            {
                continue;
            }

            if (!InCone(forward, _transform.GetWorldPosition(xform) - pos, m.SeekerHalfAngle, m.ActiveRange * 1.5f, out var distance) ||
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

            var distance = (_transform.GetWorldPosition(jetXform) - pos).Length();
            if (distance > m.BlastRadius || MathF.Abs(jet.Altitude - m.Altitude) > m.BlastAltitude)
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
        pos = default;
        altitude = 0f;
        velocity = default;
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
            return true;
        }

        if (TryComp(target, out MRDecoyComponent? decoy))
        {
            pos = _transform.GetWorldPosition(xform);
            altitude = decoy.Altitude;
            velocity = decoy.Velocity;
            return true;
        }

        return false;
    }

    private static bool InCone(Vector2 forward, Vector2 delta, float halfAngle, float range, out float distance)
    {
        distance = delta.Length();
        if (distance > range)
            return false;

        if (distance < 0.01f)
            return true;

        return Vector2.Dot(forward, delta / distance) >= MathF.Cos(halfAngle * MathF.PI / 180f);
    }

    #endregion
}