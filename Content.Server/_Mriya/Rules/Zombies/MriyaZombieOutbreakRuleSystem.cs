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
using Content.Shared._RMC14.Weather;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Zombies;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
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
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly StationJobsSystem _stationJobs = default!;
    [Dependency] private readonly MriyaDayNightCycleSystem _dayNight = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly RMCPvsSystem _rmcPvs = default!;
    [Dependency] private readonly RMCWeatherSystem _weather = default!;

    private static readonly TimeSpan HudUpdateInterval = TimeSpan.FromSeconds(1);

    private float _humansCheckAcc;

    private const string ToriiPrototypeId = "RMCTorii";
    private const string AssaultWeatherEventKey = "0";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStarting);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);
        SubscribeLocalEvent<ActorComponent, MobStateChangedEvent>(OnActorMobStateChanged);
        SubscribeLocalEvent<RoundEndAwardsEvent>(OnRoundEndAwards);
    }

    private void OnActorMobStateChanged(Entity<ActorComponent> ent, ref MobStateChangedEvent args)
    {
        if (HasComp<MriyaZombieNPCComponent>(ent) || HasComp<ZombieComponent>(ent))
            return;

        _humansCheckAcc = 1f;
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent ev)
    {
        _humansCheckAcc = 0f;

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

        _humansCheckAcc = 0f;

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
            var evacuationTarget = component.EvacuationTarget;

            component.Phase = MriyaZombieOutbreakPhase.None;
            component.PhaseEndsAt = TimeSpan.Zero;
            if (evacuationTarget is { } old)
                _rmcPvs.RemoveGlobalOverride(old);
            component.EvacuationTarget = null;
            BroadcastHud(component);

            if (finishedEvacuation)
            {
                component.SurvivorsWon = true;
                _roundEnd.EndRound();

                if (_gameTicker.RunLevel == GameRunLevel.PostRound)
                    RemoveEvacuatedPlayers(evacuationTarget, component.EvacNearRadius);
            }

            return;
        }

        component.Phase = (MriyaZombieOutbreakPhase) (index + 1);
        component.PhaseEndsAt = now + component.PhaseDurations[index];

        if (component.Phase == MriyaZombieOutbreakPhase.Assault)
            StartAssaultWeather(component);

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

    private void StartAssaultWeather(MriyaZombieOutbreakRuleComponent component)
    {
        if (component.PlanetGrid is not { } planetGrid)
            return;

        var mapId = _transform.GetMapId(planetGrid);
        if (!_weather.TryStartWeatherEvent(mapId, AssaultWeatherEventKey, skipWarning: true, adminForced: false, out var message))
            Log.Warning($"Failed to start assault weather on Bosenmori: {message}");
    }

    private void RemoveEvacuatedPlayers(EntityUid? evacuationTarget, float radius)
    {
        if (evacuationTarget is not { } target ||
            TerminatingOrDeleted(target) ||
            !TryComp(target, out TransformComponent? targetXform) ||
            targetXform.MapID == MapId.Nullspace)
        {
            return;
        }

        var targetPosition = targetXform.WorldPosition;
        var targetMap = targetXform.MapID;
        var radiusSquared = radius * radius;
        var players = EntityQueryEnumerator<ActorComponent, MobStateComponent, TransformComponent>();
        while (players.MoveNext(out var player, out _, out _, out var xform))
        {
            if (TerminatingOrDeleted(player) ||
                xform.MapID != targetMap ||
                Vector2.DistanceSquared(xform.WorldPosition, targetPosition) > radiusSquared)
            {
                continue;
            }

            QueueDel(player);
        }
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

        _humansCheckAcc += frameTime;
        if (_humansCheckAcc >= 1f)
        {
            _humansCheckAcc = 0f;

            if (HasLivingHumans())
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

    private bool HasLivingHumans()
    {
        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (query.MoveNext(out var actor, out _, out var mobState))
        {
            if (TerminatingOrDeleted(actor) ||
                !_mobState.IsAlive(actor, mobState) ||
                HasComp<MriyaZombieNPCComponent>(actor) ||
                HasComp<ZombieComponent>(actor))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private void OnRoundEndAwards(RoundEndAwardsEvent ev)
    {
        if (_gameTicker.CurrentPreset?.Rules.Contains("MRZombieOutbreak") != true)
            return;

        var rules = EntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
        if (!rules.MoveNext(out _, out var component))
            return;

        var soundPath = component.SurvivorsWon
            ? "/Audio/_Mriya/Announcements/RoundEnd/colony_win.ogg"
            : "/Audio/_Mriya/Announcements/RoundEnd/colony_fall.ogg";
        ev.SoundOverride = _audio.ResolveSound(new SoundPathSpecifier(soundPath));
    }

    protected override void AppendRoundEndText(EntityUid uid, MriyaZombieOutbreakRuleComponent component, GameRuleComponent gameRule, ref RoundEndTextAppendEvent args)
    {
        base.AppendRoundEndText(uid, component, gameRule, ref args);

        component.SurvivorsWon = HasLivingHumans();
        args.AddLine(component.SurvivorsWon
            ? Loc.GetString("mriya-zombie-outbreak-survivors-win")
            : Loc.GetString("mriya-zombie-outbreak-zombies-win"));
    }
}
