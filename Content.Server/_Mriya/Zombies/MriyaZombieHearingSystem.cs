using System.Numerics;
using Content.Server.Destructible;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._Mriya.Zombies;
using Content.Shared.Climbing.Components;
using Content.Shared.Destructible;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Zombies;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Zombies;

public sealed class MriyaZombieHearingSystem : EntitySystem
{
    public const string InvestigateCoordsKey = "MriyaInvestigateCoords";

    public const string DriftCoordsKey = "MriyaDriftCoords";
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly NPCSystem _npc = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly IRobustRandom _random = default!;

    private readonly Dictionary<EntityUid, TimeSpan> _nextStepNoise = new();
    private readonly HashSet<EntityUid> _noiseZombies = new();
    private float _stepPollAcc;
    private float _scentPollAcc;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ActorComponent, SelfBeforeGunShotEvent>(OnGunShotAttempt);
        SubscribeLocalEvent<DestructibleComponent, DestructionEventArgs>(OnDestroyed);
        SubscribeLocalEvent<DestructibleComponent, BreakageEventArgs>(OnBroken);

        SubscribeLocalEvent<InputMoverComponent, EntityTerminatingEvent>(OnMoverTerminating);
    }

    private void OnMoverTerminating(Entity<InputMoverComponent> ent, ref EntityTerminatingEvent args)
    {
        _nextStepNoise.Remove(ent.Owner);
    }

    private void OnGunShotAttempt(Entity<ActorComponent> ent, ref SelfBeforeGunShotEvent args)
    {
        var shooter = ent.Owner;
        if (!Exists(shooter) || IsZombie(shooter))
            return;

        if (_mobState.IsDead(shooter) || _mobState.IsCritical(shooter))
            return;

        EmitNoise(shooter, MriyaZombieNoisePriority.Gunshot);
    }

    private void OnDestroyed(Entity<DestructibleComponent> ent, ref DestructionEventArgs args)
    {
        EmitStructureNoise(ent);
    }

    private void OnBroken(Entity<DestructibleComponent> ent, ref BreakageEventArgs args)
    {
        EmitStructureNoise(ent);
    }

    private void EmitStructureNoise(EntityUid structure)
    {
        var coords = _transform.GetMapCoordinates(structure);
        var nearest = FindNearestPrey(coords, 8f);
        if (nearest == null)
            return;

        EmitNoise(nearest.Value, MriyaZombieNoisePriority.StructureBreak);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _stepPollAcc += frameTime;
        _scentPollAcc += frameTime;

        if (_stepPollAcc >= 0.35f)
        {
            _stepPollAcc = 0f;
            PollFootsteps();
            ExpireHearing();
            DriftHome();
        }

        if (_scentPollAcc >= 1f)
        {
            _scentPollAcc = 0f;
            PollScent();
        }
    }

    private void PollScent()
    {
        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent, InputMoverComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var mobState, out _, out _))
        {
            if (IsZombie(uid) || TerminatingOrDeleted(uid))
                continue;

            if (!_mobState.IsAlive(uid, mobState))
                continue;

            EmitNoise(uid, MriyaZombieNoisePriority.CloseSteps);
        }
    }

    private void DriftHome()
    {
        var now = _timing.CurTime;
        Dictionary<MapId, List<Vector2>>? beaconsByMap = null;
        var query = EntityQueryEnumerator<MriyaZombieHearingComponent, HTNComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var hearing, out var htn, out var xform))
        {
            if (_mobState.IsDead(uid))
                continue;

            if (htn.Blackboard.ContainsKey(InvestigateCoordsKey)
                || htn.Blackboard.ContainsKey("Target")
                || htn.Blackboard.ContainsKey(MriyaZombieNPCSystem.VehicleCoordsKey)
                || htn.Blackboard.ContainsKey(MriyaZombieNPCSystem.VehicleTargetKey)
                || htn.Blackboard.ContainsKey(MriyaZombieNPCSystem.FinisherTargetKey)
                || htn.Blackboard.ContainsKey(MriyaZombieNPCSystem.FinisherCoordsKey))
            {
                continue;
            }

            if (htn.Blackboard.TryGetValue<EntityCoordinates>(DriftCoordsKey, out var drift, EntityManager))
            {
                var zombieMap = _transform.ToMapCoordinates(xform.Coordinates);
                var driftMap = _transform.ToMapCoordinates(drift);
                if (zombieMap.MapId == driftMap.MapId
                    && (driftMap.Position - zombieMap.Position).Length() <= 2f)
                {
                    htn.Blackboard.Remove<EntityCoordinates>(DriftCoordsKey);
                    hearing.NextDrift = now + TimeSpan.FromSeconds(_random.NextFloat(5f, 10f));
                    Dirty(uid, hearing);
                    continue;
                }
            }

            beaconsByMap ??= CollectBeaconsByMap();
            TryArmDrift((uid, hearing, htn), xform, now, beaconsByMap);
        }
    }

    public bool TryArmDrift(Entity<MriyaZombieHearingComponent, HTNComponent> ent)
    {
        if (!TryComp<TransformComponent>(ent, out var xform))
            return false;

        return TryArmDrift(ent, xform, _timing.CurTime, CollectBeaconsByMap());
    }

    private bool TryArmDrift(
        Entity<MriyaZombieHearingComponent, HTNComponent> ent,
        TransformComponent xform,
        TimeSpan now,
        Dictionary<MapId, List<Vector2>> beaconsByMap)
    {
        var (uid, hearing, htn) = (ent.Owner, ent.Comp1, ent.Comp2);
        if (now < hearing.NextDrift)
            return false;

        var zombieMap = _transform.ToMapCoordinates(xform.Coordinates);
        var beacon = NearestBeacon(zombieMap, beaconsByMap);
        if (beacon == null)
            return false;

        var delta = beacon.Value - zombieMap.Position;
        if (delta.Length() < 15f)
        {
            hearing.NextDrift = now + TimeSpan.FromSeconds(_random.NextFloat(5f, 10f));
            return false;
        }

        hearing.NextDrift = now + TimeSpan.FromSeconds(_random.NextFloat(20f, 35f));
        Dirty(uid, hearing);

        var scattered = beacon.Value + _random.NextVector2(8f);
        var waypoint = new MapCoordinates(scattered, zombieMap.MapId);
        var waypointCoords = xform.GridUid is { } gridUid
            ? _transform.ToCoordinates(gridUid, waypoint)
            : _transform.ToCoordinates(waypoint);

        htn.Blackboard.SetValue(DriftCoordsKey, waypointCoords);
        _npc.WakeNPC(uid, htn);
        return true;
    }

    private Dictionary<MapId, List<Vector2>> CollectBeaconsByMap()
    {
        var positionsByMap = new Dictionary<MapId, List<Vector2>>();
        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var xform))
        {
            if (IsZombie(uid) || _mobState.IsDead(uid))
                continue;

            var prey = _transform.ToMapCoordinates(xform.Coordinates);
            if (prey.MapId == MapId.Nullspace)
                continue;

            if (!positionsByMap.TryGetValue(prey.MapId, out var positions))
                positionsByMap[prey.MapId] = positions = new List<Vector2>();

            positions.Add(prey.Position);
        }

        var result = new Dictionary<MapId, List<Vector2>>(positionsByMap.Count);
        foreach (var (mapId, positions) in positionsByMap)
        {
            result[mapId] = ClusterBeacons(positions, positions[0], 30f, 6);
        }

        return result;
    }

    private static Vector2? NearestBeacon(MapCoordinates coords, Dictionary<MapId, List<Vector2>> beaconsByMap)
    {
        if (!beaconsByMap.TryGetValue(coords.MapId, out var beacons) || beacons.Count == 0)
            return null;

        Vector2? best = null;
        var bestDistSq = float.MaxValue;
        foreach (var beacon in beacons)
        {
            var distSq = (beacon - coords.Position).LengthSquared();
            if (distSq >= bestDistSq)
                continue;

            bestDistSq = distSq;
            best = beacon;
        }

        return best;
    }

    public static List<Vector2> ClusterBeacons(List<Vector2> points, Vector2 from, float radius, int maxGroups)
    {
        var groups = new List<(Vector2 Sum, int Count)>();
        foreach (var point in points)
        {
            var placed = false;
            for (var i = 0; i < groups.Count; i++)
            {
                var center = groups[i].Sum / groups[i].Count;
                if ((center - point).Length() > radius)
                    continue;

                groups[i] = (groups[i].Sum + point, groups[i].Count + 1);
                placed = true;
                break;
            }

            if (!placed)
                groups.Add((point, 1));
        }

        var result = new List<Vector2>(groups.Count);
        foreach (var (sum, count) in groups)
        {
            result.Add(sum / count);
        }

        result.Sort((a, b) => (a - from).Length().CompareTo((b - from).Length()));
        if (result.Count > maxGroups)
            result.RemoveRange(maxGroups, result.Count - maxGroups);

        return result;
    }

    private void PollFootsteps()
    {
        var now = _timing.CurTime;
        var movers = EntityQueryEnumerator<InputMoverComponent, PhysicsComponent, TransformComponent>();
        while (movers.MoveNext(out var uid, out var mover, out var physics, out var xform))
        {
            if (IsZombie(uid))
                continue;

            if (!TryComp<MobStateComponent>(uid, out _) || _mobState.IsDead(uid) || _mobState.IsCritical(uid))
                continue;

            if ((mover.HeldMoveButtons & MoveButtons.AnyDirection) == 0)
                continue;

            if (physics.LinearVelocity.Length() < 0.5f)
                continue;

            if (_nextStepNoise.TryGetValue(uid, out var next) && now < next)
                continue;

            var sprinting = physics.LinearVelocity.Length() > 3.5f;
            var priority = sprinting
                ? MriyaZombieNoisePriority.MediumSteps
                : MriyaZombieNoisePriority.CloseSteps;

            _nextStepNoise[uid] = now + (sprinting ? TimeSpan.FromSeconds(0.35) : TimeSpan.FromSeconds(0.55));
            EmitNoise(uid, priority);
        }
    }

    private void ExpireHearing()
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MriyaZombieHearingComponent, HTNComponent>();
        while (query.MoveNext(out var uid, out var hearing, out var htn))
        {
            if (hearing.HeardEntity == null)
                continue;

            if (now < hearing.HearUntil)
                continue;

            htn.Blackboard.Remove<EntityCoordinates>(InvestigateCoordsKey);

            hearing.HeardEntity = null;
            Dirty(uid, hearing);
        }
    }

    public void EmitNoise(EntityUid source, MriyaZombieNoisePriority priority)
    {
        if (!Exists(source))
            return;

        var sourceCoords = _transform.GetMapCoordinates(source);
        if (sourceCoords.MapId == MapId.Nullspace)
            return;

        var lookupCoords = _transform.ToCoordinates(sourceCoords);
        _noiseZombies.Clear();
        _lookup.GetEntitiesInRange(lookupCoords, 35f, _noiseZombies);

        foreach (var uid in _noiseZombies)
        {
            if (!TryComp<MriyaZombieHearingComponent>(uid, out var hearing))
                continue;

            if (!TryComp<HTNComponent>(uid, out var htn))
                continue;

            if (_mobState.IsDead(uid))
                continue;

            var radius = priority switch
            {
                MriyaZombieNoisePriority.CloseSteps => hearing.CloseStepsRadius,
                MriyaZombieNoisePriority.MediumSteps => hearing.MediumStepsRadius,
                MriyaZombieNoisePriority.StructureBreak => hearing.StructureBreakRadius,
                _ => hearing.GunshotRadius,
            };

            var zombieCoords = _transform.GetMapCoordinates(uid);
            if (sourceCoords.MapId != zombieCoords.MapId)
                continue;

            if ((sourceCoords.Position - zombieCoords.Position).Length() > radius)
                continue;

            var now = _timing.CurTime;

            if (hearing.HeardEntity != null && now < hearing.HearUntil && priority < hearing.CurrentPriority)
                continue;

            hearing.CurrentPriority = priority;
            hearing.HearUntil = now + hearing.HearMemory;
            hearing.HeardEntity = GetNetEntity(source);
            Dirty(uid, hearing);

            htn.Blackboard.SetValue(NPCBlackboard.NavClimb, true);
            htn.Blackboard.SetValue(InvestigateCoordsKey, new EntityCoordinates(source, Vector2.Zero));
            _npc.WakeNPC(uid, htn);

            EnsureComp<ClimbingComponent>(uid).CanClimb = true;
        }
    }

    private EntityUid? FindNearestPrey(MapCoordinates coords, float radius)
    {
        var ents = new HashSet<EntityUid>();
        _lookup.GetEntitiesInRange(_transform.ToCoordinates(coords), radius, ents);

        EntityUid? best = null;
        var bestDist = float.MaxValue;
        foreach (var uid in ents)
        {
            if (IsZombie(uid))
                continue;

            if (!HasComp<MobStateComponent>(uid))
                continue;

            if (_mobState.IsDead(uid) || _mobState.IsCritical(uid))
                continue;

            if (!HasComp<InputMoverComponent>(uid))
                continue;

            var c = _transform.GetMapCoordinates(uid);
            if (c.MapId != coords.MapId)
                continue;

            var dist = (c.Position - coords.Position).Length();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }

    private bool IsZombie(EntityUid uid)
    {
        return HasComp<MriyaZombieNPCComponent>(uid) || HasComp<ZombieComponent>(uid);
    }
}
