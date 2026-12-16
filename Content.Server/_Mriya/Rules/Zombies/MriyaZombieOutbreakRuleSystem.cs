using System.Linq;
using System.Numerics;
using Content.Server._Mriya.Zombies;
using Content.Server._RMC14.GameStates;
using Content.Server._Mriya.Rules.PlanetOnly;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Events;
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
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly RoundEndSystem _roundEnd = default!;
    [Dependency] private readonly StationJobsSystem _stationJobs = default!;
    [Dependency] private readonly MriyaDayNightCycleSystem _dayNight = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly RMCPvsSystem _rmcPvs = default!;

    private static readonly TimeSpan HudUpdateInterval = TimeSpan.FromSeconds(1);

    private float _humansCheckAcc;
    private bool _humansCheckPending = true;

    private const string ToriiPrototypeId = "RMCTorii";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStarting);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);
        SubscribeLocalEvent<ActorComponent, MobStateChangedEvent>(OnActorMobStateChanged);
    }

    private void OnActorMobStateChanged(Entity<ActorComponent> ent, ref MobStateChangedEvent args)
    {
        if (HasComp<MriyaZombieNPCComponent>(ent) || HasComp<ZombieComponent>(ent))
            return;

        _humansCheckPending = true;
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent ev)
    {
        _humansCheckAcc = 0f;
        _humansCheckPending = true;

        var query = EntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
        while (query.MoveNext(out _, out var component))
        {
            if (component.EvacuationTarget is { } old)
                _rmcPvs.RemoveGlobalOverride(old);

            component.Phase = MriyaZombieOutbreakPhase.None;
            component.PhaseIndex = 0;
            component.PhaseEndsAt = TimeSpan.Zero;
            component.NextHudUpdate = TimeSpan.Zero;
            component.HadLivingHumans = false;
            component.SurvivorsWon = false;
            component.EvacuationTarget = null;
            component.PlanetGrid = null;
            component.Station = null;
            BroadcastHud(component);
        }
    }

    private void OnRoundStarting(RoundStartingEvent ev)
    {
        if (_gameTicker.CurrentPreset?.Rules.Contains("MRZombieOutbreak") != true)
            return;

        var query = EntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
        while (query.MoveNext(out var uid, out var component))
        {
            SetupOutbreak(uid, component);
            return;
        }
    }

    private void SetupOutbreak(EntityUid uid, MriyaZombieOutbreakRuleComponent component)
    {
        if (!TryComp(uid, out MriyaPlanetOnlyRuleComponent? planetOnly) ||
            planetOnly.PlanetGrid is not { } planetGrid ||
            planetOnly.PlanetStation is not { } station)
        {
            Log.Error("При завантаженні мапи спалаху відбулася помилка. Завершення раунду.");
            _roundEnd.EndRound();
            return;
        }

        component.PlanetGrid = planetGrid;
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
            var finishedEvacuation = component.Phase == MriyaZombieOutbreakPhase.Evacuation;

            component.Phase = MriyaZombieOutbreakPhase.None;
            component.PhaseEndsAt = TimeSpan.Zero;
            if (component.EvacuationTarget is { } old)
                _rmcPvs.RemoveGlobalOverride(old);
            component.EvacuationTarget = null;
            BroadcastHud(component);

            if (finishedEvacuation)
            {
                component.SurvivorsWon = true;
                _roundEnd.EndRound();
            }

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
        if (_gameTicker.CurrentPreset?.Rules.Contains("MRZombieOutbreak") != true)
            return false;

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

        if (_gameTicker.CurrentPreset?.Rules.Contains("MRZombieOutbreak") != true)
            return;

        var now = _timing.CurTime;

        if (component.Phase != MriyaZombieOutbreakPhase.None &&
            component.PhaseIndex < component.PhaseDurations.Count &&
            now >= component.PhaseEndsAt)
        {
            AdvancePhase(component, now);
            if (component.Phase == MriyaZombieOutbreakPhase.None)
                return;
        }

        if (component.Phase != MriyaZombieOutbreakPhase.None && now >= component.NextHudUpdate)
        {
            component.NextHudUpdate = now + HudUpdateInterval;
            BroadcastHud(component);
        }

        // Only re-check when a player's mob state changes, and at most once a second.
        _humansCheckAcc += frameTime;
        if (_humansCheckPending && _humansCheckAcc >= 1f)
        {
            _humansCheckAcc = 0f;
            _humansCheckPending = false;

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
            else if (component.HadLivingHumans)
            {
                component.SurvivorsWon = false;
                _roundEnd.EndRound();
                return;
            }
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
