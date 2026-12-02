using System.Linq;
using System.Numerics;
using Content.Server._Mriya.Zombies;
using Content.Server._RMC14.GameStates;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.GameTicking.Rules.Components;
using Content.Server.RoundEnd;
using Content.Server.Station;
using Content.Server.Station.Components;
using Content.Server.Station.Systems;
using Content.Shared._Mriya.Zombies;
using Content.Shared._RMC14.Dropship;
using Content.Shared._RMC14.Rules;
using Content.Shared._RMC14.TacticalMap;
using Content.Shared.GameTicking.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Zombies;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Robust.Shared.EntitySerialization.Systems;

namespace Content.Server._Mriya.Rules.Zombies;

public sealed class MriyaZombieOutbreakRuleSystem : GameRuleSystem<MriyaZombieOutbreakRuleComponent>
{
    [Dependency] private readonly GameTicker _gameTicker = default!;
    [Dependency] private readonly MapLoaderSystem _mapLoader = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly RoundEndSystem _roundEnd = default!;
    [Dependency] private readonly SharedMapSystem _mapSystem = default!;
    [Dependency] private readonly StationJobsSystem _stationJobs = default!;
    [Dependency] private readonly StationSystem _station = default!;
    [Dependency] private readonly MriyaDayNightCycleSystem _dayNight = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly RMCPvsSystem _rmcPvs = default!;

    private static readonly TimeSpan HudUpdateInterval = TimeSpan.FromSeconds(1);

    private const string ToriiPrototypeId = "RMCTorii";

    private static readonly ResPath OutbreakMap = new("/Maps/_Mriya/Planets/zombie_bosenmori_basho.yml");

    protected override void Started(EntityUid uid, MriyaZombieOutbreakRuleComponent component, GameRuleComponent gameRule, GameRuleStartedEvent args)
    {
        base.Started(uid, component, gameRule, args);

        if (!_mapLoader.TryLoadMap(OutbreakMap, out var map, out var grids) || grids.Count == 0)
        {
            Log.Error("При завантаженні мапи спалаху відбулася помилка. Завершення раунду.");
            _roundEnd.EndRound();
            return;
        }

        EnsureComp<RMCPlanetComponent>(map.Value);
        EnsureComp<TacticalMapComponent>(map.Value);

        _mapSystem.InitializeMap(map.Value.Comp.MapId);

        var planetGrid = grids.First().Owner;
        component.PlanetGrid = planetGrid;

        var station = _station.InitializeNewStation(
            new StationConfig { StationPrototype = "MRZombieOutbreakStation" },
            new[] { planetGrid },
            "Колонія Бошенморі Башо");
        component.Station = station;

        var jobs = EnsureComp<StationJobsComponent>(station);
        _stationJobs.MakeJobUnlimited(station, "MRZombieRifleman", jobs);
        _stationJobs.TrySetJobSlot(station, "MRZombieMedic", 4, true, jobs);
        _stationJobs.TrySetJobSlot(station, "MRZombieEngineer", 3, true, jobs);
        _stationJobs.TrySetJobSlot(station, "MRZombieChef", 2, true, jobs);
        _stationJobs.TrySetJobSlot(station, "MRZombieCourier", 2, true, jobs);

        var cycleQuery = EntityQueryEnumerator<MriyaDayNightCycleComponent, TransformComponent>();
        while (cycleQuery.MoveNext(out var marker, out _, out var markerXform))
        {
            if (markerXform.GridUid != planetGrid)
                continue;

            _dayNight.StartWithDay(marker);
        }

        StartPhase(component, 0, _timing.CurTime);
    }

    private void StartPhase(MriyaZombieOutbreakRuleComponent component, int index, TimeSpan now)
    {
        component.PhaseIndex = index;

        if (index >= component.PhaseDurations.Count)
        {
            component.Phase = MriyaZombieOutbreakPhase.None;
            component.PhaseEndsAt = TimeSpan.Zero;
            if (component.EvacuationTarget is { } old)
                _rmcPvs.RemoveGlobalOverride(old);
            component.EvacuationTarget = null;
            BroadcastHud(component);
            return;
        }

        component.Phase = (MriyaZombieOutbreakPhase) (index + 1);
        component.PhaseEndsAt = now + component.PhaseDurations[index];

        if (component.Phase == MriyaZombieOutbreakPhase.Evacuation)
        {
            SelectEvacuationTarget(component);
        }
        else
        {
            if (component.EvacuationTarget is { } old)
                _rmcPvs.RemoveGlobalOverride(old);
            component.EvacuationTarget = null;
        }

        BroadcastHud(component);
    }

    private void AdvancePhase(MriyaZombieOutbreakRuleComponent component, TimeSpan now)
    {
        StartPhase(component, component.PhaseIndex + 1, now);
    }

    public bool ForceEvacuation()
    {
        var query = QueryActiveRules();
        while (query.MoveNext(out var uid, out _, out var component, out _))
        {
            var evacIndex = (int) MriyaZombieOutbreakPhase.Evacuation - 1;
            if (component.PhaseDurations.Count > 0)
                evacIndex = Math.Min(evacIndex, component.PhaseDurations.Count - 1);

            StartPhase(component, evacIndex, _timing.CurTime);
            return true;
        }

        return false;
    }

