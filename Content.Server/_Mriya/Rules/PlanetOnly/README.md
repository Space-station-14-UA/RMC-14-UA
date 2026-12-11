# Документалка... Документація

РМС за замовчуванням будує кожен раунд із двох мап:

1. **Корабель / станція-мапа**, яку завантажує з game map pool.
2. **Мапа планети**, яку завантажує, коли активний `CMDistressSignalRule`.


## `MriyaPlanetOnlyRule`

`MriyaPlanetOnlyRuleComponent` + `MriyaPlanetOnlyRuleSystem`
Дають перевикористовуваний режим.

- `LoadingMapsEvent` → `ev.Maps.Clear()` (`disableShipMap`, типово `true`): без корабля.
- `MapLoaderSystem.TryLoadMap`, `RMCPlanetComponent`, `TacticalMapComponent`, `InitializeMap`.
- Опційно `StationSystem.InitializeNewStation` на гріді планети (`createStation`, `stationPrototype`, `stationName`; типово `MriyaPlanetOnlyStation`).
- `PlanetMapUid`, `PlanetGrid`, `PlanetStation`. `Started` ідемпотентний; результати доступні на `RoundStartingEvent`.

`GameTicker.LoadMaps()` усе одно вимагає наявну `gameMap` у активному map pool. Всього лише не даємо їй завантажитися. **КАТЕГОРИЧНО НЕ МОЖНА ВИКОРИСТОВУВАТИ З СИГНАЛОМ**, інакше `CMDistressSignalRuleSystem` теж завантажить планету.

```yaml
- type: MriyaPlanetOnlyRule
  disableShipMap: true
  planetMap: /Maps/_Mriya/Planets/zombie_bosenmori_basho.yml
  createStation: true
  stationPrototype: MRZombieOutbreakStation
  stationName: Колонія Бошенморі Башо
```
Прототип станції `MriyaPlanetOnlyStation`: `Resources/Prototypes/_Mriya/Entities/Stations/planet_only.yml`.
