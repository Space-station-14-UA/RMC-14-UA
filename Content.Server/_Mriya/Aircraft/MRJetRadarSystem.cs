using System.Linq;
using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Nose radar scans + radar warning receivers.
/// Only airborne jets are targets: on the ground a jet is lost in the clutter.
/// Ground clutter also hurts look-down: a target below you, especially in the low band, shows up closer.
/// Every radar that's on paints whatever is inside its beam, and those jets' RWR hear it (farther than the radar sees).
/// </summary>
public sealed class MRJetRadarSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly IRobustRandom _random = default!;

    private readonly List<Scanned> _jets = new();
    private readonly Dictionary<EntityUid, List<MRRwrContact>> _rwr = new();
    private readonly List<(Scanned Target, float Distance)> _found = new();

    /// <summary>All radars scan together so every RWR sees every beam from the same scan.</summary>
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(0.25);

    private TimeSpan _nextScan;

    private record struct Scanned(
        EntityUid Uid,
        MRJetComponent Jet,
        MRJetRadarComponent Radar,
        MapId Map,
        Vector2 Position,
        Angle Heading);

    #region Controls (called from MRJetSystem input)

    public void Toggle(Entity<MRJetRadarComponent> radar)
    {
        radar.Comp.On = !radar.Comp.On;
        if (!radar.Comp.On)
        {
            Unlock(radar);
            radar.Comp.Contacts.Clear();
        }

        _nextScan = TimeSpan.Zero;
        Dirty(radar);
    }

    public void CycleMode(Entity<MRJetRadarComponent> radar)
    {
        var c = radar.Comp;
        var from = c.Mode == MRRadarMode.STT ? c.SearchMode : c.Mode;
        var index = Array.IndexOf(MRRadarModes.Cycle, from);
        var next = MRRadarModes.Cycle[(index + 1) % MRRadarModes.Cycle.Length];

        c.Lock = null;
        c.Mode = next;
        if (MRRadarModes.IsSearch(next))
            c.SearchMode = next;

        c.Contacts.Clear();
        _nextScan = TimeSpan.Zero;
        Dirty(radar);
    }

    /// <summary>Lock the next contact (cycles through them on repeated presses).</summary>
    public void LockNext(Entity<MRJetRadarComponent> radar)
    {
        var c = radar.Comp;
        if (!c.On)
            return;

        var candidates = c.Contacts.Where(x => !x.Friendly && GetEntity(x.Id) != c.Lock).ToList();
        if (candidates.Count == 0)
            return;

        c.LockCycle = (c.LockCycle + 1) % candidates.Count;
        LockOn(radar, GetEntity(candidates[c.LockCycle].Id));
    }

    public void Unlock(Entity<MRJetRadarComponent> radar)
    {
        var c = radar.Comp;
        if (c.Lock == null && c.Mode != MRRadarMode.STT)
            return;

        c.Lock = null;
        if (c.Mode == MRRadarMode.STT)
            c.Mode = c.SearchMode;

        _nextScan = TimeSpan.Zero;
        Dirty(radar);
    }

    private void LockOn(Entity<MRJetRadarComponent> radar, EntityUid target)
    {
        var c = radar.Comp;
        if (MRRadarModes.IsSearch(c.Mode))
            c.SearchMode = c.Mode;

        c.Lock = target;
        c.Mode = MRRadarMode.STT;
        c.LockLastSeen = _timing.CurTime;
        _nextScan = TimeSpan.Zero;
        Dirty(radar);
    }

    #endregion

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now < _nextScan)
            return;

        _nextScan = now + ScanInterval;
        _jets.Clear();
        var query = EntityQueryEnumerator<MRJetComponent, MRJetRadarComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var radar, out var xform))
        {
            if (jet.Crashed || xform.MapUid == null)
                continue;

            var (pos, rot) = _transform.GetWorldPositionRotation(xform);
            _jets.Add(new Scanned(uid, jet, radar, xform.MapID, pos, rot));
        }

        foreach (var list in _rwr.Values)
        {
            list.Clear();
        }

        foreach (var self in _jets)
        {
            Scan(self, now);
        }

        PaintMissiles();

        // RWR: every jet gets the beams painting it this scan
        foreach (var target in _jets)
        {
            var rwr = _rwr.GetValueOrDefault(target.Uid);
            var radar = target.Radar;
            if (rwr == null || rwr.Count == 0)
            {
                if (radar.Rwr.Count == 0)
                    continue;

                radar.Rwr.Clear();
            }
            else
            {
                radar.Rwr.Clear();
                radar.Rwr.AddRange(rwr);
            }

            Dirty(target.Uid, radar);
        }
    }

    private void Scan(Scanned self, TimeSpan now)
    {
        var radar = self.Radar;
        radar.Contacts.Clear();

        if (MRRadarModes.Working(self.Jet, radar))
        {
            ScanRadar(self, now);
        }
        else if (radar.Lock != null || radar.Mode == MRRadarMode.STT)
        {
            radar.Lock = null;
            if (radar.Mode == MRRadarMode.STT)
                radar.Mode = radar.SearchMode;
        }

        if (MRRadarModes.IffWorking(self.Jet))
            AddFriendlies(self);

        Dirty(self.Uid, radar);
    }

    private void ScanRadar(Scanned self, TimeSpan now)
    {
        var radar = self.Radar;
        var info = MRRadarModes.Get(radar.Mode);
        var range = MRRadarModes.Range(self.Jet, radar, info);

        // single target track: keep the lock or lose it
        if (radar.Mode == MRRadarMode.STT)
        {
            var locked = radar.Lock is { } lockUid ? _jets.FirstOrDefault(j => j.Uid == lockUid) : default;
            if (locked.Jet != null && Detects(self, locked, info, range, clutter: true, out _))
            {
                radar.LockLastSeen = now;
                radar.Contacts.Add(Contact(self, locked, true));
                Paint(locked, self, MRRwrLevel.Lock);
            }
            else if (now - radar.LockLastSeen > radar.LockGrace)
            {
                radar.Lock = null;
                radar.Mode = radar.SearchMode;
            }

            return;
        }

        _found.Clear();
        foreach (var other in _jets)
        {
            if (other.Uid == self.Uid || other.Map != self.Map)
                continue;

            // the beam reaches farther than the radar can make out an echo
            if (Detects(self, other, info, range * radar.RwrRangeFactor, clutter: false, out _))
                Paint(other, self, MRRwrLevel.Search);

            if (Detects(self, other, info, range, clutter: true, out var distance))
                _found.Add((other, distance));
        }

        _found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var tracks = 0;
        Scanned? autoLock = null;
        foreach (var (target, _) in _found)
        {
            var friendly = IsFriendly(self, target);
            var tracked = !friendly && tracks < info.Tracks;
            if (tracked)
                tracks++;

            radar.Contacts.Add(Contact(self, target, tracked));
            if (tracked && radar.Mode == MRRadarMode.TWS)
                Paint(target, self, MRRwrLevel.Track);

            // ACM never auto-locks a friendly
            if (!friendly && autoLock == null)
                autoLock = target;
        }

        if (info.AutoLock && autoLock is { } first)
        {
            radar.Contacts.Clear();
            LockOn((self.Uid, radar), first.Uid);
        }
    }

    /// <summary>IFF datalink: friendly airborne jets in range, all around, that the radar didn't already show.</summary>
    private void AddFriendlies(Scanned self)
    {
        var radar = self.Radar;
        foreach (var other in _jets)
        {
            if (other.Uid == self.Uid ||
                other.Map != self.Map ||
                other.Jet.State != MRJetState.Airborne ||
                !IsFriendly(self, other) ||
                (other.Position - self.Position).Length() > radar.IffRange)
            {
                continue;
            }

            var net = GetNetEntity(other.Uid);
            if (radar.Contacts.Any(c => c.Id == net))
                continue;

            radar.Contacts.Add(Contact(self, other, false));
        }
    }

    /// <summary>Both transponders set to the same faction, and the target's transponder still has power.</summary>
    private static bool IsFriendly(Scanned self, Scanned target)
    {
        return self.Radar.IffFaction is { } mine &&
               target.Radar.IffFaction is { } theirs &&
               mine == theirs &&
               MRRadarModes.IffWorking(target.Jet);
    }

    /// <summary>
    /// Inside the beam (azimuth + altitude window) and close enough. With clutter on, look-down and low band
    /// shrink the range; velocity search's Doppler halves that penalty, and only sees closing targets.
    /// </summary>
    private bool Detects(Scanned self, Scanned target, MRRadarModeInfo info, float range, bool clutter, out float distance)
    {
        distance = 0f;
        if (target.Jet.State != MRJetState.Airborne || target.Map != self.Map)
            return false;

        var delta = target.Position - self.Position;
        distance = delta.Length();
        if (distance < 0.01f)
            return false;

        if (MathF.Abs(target.Jet.Altitude - self.Jet.Altitude) > info.AltitudeWindow)
            return false;

        var forward = self.Heading.ToWorldVec();
        var dir = delta / distance;
        if (Vector2.Dot(forward, dir) < MathF.Cos(info.HalfAngle * MathF.PI / 180f))
            return false;

        if (info.ClosingOnly)
        {
            var relative = target.Heading.ToWorldVec() * target.Jet.Speed - forward * self.Jet.Speed;
            var closure = -Vector2.Dot(relative, dir);
            if (closure < self.Radar.VsMinClosure)
                return false;
        }

        if (clutter)
        {
            var factor = 1f;
            if (target.Jet.Altitude < self.Jet.Altitude)
                factor *= self.Radar.LookDownFactor;

            if (MRJetHelpers.GetBand(target.Jet) == MRAltitudeBand.Low)
                factor *= self.Radar.LowBandFactor;

            if (self.Radar.Mode == MRRadarMode.VS)
                factor = MathF.Sqrt(factor);

            range *= factor;
        }

        return distance <= range;
    }

    private void Paint(Scanned target, Scanned source, MRRwrLevel level)
    {
        Paint(target, source.Uid, source.Position, level);
    }

    private void Paint(Scanned target, EntityUid sourceUid, Vector2 sourcePos, MRRwrLevel level)
    {
        // RWR needs a working receiver (shares the radar's electronics)
        if (MRJetHelpers.PartRatio(target.Jet, MRJetPart.Radar) <= 0f)
            return;

        if (!_rwr.TryGetValue(target.Uid, out var list))
        {
            list = new List<MRRwrContact>();
            _rwr[target.Uid] = list;
        }

        var net = GetNetEntity(sourceUid);
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Source != net)
                continue;

            if (level > list[i].Level)
                list[i] = list[i] with { Level = level };

            return;
        }

        list.Add(new MRRwrContact(net, sourcePos, level));
    }

    /// <summary>
    /// Missiles on the RWR: an active missile on its own radar paints its target (M);
    /// the optical station spots any missile closing in from the front hemisphere (!).
    /// </summary>
    private void PaintMissiles()
    {
        var query = EntityQueryEnumerator<MRMissileComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var missile, out var xform))
        {
            var (pos, rot) = _transform.GetWorldPositionRotation(xform);
            var velocity = rot.ToWorldVec() * missile.Speed;

            foreach (var jet in _jets)
            {
                if (jet.Map != xform.MapID || jet.Jet.State != MRJetState.Airborne)
                    continue;

                if (missile.Pitbull && missile.Seeker == MRMissileSeeker.Active && missile.Target == jet.Uid)
                {
                    Paint(jet, uid, pos, MRRwrLevel.Missile);
                    continue;
                }

                if (uid == jet.Uid ||
                    missile.Launcher == jet.Uid ||
                    !MRJetHelpers.EngineWorking(jet.Jet) ||
                    MRJetHelpers.PartRatio(jet.Jet, MRJetPart.Optics) <= 0f)
                {
                    continue;
                }

                var delta = pos - jet.Position;
                var distance = delta.Length();
                if (distance > jet.Radar.OpticsRange || distance < 0.01f)
                    continue;

                var dir = delta / distance;
                if (Vector2.Dot(jet.Heading.ToWorldVec(), dir) < MathF.Cos(jet.Radar.OpticsHalfAngle * MathF.PI / 180f))
                    continue;

                // closing on us
                var relative = velocity - jet.Heading.ToWorldVec() * jet.Jet.Speed;
                if (Vector2.Dot(relative, -dir) <= 0f)
                    continue;

                PaintOptical(jet, uid, pos);
            }
        }
    }

    /// <summary>Optics doesn't need the radar electronics, so it skips Paint's receiver check.</summary>
    private void PaintOptical(Scanned target, EntityUid sourceUid, Vector2 sourcePos)
    {
        if (!_rwr.TryGetValue(target.Uid, out var list))
        {
            list = new List<MRRwrContact>();
            _rwr[target.Uid] = list;
        }

        var net = GetNetEntity(sourceUid);
        foreach (var contact in list)
        {
            if (contact.Source == net)
                return;
        }

        list.Add(new MRRwrContact(net, sourcePos, MRRwrLevel.Launch));
    }

    /// <summary>Chaff: every radar locked on this jet may lose the lock.</summary>
    public void BreakLocks(EntityUid target)
    {
        if (!TryComp(target, out MRJetRadarComponent? targetRadar))
            return;

        var query = EntityQueryEnumerator<MRJetRadarComponent>();
        while (query.MoveNext(out var uid, out var radar))
        {
            if (radar.Lock != target || !_random.Prob(targetRadar.ChaffBreakLock))
                continue;

            Unlock((uid, radar));
        }
    }

    private MRRadarContact Contact(Scanned self, Scanned target, bool tracked)
    {
        return new MRRadarContact(GetNetEntity(target.Uid),
            target.Position,
            target.Jet.Altitude,
            target.Heading,
            target.Jet.Speed,
            tracked,
            IsFriendly(self, target));
    }
}