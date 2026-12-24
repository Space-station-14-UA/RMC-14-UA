using System.Numerics;
using Content.Server.NPC.HTN;
using Content.Server.Station.Systems;
using Content.Shared._Mriya.Zombies;
using Content.Shared.GameTicking;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Tag;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Zombies;

public sealed class MriyaZombieSpawnerSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly MriyaZombieHearingSystem _hearing = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly TurfSystem _turf = default!;
    [Dependency] private readonly TagSystem _tag = default!;
    [Dependency] private readonly StationSpawningSystem _stationSpawning = default!;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private static readonly ProtoId<TagPrototype> WallTag = "Wall";

    private const int MaxSpawnAttempts = 10;

    private readonly Dictionary<EntityUid, EntityUid> _minions = new();

    private readonly Dictionary<EntityUid, int> _deaths = new();

    private readonly Dictionary<EntityUid, (TimeSpan At, int Packs)> _pendingBonus = new();

    private readonly Dictionary<EntityUid, TimeSpan> _retryAt = new();
    private readonly List<EntityUid> _alivePlayers = new();
    private readonly List<EntityUid> _spawners = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MriyaZombieSpawnerComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent ev)
    {
        _minions.Clear();
        _deaths.Clear();
        _pendingBonus.Clear();
        _retryAt.Clear();
        _alivePlayers.Clear();
        _spawners.Clear();
    }

    private void OnMapInit(Entity<MriyaZombieSpawnerComponent> ent, ref MapInitEvent args)
    {
        _spawners.Add(ent.Owner);

        ent.Comp.BornAt = _timing.CurTime;
        ent.Comp.FiredWaves = 0;
        RandomizeSchedule(ent.Comp);
        _retryAt.Remove(ent);
        Dirty(ent);
    }

    private void RandomizeSchedule(MriyaZombieSpawnerComponent spawner)
    {
        if (spawner.Schedule.Count == 0)
            return;

        var jitter = Math.Max(0f, spawner.ScheduleJitter);
        var previous = 0f;
        foreach (var wave in spawner.Schedule)
        {
            var offset = jitter > 0f ? _random.NextFloat(-jitter, jitter) : 0f;
            wave.Minute = Math.Max(previous, Math.Max(0f, wave.Minute + offset));
            previous = wave.Minute;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MriyaZombieSpawnerComponent>();
        while (query.MoveNext(out var uid, out var spawner))
        {
            if (spawner.Prototypes.Count == 0 || spawner.FiredWaves >= spawner.Schedule.Count)
            {
                _pendingBonus.Remove(uid);
                _retryAt.Remove(uid);
                continue;
            }

            if (_retryAt.TryGetValue(uid, out var retryAt))
            {
                if (now < retryAt)
                    continue;

                _retryAt.Remove(uid);
            }

            if (_pendingBonus.TryGetValue(uid, out var pending) && now >= pending.At)
            {
                if (TryFindSpawnLocation((uid, spawner), out var bonusLocation))
                {
                    _pendingBonus.Remove(uid);
                    for (var i = 0; i < pending.Packs; i++)
                    {
                        SpawnWave(bonusLocation, spawner.Schedule[spawner.FiredWaves].Count);
                    }

                    Dirty(uid, spawner);
                }
                else
                {
                    _retryAt[uid] = now + RetryDelay;
                }
            }

            var ageMinutes = (float) (now - spawner.BornAt).TotalMinutes;
            var fired = false;
            while (spawner.FiredWaves < spawner.Schedule.Count
                && ageMinutes >= spawner.Schedule[spawner.FiredWaves].Minute)
            {
                if (!TryFindSpawnLocation((uid, spawner), out var location))
                {
                    _retryAt[uid] = now + RetryDelay;
                    break;
                }

                var count = spawner.Schedule[spawner.FiredWaves].Count;
                spawner.FiredWaves++;
                fired = true;
                SpawnWave(location, count);
            }

            if (fired)
                Dirty(uid, spawner);
        }
    }

    private bool TryFindSpawnLocation(
        Entity<MriyaZombieSpawnerComponent> source,
        out Entity<MriyaZombieSpawnerComponent> location)
    {
        RefreshAlivePlayers();

        if (!IsSeenByPlayer(source.Owner))
        {
            location = source;
            return true;
        }

        return TryFindNearestHiddenSpawner(source.Owner, out location);
    }

    private bool TryFindNearestHiddenSpawner(
        EntityUid source,
        out Entity<MriyaZombieSpawnerComponent> location)
    {
        location = default;

        var sourceCoords = _transform.GetMapCoordinates(source);
        var bestDistance = float.MaxValue;

        foreach (var uid in _spawners)
        {
            if (uid == source || TerminatingOrDeleted(uid)
                || !TryComp(uid, out MriyaZombieSpawnerComponent? spawner)
                || !TryComp(uid, out TransformComponent? xform)
                || spawner.Prototypes.Count == 0)
            {
                continue;
            }

            var coords = _transform.ToMapCoordinates(xform.Coordinates);
            if (coords.MapId != sourceCoords.MapId)
                continue;

            var distance = (coords.Position - sourceCoords.Position).Length();
            if (distance >= bestDistance)
                continue;

            if (IsSeenByPlayer(uid))
                continue;

            bestDistance = distance;
            location = (uid, spawner);
        }

        return location.Owner.IsValid();
    }

    private void RefreshAlivePlayers()
    {
        _alivePlayers.Clear();
        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (query.MoveNext(out var player, out _, out var mobState))
        {
            if (_mobState.IsAlive(player, mobState))
                _alivePlayers.Add(player);
        }
    }

    private bool IsSeenByPlayer(EntityUid spawner)
    {
        if (!TryComp<MriyaZombieSpawnerComponent>(spawner, out var comp))
            return false;

        var spawnerPos = _transform.GetMapCoordinates(spawner);
        foreach (var player in _alivePlayers)
        {
            var playerPos = _transform.GetMapCoordinates(player);
            if (playerPos.MapId != spawnerPos.MapId
                || (playerPos.Position - spawnerPos.Position).Length() > comp.VisibilityRange)
            {
                continue;
            }

            if (_interaction.InRangeUnobstructed(spawner, player, comp.VisibilityRange))
                return true;
        }

        return false;
    }

    private int ScaleForPlayers(int count)
    {
        if (count <= 0 || _alivePlayers.Count <= 0 || _alivePlayers.Count >= 20)
            return count;

        return Math.Max(1, (int) Math.Ceiling(count * _alivePlayers.Count / 20f));
    }

    private void SpawnWave(Entity<MriyaZombieSpawnerComponent> ent, int count)
    {
        var coords = Transform(ent).Coordinates;
        var nearby = CountNearbyZombies(coords, 30f);
        count = Math.Min(count, Math.Max(0, ent.Comp.MaxAlive - nearby));
        count = ScaleForPlayers(count);
        if (count <= 0)
            return;

        for (var i = 0; i < count; i++)
        {
            var proto = _random.Pick(ent.Comp.Prototypes);

            if (!TryFindSpawnTile(coords, ent.Comp.SpawnRadius, out var at))
                continue;

            var zombie = Spawn(proto, at);
            _minions[zombie] = ent.Owner;
            EquipOutfit(zombie, ent.Comp);
            RallyNewborn(zombie);
        }
    }

    private void EquipOutfit(EntityUid zombie, MriyaZombieSpawnerComponent spawner)
    {
        if (spawner.Outfits.Count == 0)
            return;

        var totalWeight = 0f;
        foreach (var outfit in spawner.Outfits)
        {
            if (outfit.Weight > 0f)
                totalWeight += outfit.Weight;
        }

        if (totalWeight <= 0f)
            return;

        var roll = _random.NextFloat(totalWeight);
        var gear = spawner.Outfits[^1].Gear;
        foreach (var outfit in spawner.Outfits)
        {
            if (outfit.Weight <= 0f)
                continue;

            roll -= outfit.Weight;
            if (roll > 0f)
                continue;

            gear = outfit.Gear;
            break;
        }

        _stationSpawning.EquipStartingGear(zombie, gear, raiseEvent: false);
    }

    private bool TryFindSpawnTile(EntityCoordinates origin, float radius, out EntityCoordinates at)
    {
        at = origin;

        for (var attempt = 0; attempt < MaxSpawnAttempts; attempt++)
        {
            var offset = _random.NextVector2(radius);
            var candidate = origin.Offset(offset);

            if (TileHasWall(candidate))
                continue;

            at = candidate;
            return true;
        }

        return false;
    }

    private bool TileHasWall(EntityCoordinates coords)
    {
        foreach (var uid in _turf.GetEntitiesInTile(coords, LookupFlags.Static))
        {
            if (_tag.HasTag(uid, WallTag))
                return true;
        }

        return false;
    }

    public void OnZombieDied(EntityUid zombie)
    {
        if (!_minions.Remove(zombie, out var spawner))
            return;

        if (TerminatingOrDeleted(spawner) || !TryComp<MriyaZombieSpawnerComponent>(spawner, out var comp))
        {
            _deaths.Remove(spawner);
            return;
        }

        _deaths.TryGetValue(spawner, out var deaths);
        deaths++;
        if (deaths < 3)
        {
            _deaths[spawner] = deaths;
            return;
        }

        _deaths[spawner] = 0;
        if (comp.FiredWaves >= comp.Schedule.Count)
            return;

        if (_pendingBonus.TryGetValue(spawner, out var pending))
            _pendingBonus[spawner] = (pending.At, pending.Packs + 1);
        else
            _pendingBonus[spawner] = (_timing.CurTime + RollBonusDelay(comp), 1);
    }

    private TimeSpan RollBonusDelay(MriyaZombieSpawnerComponent spawner)
    {
        var variance = spawner.BonusDelayVariance;
        if (variance <= TimeSpan.Zero)
            return spawner.BonusDelay;

        var minTicks = Math.Max(0L, (spawner.BonusDelay - variance).Ticks);
        var maxTicks = Math.Max(minTicks, (spawner.BonusDelay + variance).Ticks);
        if (maxTicks <= minTicks)
            return TimeSpan.FromTicks(minTicks);

        return TimeSpan.FromTicks(_random.NextLong(minTicks, maxTicks));
    }


    private void RallyNewborn(EntityUid zombie)
    {
        if (!TryComp<HTNComponent>(zombie, out var htn)
            || !TryComp<MriyaZombieHearingComponent>(zombie, out var hearing))
        {
            return;
        }

        _hearing.TryArmDrift((zombie, hearing, htn));
    }

    private int CountNearbyZombies(EntityCoordinates coords, float radius)
    {
        var count = 0;
        foreach (var uid in _lookup.GetEntitiesInRange(coords, radius))
        {
            if (HasComp<MriyaZombieSpawnerComponent>(uid))
                continue;
            if (!HasComp<MriyaZombieNPCComponent>(uid))
                continue;
            if (TryComp<MobStateComponent>(uid, out var mobState) && !_mobState.IsAlive(uid, mobState))
                continue;
            count++;
        }

        return count;
    }
}