    private void SelectEvacuationTarget(MriyaZombieOutbreakRuleComponent component)
    {
        if (component.EvacuationTarget is { } oldTarget)
            _rmcPvs.RemoveGlobalOverride(oldTarget);

        component.EvacuationTarget = null;

        MapId? planetMap = null;
        if (component.PlanetGrid is { } grid)
            planetMap = _transform.GetMapId(grid);

        var players = new List<Vector2>();
        var playerQuery = EntityQueryEnumerator<ActorComponent, MobStateComponent, TransformComponent>();
        while (playerQuery.MoveNext(out var player, out _, out var mobState, out var pxform))
        {
            if (TerminatingOrDeleted(player))
                continue;
            if (!_mobState.IsAlive(player, mobState))
                continue;
            if (HasComp<MriyaZombieNPCComponent>(player) || HasComp<ZombieComponent>(player))
                continue;
            if (planetMap is { } pmap && pxform.MapID != pmap)
                continue;

            players.Add(pxform.WorldPosition);
        }

        EntityUid? best = null;
        var bestNearby = int.MaxValue;
        var bestNearest = float.MinValue;
        var bestSum = float.MinValue;

        void Consider(EntityUid candidate, TransformComponent xform)
        {
            if (planetMap is { } pmap && xform.MapID != pmap)
                return;

            var pos = xform.WorldPosition;

            var nearby = 0;
            var nearest = float.MaxValue;
            var sum = 0f;
            foreach (var playerPos in players)
            {
                var dist = (playerPos - pos).Length();
                sum += dist;
                if (dist < nearest)
                    nearest = dist;
                if (dist <= component.EvacNearRadius)
                    nearby++;
            }

            if (players.Count == 0)
                nearest = float.MaxValue;

            if (nearby > bestNearby)
                return;
            if (nearby == bestNearby && nearest < bestNearest)
                return;
            if (nearby == bestNearby && Math.Abs(nearest - bestNearest) < 0.001f && sum <= bestSum)
                return;

            best = candidate;
            bestNearby = nearby;
            bestNearest = nearest;
            bestSum = sum;
        }

        var dropQuery = EntityQueryEnumerator<DropshipDestinationComponent, TransformComponent>();
        while (dropQuery.MoveNext(out var uid, out _, out var xform))
            Consider(uid, xform);

        var toriiQuery = EntityQueryEnumerator<TransformComponent>();
        while (toriiQuery.MoveNext(out var uid, out var xform))
        {
            if (HasComp<DropshipDestinationComponent>(uid))
                continue;
            if (MetaData(uid).EntityPrototype?.ID != ToriiPrototypeId)
                continue;

            Consider(uid, xform);
        }

        component.EvacuationTarget = best;

        if (best is { } bestTarget)
            _rmcPvs.AddGlobalOverride(bestTarget);
    }

    private void BroadcastHud(MriyaZombieOutbreakRuleComponent component)
    {
        var active = component.Phase != MriyaZombieOutbreakPhase.None;
        var phaseNumber = active ? component.PhaseIndex + 1 : component.PhaseDurations.Count;
        var phaseDuration = active && component.PhaseIndex < component.PhaseDurations.Count
            ? component.PhaseDurations[component.PhaseIndex]
            : TimeSpan.Zero;

        RaiseNetworkEvent(new MriyaZombieOutbreakHudEvent(
            component.Phase,
            phaseNumber,
            component.PhaseDurations.Count,
            component.PhaseEndsAt,
            phaseDuration,
            component.EvacuationTarget is { } evac ? EntityManager.GetNetEntity(evac) : null));
    }

    protected override void ActiveTick(EntityUid uid, MriyaZombieOutbreakRuleComponent component, GameRuleComponent gameRule, float frameTime)
    {
        base.ActiveTick(uid, component, gameRule, frameTime);

        var now = _timing.CurTime;

        if (component.Phase != MriyaZombieOutbreakPhase.None &&
            component.PhaseIndex < component.PhaseDurations.Count &&
            now >= component.PhaseEndsAt)
        {
            AdvancePhase(component, now);
        }

        if (component.Phase != MriyaZombieOutbreakPhase.None && now >= component.NextHudUpdate)
        {
            component.NextHudUpdate = now + HudUpdateInterval;
            BroadcastHud(component);
        }

        var anyAlive = false;
        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (query.MoveNext(out var actor, out _, out var mobState))
        {
            if (TerminatingOrDeleted(actor))
                continue;

            if (!_mobState.IsAlive(actor, mobState))
                continue;

            if (HasComp<MriyaZombieNPCComponent>(actor) || HasComp<ZombieComponent>(actor))
                continue;

            anyAlive = true;
            break;
        }

        if (anyAlive)
            component.HadLivingHumans = true;

        if (component.HadLivingHumans && !anyAlive)
        {
            component.SurvivorsWon = false;
            _roundEnd.EndRound();
            return;
        }

        if (_gameTicker.RoundDuration() >= component.Duration && component.HadLivingHumans)
        {
            component.SurvivorsWon = true;
            _roundEnd.EndRound();
        }
    }

    protected override void AppendRoundEndText(EntityUid uid, MriyaZombieOutbreakRuleComponent component, GameRuleComponent gameRule, ref RoundEndTextAppendEvent args)
    {
        base.AppendRoundEndText(uid, component, gameRule, ref args);

        args.AddLine(component.SurvivorsWon
            ? Loc.GetString("mriya-zombie-outbreak-survivors-win")
            : Loc.GetString("mriya-zombie-outbreak-zombies-win"));
    }
}
