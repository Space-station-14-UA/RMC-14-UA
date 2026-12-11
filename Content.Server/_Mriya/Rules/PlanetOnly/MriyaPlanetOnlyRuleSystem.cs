using System.Linq;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.Station;
using Content.Server.Station.Systems;
using Content.Shared._RMC14.Rules;
using Content.Shared._RMC14.TacticalMap;
using Content.Shared.GameTicking.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server._Mriya.Rules.PlanetOnly;

public sealed class MriyaPlanetOnlyRuleSystem : GameRuleSystem<MriyaPlanetOnlyRuleComponent>
{
    [Dependency] private readonly MapLoaderSystem _mapLoader = default!;
    [Dependency] private readonly SharedMapSystem _mapSystem = default!;
    [Dependency] private readonly StationSystem _station = default!;
    [Dependency] private readonly RMCPlanetSystem _rmcPlanet = default!;

    private const string DefaultStationPrototype = "MriyaPlanetOnlyStation";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LoadingMapsEvent>(OnLoadingMaps);
    }

    private void OnLoadingMaps(LoadingMapsEvent ev)
    {
        var query = EntityQueryEnumerator<MriyaPlanetOnlyRuleComponent, GameRuleComponent>();
        while (query.MoveNext(out _, out var comp, out _))
        {
            if (!comp.DisableShipMap)
                continue;

            ev.Maps.Clear();
            return;
        }
    }

    protected override void Started(EntityUid uid, MriyaPlanetOnlyRuleComponent component, GameRuleComponent gameRule, GameRuleStartedEvent args)
    {
        base.Started(uid, component, gameRule, args);

        if (component.PlanetMapUid is not null)
            return;

        SpawnPlanetOnly((uid, component));
    }

    public bool SpawnPlanetOnly(Entity<MriyaPlanetOnlyRuleComponent> rule)
    {
        var comp = rule.Comp;

        if (!TryGetPlanetMapPath(comp, out var mapPath))
            return false;

        if (!_mapLoader.TryLoadMap(mapPath, out var mapNullable, out var grids) || grids.Count == 0)
        {
            Log.Error($"MriyaPlanetOnlyRule: failed to load planet map '{mapPath}'.");
            return false;
        }

        var map = mapNullable.Value;

        EnsureComp<RMCPlanetComponent>(map);
        EnsureComp<TacticalMapComponent>(map);

        _mapSystem.InitializeMap(map.Comp.MapId);

        comp.PlanetMapUid = map.Owner;

        var planetGrid = grids.First().Owner;
        comp.PlanetGrid = planetGrid;

        if (!comp.CreateStation)
            return true;

        var stationPrototype = comp.StationPrototype?.Id ?? DefaultStationPrototype;

        var station = _station.InitializeNewStation(
            new StationConfig
            {
                StationPrototype = stationPrototype,
                StationComponentOverrides = new ComponentRegistry(),
            },
            new[] { planetGrid },
            comp.StationName);

        comp.PlanetStation = station;
        return true;
    }

    private bool TryGetPlanetMapPath(MriyaPlanetOnlyRuleComponent comp, out ResPath mapPath)
    {
        mapPath = default;

        if (comp.PlanetMap is { } raw)
        {
            mapPath = raw;
            return true;
        }

        var planets = _rmcPlanet.GetAllPlanets();

        if (comp.Planet is { } planetId)
        {
            foreach (var planet in planets)
            {
                if (planet.Proto.ID == planetId.Id)
                {
                    mapPath = planet.Comp.Map;
                    return true;
                }
            }

            Log.Error($"MriyaPlanetOnlyRule: planet prototype '{planetId.Id}' not found.");
            return false;
        }

        var candidates = _rmcPlanet.GetCandidatesInRotation();
        if (candidates.Count == 0)
        {
            Log.Error("MriyaPlanetOnlyRule: no planet candidates in rotation.");
            return false;
        }

        mapPath = RobustRandom.Pick(candidates).Comp.Map;
        return true;
    }
}
