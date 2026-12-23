using System.Numerics;
using Content.Server.Body.Systems;
using Content.Server.Chat;
using Content.Server.Chat.Systems;
using Content.Server.Destructible;
using Content.Server.Doors.Systems;
using Content.Shared._RMC14.Doors;
using Content.Shared._RMC14.Entrenching;
using Content.Shared._RMC14.Vehicle;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._Mriya.Zombies;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Climbing.Components;
using Content.Shared.Climbing.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Destructible;
using Content.Shared.Doors.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Traits.Assorted;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Zombies;

public sealed class MriyaZombieNPCSystem : EntitySystem
{
    [Dependency] private readonly BodySystem _body = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;
    [Dependency] private readonly ClimbSystem _climb = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly AutoEmoteSystem _autoEmote = default!;
    [Dependency] private readonly EmoteOnDamageSystem _emoteOnDamage = default!;
    [Dependency] private readonly MriyaZombieSpawnerSystem _spawner = default!;
    [Dependency] private readonly MriyaZombieEconomySystem _economy = default!;
    [Dependency] private readonly SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private readonly SharedCombatModeSystem _combat = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly DoorSystem _doors = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedMindSystem _mind = default!;
    [Dependency] private readonly NPCSystem _npc = default!;
    [Dependency] private readonly VehicleSystem _vehicle = default!;

    public const string VehicleCoordsKey = "MriyaVehicleCoords";
    public const string VehicleTargetKey = "MriyaVehicleTarget";
    public const string FinisherCoordsKey = "MriyaFinisherCoords";
    public const string FinisherTargetKey = "MriyaFinisherTarget";

    private const float VehiclePursuitRange = 20f;
    private const float VehicleForceEnterRange = 2f;

    private static readonly ProtoId<SoundCollectionPrototype> ZombieSounds = "ZombieScreams";

    private readonly Dictionary<EntityUid, (Vector2 LeadPos, float BestDist, TimeSpan Since)> _stuck = new();
    private readonly Dictionary<EntityUid, TimeSpan> _barricadeSince = new();
    private readonly HashSet<Entity<DoorComponent>> _nearbyDoors = new();
    private readonly List<VehicleCandidate> _vehicleCandidates = new();
    private readonly record struct VehicleCandidate(EntityUid Vehicle, MapId MapId, Vector2 Position);
    private float _stuckAcc;

    private static readonly TimeSpan ChewAfter = TimeSpan.FromSeconds(1.5);

    private static readonly TimeSpan DropLeadAfter = TimeSpan.FromSeconds(8);

    private const float CrawlWalkSpeed = 0.8f;
    private const float CrawlSprintSpeed = 1.2f;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MriyaZombieNPCComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MriyaZombieNPCComponent, DamageChangedEvent>(OnDamaged, after: [typeof(MobStateSystem)]);
        SubscribeLocalEvent<MriyaZombieNPCComponent, StandAttemptEvent>(OnStandAttempt);
        SubscribeLocalEvent<MriyaZombieNPCComponent, EmoteEvent>(OnEmote);
        SubscribeLocalEvent<MriyaZombieNPCComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<MriyaZombieNPCComponent, StartCollideEvent>(OnCollide);
    }

    private void OnCollide(Entity<MriyaZombieNPCComponent> ent, ref StartCollideEvent args)
    {
        var other = args.OtherEntity;
        if (!TryComp<ClimbableComponent>(other, out var climbable))
            return;

        if (!TryComp<ClimbingComponent>(ent, out var climbing) || !climbing.CanClimb)
            return;

        if (climbing.IsClimbing || climbing.DoAfter != null)
            return;

        if (_mobState.IsDead(ent) || _standing.IsDown(ent))
            return;

        _climb.TryClimb(ent, ent, other, out _, climbable, climbing);
    }

    private void OnMapInit(EntityUid uid, MriyaZombieNPCComponent comp, MapInitEvent args)
    {
        if (TryComp<HandsComponent>(uid, out var hands))
        {
            _hands.RemoveHands((uid, hands));
            RemComp<HandsComponent>(uid);
        }

        RemComp<PullerComponent>(uid);
        EnsureComp<UnrevivableComponent>(uid);
        _autoEmote.AddEmote(uid, "ZombieGroan");
        _emoteOnDamage.AddEmote(uid, "Scream");
    }

    private void OnEmote(EntityUid uid, MriyaZombieNPCComponent comp, ref EmoteEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        _audio.PlayPvs(new SoundCollectionSpecifier(ZombieSounds), uid);
    }

    private void OnMobStateChanged(Entity<MriyaZombieNPCComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Dead)
            return;

        _autoEmote.RemoveEmote(ent, "ZombieGroan");
        _emoteOnDamage.RemoveEmote(ent, "Scream");
        RemComp<AutoEmoteComponent>(ent);
        RemComp<EmoteOnDamageComponent>(ent);

        EnsureComp<TimedDespawnComponent>(ent).Lifetime = 2 * 60f;

        _spawner.OnZombieDied(ent);

        var killer = ResolvePlayerAttacker(args.Origin) ?? ent.Comp.LastAttacker;
        _economy.OnZombieKilled(ent.Owner, killer);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _stuckAcc += frameTime;
        if (_stuckAcc < 0.5f)
            return;

        _stuckAcc = 0f;

        var now = _timing.CurTime;
        CollectVehicleCandidates();

        var doorQuery = GetEntityQuery<DoorComponent>();
        var airlockQuery = GetEntityQuery<AirlockComponent>();
        var query = EntityQueryEnumerator<MriyaZombieNPCComponent, HTNComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var htn, out var xform))
        {
            if (_mobState.IsDead(uid) || TerminatingOrDeleted(uid))
            {
                _stuck.Remove(uid);
                continue;
            }

            UpdateVehicleBehavior(uid, htn, xform);
            ValidateFinisherKeys(htn);

            if (!TryComp<NPCSteeringComponent>(uid, out _))
            {
                _stuck.Remove(uid);
                continue;
            }

            TryComp<MriyaZombieHearingComponent>(uid, out var hearing);

            var pos = _transform.ToMapCoordinates(xform.Coordinates);
            var lead = GetLeadMapPos(htn);
            if (lead == null || lead.Value.MapId != pos.MapId)
            {
                _stuck.Remove(uid);
                continue;
            }

            var leadPos = lead.Value.Position;
            var dist = (leadPos - pos.Position).Length();

            TryBumpDoors((uid, xform));

            if (!_stuck.TryGetValue(uid, out var track)
                || (track.LeadPos - leadPos).Length() > 0.5f)
            {
                _stuck[uid] = (leadPos, dist, now);
                continue;
            }

            if (dist < track.BestDist - 0.25f)
            {
                track.BestDist = dist;
                track.Since = now;
                _stuck[uid] = track;
                continue;
            }

            if (dist > track.BestDist + 1f)
            {
                track.BestDist = dist;
                track.Since = now;
                _stuck[uid] = track;
                continue;
            }

            var held = now - track.Since;

            if (HasLiveTarget(htn) || HasFreshNoise(htn, hearing, now))
            {
                if (IsNearBarricade((uid, xform)))
                {
                    if (!_barricadeSince.TryGetValue(uid, out var barricadeStarted))
                    {
                        barricadeStarted = now;
                        _barricadeSince[uid] = barricadeStarted;
                    }

                    if (now - barricadeStarted >= ChewAfter)
                        SmashAhead((uid, xform), doorQuery, airlockQuery);
                }
                else
                {
                    _barricadeSince.Remove(uid);
                }

                if (held >= ChewAfter && dist > 1.6f)
                    SmashAhead((uid, xform), doorQuery, airlockQuery);
                continue;
            }

            if (held >= DropLeadAfter)
            {
                htn.Blackboard.Remove<EntityCoordinates>(MriyaZombieHearingSystem.DriftCoordsKey);
                if (!HasFreshNoise(htn, hearing, now))
                    htn.Blackboard.Remove<EntityCoordinates>(MriyaZombieHearingSystem.InvestigateCoordsKey);
                _stuck.Remove(uid);
            }
        }
    }

    private void CollectVehicleCandidates()
    {
        _vehicleCandidates.Clear();

        var query = EntityQueryEnumerator<VehicleEnterComponent, VehicleInteriorComponent, TransformComponent>();
        while (query.MoveNext(out var vehicle, out _, out var interior, out var xform))
        {
            if (TerminatingOrDeleted(vehicle) ||
                !HasLivingNonZombieOccupant(interior.Passengers) &&
                !HasLivingNonZombieOccupant(interior.Xenos))
            {
                continue;
            }

            var mapCoords = _transform.ToMapCoordinates(xform.Coordinates);
            if (mapCoords.MapId == MapId.Nullspace)
                continue;

            _vehicleCandidates.Add(new VehicleCandidate(vehicle, mapCoords.MapId, mapCoords.Position));
        }
    }

    private bool HasLivingNonZombieOccupant(HashSet<EntityUid> occupants)
    {
        foreach (var occupant in occupants)
        {
            if (TerminatingOrDeleted(occupant) ||
                HasComp<MriyaZombieNPCComponent>(occupant) ||
                !TryComp<MobStateComponent>(occupant, out var mobState) ||
                _mobState.IsDead(occupant, mobState))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private bool TryGetVehicleCandidate(EntityUid vehicle, out VehicleCandidate candidate)
    {
        foreach (var existing in _vehicleCandidates)
        {
            if (existing.Vehicle != vehicle)
                continue;

            candidate = existing;
            return true;
        }

        candidate = default;
        return false;
    }

    private void UpdateVehicleBehavior(EntityUid uid, HTNComponent htn, TransformComponent xform)
    {
        if (_vehicle.TryGetVehicleFromInterior(uid, out var occupantVehicle) &&
            occupantVehicle is { } currentVehicle &&
            !TerminatingOrDeleted(currentVehicle))
        {
            if (!TryGetVehicleCandidate(currentVehicle, out _))
            {
                if (_vehicle.TryForceExitVehicle(currentVehicle, uid))
                {
                    ClearVehicleKeys(htn);
                    ClearInteriorCombatKeys(htn);
                    _stuck.Remove(uid);
                    _npc.WakeNPC(uid, htn);
                }
            }
            else
            {
                ClearVehicleKeys(htn);
            }

            return;
        }

        var mapCoords = _transform.ToMapCoordinates(xform.Coordinates);
        if (mapCoords.MapId == MapId.Nullspace)
        {
            ClearVehicleKeys(htn);
            return;
        }

        EntityUid? targetVehicle = null;
        Vector2 targetPosition = default;

        if (htn.Blackboard.TryGetValue<EntityUid>(VehicleTargetKey, out var existingTarget, EntityManager) &&
            !TerminatingOrDeleted(existingTarget) &&
            TryGetVehicleCandidate(existingTarget, out var existingCandidate) &&
            existingCandidate.MapId == mapCoords.MapId &&
            (existingCandidate.Position - mapCoords.Position).LengthSquared() <= VehiclePursuitRange * VehiclePursuitRange)
        {
            targetVehicle = existingTarget;
            targetPosition = existingCandidate.Position;
        }
        else
        {
            var bestDistanceSquared = VehiclePursuitRange * VehiclePursuitRange;
            foreach (var candidate in _vehicleCandidates)
            {
                if (candidate.MapId != mapCoords.MapId)
                    continue;

                var distanceSquared = (candidate.Position - mapCoords.Position).LengthSquared();
                if (distanceSquared > bestDistanceSquared)
                    continue;

                bestDistanceSquared = distanceSquared;
                targetVehicle = candidate.Vehicle;
                targetPosition = candidate.Position;
            }
        }

        if (targetVehicle is not { } vehicle)
        {
            ClearVehicleKeys(htn);
            return;
        }

        if ((targetPosition - mapCoords.Position).LengthSquared() <= VehicleForceEnterRange * VehicleForceEnterRange &&
            _vehicle.TryForceEnterVehicle(vehicle, uid))
        {
            ClearVehicleKeys(htn);
            ClearInteriorCombatKeys(htn);
            _stuck.Remove(uid);
            _npc.WakeNPC(uid, htn);
            return;
        }

        var changed = !htn.Blackboard.TryGetValue<EntityUid>(VehicleTargetKey, out var previous, EntityManager) ||
                      previous != vehicle;
        htn.Blackboard.SetValue(VehicleTargetKey, vehicle);
        htn.Blackboard.SetValue(VehicleCoordsKey, Transform(vehicle).Coordinates);

        if (changed)
            _npc.WakeNPC(uid, htn);
    }

    private void ValidateFinisherKeys(HTNComponent htn)
    {
        if (!htn.Blackboard.TryGetValue<EntityUid>(FinisherTargetKey, out var target, EntityManager) ||
            TerminatingOrDeleted(target))
        {
            htn.Blackboard.Remove<EntityUid>(FinisherTargetKey);
            htn.Blackboard.Remove<EntityCoordinates>(FinisherCoordsKey);
        }
    }

    private static void ClearVehicleKeys(HTNComponent htn)
    {
        htn.Blackboard.Remove<EntityUid>(VehicleTargetKey);
        htn.Blackboard.Remove<EntityCoordinates>(VehicleCoordsKey);
    }

    private static void ClearInteriorCombatKeys(HTNComponent htn)
    {
        htn.Blackboard.Remove<EntityUid>("Target");
        htn.Blackboard.Remove<EntityCoordinates>("TargetCoordinates");
        htn.Blackboard.Remove<EntityUid>(FinisherTargetKey);
        htn.Blackboard.Remove<EntityCoordinates>(FinisherCoordsKey);
    }

    private MapCoordinates? GetLeadMapPos(HTNComponent htn)
    {
        if (htn.Blackboard.TryGetValue<EntityUid>("Target", out var target, EntityManager)
            && !TerminatingOrDeleted(target)
            && TryComp<TransformComponent>(target, out var targetXform))
        {
            return _transform.ToMapCoordinates(targetXform.Coordinates);
        }

        if (htn.Blackboard.TryGetValue<EntityCoordinates>(VehicleCoordsKey, out var vehicleCoords, EntityManager)
            && vehicleCoords.IsValid(EntityManager))
        {
            return _transform.ToMapCoordinates(vehicleCoords);
        }

        if (htn.Blackboard.TryGetValue<EntityCoordinates>(FinisherCoordsKey, out var finisherCoords, EntityManager)
            && finisherCoords.IsValid(EntityManager))
        {
            return _transform.ToMapCoordinates(finisherCoords);
        }

        if (htn.Blackboard.TryGetValue<EntityCoordinates>(
                MriyaZombieHearingSystem.InvestigateCoordsKey, out var investigate, EntityManager)
            && investigate.IsValid(EntityManager))
        {
            return _transform.ToMapCoordinates(investigate);
        }

        if (htn.Blackboard.TryGetValue<EntityCoordinates>(
                MriyaZombieHearingSystem.DriftCoordsKey, out var drift, EntityManager)
            && drift.IsValid(EntityManager))
        {
            return _transform.ToMapCoordinates(drift);
        }

        return null;
    }

    private bool HasLiveTarget(HTNComponent htn)
    {
        return htn.Blackboard.ContainsKey("Target")
            || htn.Blackboard.ContainsKey(VehicleTargetKey)
            || htn.Blackboard.ContainsKey(FinisherTargetKey);
    }

    private bool HasFreshNoise(HTNComponent htn, MriyaZombieHearingComponent? hearing, TimeSpan now)
    {
        return hearing != null
            && htn.Blackboard.ContainsKey(MriyaZombieHearingSystem.InvestigateCoordsKey)
            && hearing.HeardEntity != null
            && now < hearing.HearUntil;
    }

    private bool IsNearBarricade(Entity<TransformComponent> ent)
    {
        var nearby = new HashSet<EntityUid>();
        _lookup.GetEntitiesInRange(ent.Owner, 2f, nearby);

        foreach (var other in nearby)
        {
            if (HasComp<BarricadeComponent>(other))
                return true;
        }

        return false;
    }

    private void TryBumpDoors(Entity<TransformComponent> ent)
    {
        _nearbyDoors.Clear();
        _lookup.GetEntitiesInRange<DoorComponent>(ent.Comp.Coordinates, 1.8f, _nearbyDoors);

        foreach (var doorEnt in _nearbyDoors)
        {
            var other = doorEnt.Owner;
            var door = doorEnt.Comp;

            if (other == ent.Owner
                || HasComp<RMCPodDoorComponent>(other)
                || HasComp<BarricadeComponent>(other)
                || !door.BumpOpen
                || door.State is not (DoorState.Closed or DoorState.Denying))
            {
                continue;
            }

            _doors.TryOpen(other, door, ent.Owner, quiet: true);
        }
    }

    private void SmashAhead(Entity<TransformComponent> ent, EntityQuery<DoorComponent> doorQuery, EntityQuery<AirlockComponent> airlockQuery)
    {
        if (!TryComp<MeleeWeaponComponent>(ent.Owner, out var melee))
            return;

        var myPos = _transform.ToMapCoordinates(ent.Comp.Coordinates);
        var nearby = new HashSet<EntityUid>();
        _lookup.GetEntitiesInRange(ent.Owner, 2.2f, nearby);

        EntityUid? best = null;
        var bestDist = float.MaxValue;
        foreach (var other in nearby)
        {
            if (other == ent.Owner
                || !HasComp<DestructibleComponent>(other)
                || HasComp<MobStateComponent>(other)
                || !TryComp<TransformComponent>(other, out var otherXform))
            {
                continue;
            }

            if (doorQuery.TryGetComponent(other, out var door) && door.BumpOpen
                && (!airlockQuery.TryGetComponent(other, out var airlock) || airlock.Powered))
            {
                continue;
            }

            var dist = (_transform.ToMapCoordinates(otherXform.Coordinates).Position - myPos.Position).Length();
            if (dist >= bestDist)
                continue;

            if (dist - 0.7f > melee.Range)
                continue;

            bestDist = dist;
            best = other;
        }

        if (best == null)
            return;

        var targetPos = _transform.ToMapCoordinates(Comp<TransformComponent>(best.Value).Coordinates);
        var delta = targetPos.Position - myPos.Position;
        if (delta.LengthSquared() > 0.01f)
            _transform.SetWorldRotation(ent.Owner, new Angle(Math.Atan2(delta.Y, delta.X)));

        _combat.SetInCombatMode(ent.Owner, true);
        _melee.AttemptLightAttack(ent.Owner, ent.Owner, melee, best.Value);
        _combat.SetInCombatMode(ent.Owner, false);
    }

    private void OnDamaged(EntityUid uid, MriyaZombieNPCComponent comp, DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.DamageDelta == null)
            return;

        if (ResolvePlayerAttacker(args.Origin) is { } attacker)
            comp.LastAttacker = attacker;

        if (HasComp<MobStateComponent>(uid) && _mobState.IsDead(uid))
            return;

        if (!HasHead(uid))
        {
            _mobState.ChangeMobState(uid, MobState.Dead);
            return;
        }

        var delta = (float) args.DamageDelta.GetTotal();
        if (delta <= 0)
            return;

        comp.AccumulatedDamage += delta;

        while (comp.AccumulatedDamage >= comp.DamagePerLimbLoss)
        {
            comp.AccumulatedDamage -= comp.DamagePerLimbLoss;
            if (!TrySeverRandomLimb((uid, comp)))
                break;

            if (_mobState.IsDead(uid))
                break;
        }

        EnforceLegRule(uid);
        Dirty(uid, comp);
    }

    private void EnforceLegRule(EntityUid uid)
    {
        if (HasComp<MobStateComponent>(uid) && _mobState.IsDead(uid))
            return;

        if (CountLegs(uid) >= 2)
            return;

        if (CountLegs(uid) == 0)
            _movement.ChangeBaseSpeed(uid, CrawlWalkSpeed, CrawlSprintSpeed, 20f);

        _standing.Down(uid, force: true);
    }

    private void OnStandAttempt(Entity<MriyaZombieNPCComponent> ent, ref StandAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (CountLegs(ent) < 2)
            args.Cancel();
    }

    private int CountLegs(EntityUid uid)
    {
        if (!TryComp<BodyComponent>(uid, out var body))
            return 0;

        var count = 0;
        foreach (var _ in _body.GetBodyChildrenOfType(uid, BodyPartType.Leg, body))
        {
            count++;
        }

        return count;
    }

    private bool HasHead(EntityUid uid)
    {
        if (!TryComp<BodyComponent>(uid, out var body))
            return false;

        foreach (var _ in _body.GetBodyChildrenOfType(uid, BodyPartType.Head, body))
        {
            return true;
        }

        return false;
    }

    private EntityUid? ResolvePlayerAttacker(EntityUid? origin)
    {
        if (origin is not { } source)
            return null;

        if (TryComp<ProjectileComponent>(source, out var projectile) && projectile.Shooter is { } shooter)
            source = shooter;
        else if (TryComp<ThrownItemComponent>(source, out var thrown) && thrown.Thrower is { } thrower)
            source = thrower;

        return _mind.TryGetMind(source, out _, out _) ? source : null;
    }

    private bool TrySeverRandomLimb(Entity<MriyaZombieNPCComponent> ent)
    {
        if (!TryComp<BodyComponent>(ent, out var body))
            return false;

        var pool = new List<(EntityUid Id, bool IsHead)>();

        foreach (var (id, _) in _body.GetBodyChildrenOfType(ent, BodyPartType.Head, body))
        {
            pool.Add((id, true));
            break;
        }

        foreach (var (id, _) in _body.GetBodyChildrenOfType(ent, BodyPartType.Arm, body))
        {
            pool.Add((id, false));
        }

        foreach (var (id, _) in _body.GetBodyChildrenOfType(ent, BodyPartType.Leg, body))
        {
            pool.Add((id, false));
        }

        if (pool.Count == 0)
            return false;

        var pick = _random.Pick(pool);

        var visualLayer = GetDamageVisualLayer(pick.Id);

        _transform.AttachToGridOrMap(pick.Id);

        if (visualLayer != null)
        {
            _appearance.SetData(ent, visualLayer.Value, true);
        }

        if (TryComp<HumanoidAppearanceComponent>(ent, out var humanoid))
        {
            foreach (var (childId, _) in _body.GetBodyPartChildren(pick.Id))
            {
                EnsureComp<AppearanceComponent>(childId);
                EnsureComp<MriyaSeveredPartTintComponent>(childId);
                _appearance.SetData(childId, MriyaSeveredPartVisuals.SkinTint, humanoid.SkinColor);
            }
        }

        foreach (var (childId, _) in _body.GetBodyPartChildren(pick.Id))
        {
            var childDespawn = EnsureComp<TimedDespawnComponent>(childId);
            childDespawn.Lifetime = 60f;
        }

        if (pick.IsHead)
        {
            _mobState.ChangeMobState(ent, MobState.Dead);
        }

        return true;
    }

    private HumanoidVisualLayers? GetDamageVisualLayer(EntityUid partId)
    {
        var slot = _body.GetParentPartAndSlotOrNull(partId);
        if (slot == null)
            return null;

        return slot.Value.Slot.ToLowerInvariant() switch
        {
            "head" => HumanoidVisualLayers.Head,
            "right_arm" => HumanoidVisualLayers.RArm,
            "left_arm" => HumanoidVisualLayers.LArm,
            "right_leg" => HumanoidVisualLayers.RLeg,
            "left_leg" => HumanoidVisualLayers.LLeg,
            _ => null,
        };
    }
}
