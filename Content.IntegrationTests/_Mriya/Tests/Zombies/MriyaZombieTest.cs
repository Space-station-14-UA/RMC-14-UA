using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._Mriya.Rules.Zombies;
using Content.Server._Mriya.Zombies;
using Content.Server.Body.Systems;
using Content.Server.Chat;
using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.Station.Components;
using Content.Shared.NPC.Systems;
using Content.Shared._RMC14.Light;
using Content.Shared._RMC14.Medical.Unrevivable;
using Content.Shared._Mriya.Zombies;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Climbing.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Doors.Components;
using Content.Shared.Electrocution;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NPC;
using Content.Shared.Prying.Components;
using Content.Shared.Power;
using Content.Shared.Roles;
using Content.Shared.Standing;
using Content.Shared.Traits.Assorted;
using Content.Shared.Storage.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;
using Robust.UnitTesting;
using TestMapData = Content.IntegrationTests.Pair.TestMapData;

namespace Content.IntegrationTests._Mriya.Tests.Zombies;

[TestFixture]
public sealed class MriyaZombieTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: MRZombieNoiseDummy
  name: noise dummy
  components: []
";

    private static int CountLimbs(BodySystem body, EntityUid uid)    {
        var count = 0;
        foreach (var _ in body.GetBodyChildrenOfType(uid, BodyPartType.Head))
        {
            count++;
        }

        foreach (var _ in body.GetBodyChildrenOfType(uid, BodyPartType.Arm))
        {
            count++;
        }

        foreach (var _ in body.GetBodyChildrenOfType(uid, BodyPartType.Leg))
        {
            count++;
        }

        return count;
    }

    private static int CountLegs(BodySystem body, EntityUid uid)
    {
        var count = 0;
        foreach (var _ in body.GetBodyChildrenOfType(uid, BodyPartType.Leg))
        {
            count++;
        }

        return count;
    }

    private static async Task LayFloor(
        Robust.UnitTesting.RobustIntegrationTest.IntegrationInstance server,
        IEntityManager entMan,
        TestMapData map)
    {
        await server.WaitAssertion(() =>
        {
            var mapSys = entMan.System<SharedMapSystem>();
            var tileId = map.Tile.Tile.TypeId;
            for (var x = -7; x <= 7; x++)
            {
                for (var y = -7; y <= 7; y++)
                {
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, x, y), new Tile(tileId));
                }
            }
        });

        // Let the pathfinding navmesh build.
        await server.WaitRunTicks(60);
    }

    [Test]
    public async Task ZombieWakesUpAndWanders()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        Vector2 start = default!;
        await server.WaitAssertion(() =>
        {
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 0, 0));
            // NPC must be awake right after spawn (woken on MapInit)
            // and must keep its mover (RMC strips InputMover from playerless mobs,
            // but feral zombies drop ActiveInputMover like Mriya AI mobs do).
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<ActiveNPCComponent>(zombie), Is.True);
                Assert.That(entMan.HasComponent<InputMoverComponent>(zombie), Is.True);
            });
            start = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
        });

        var trace = string.Empty;
        var maxDist = 0f;
        // Idle waits roll up to MaximumIdleTime (7s), so give it room and
        // stop early once it moves.
        for (var i = 0; i < 20 && maxDist <= 0.5f; i++)
        {
            await server.WaitRunTicks(30);
            await server.WaitAssertion(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                maxDist = Math.Max(maxDist, (pos - start).Length());
                if (i % 4 == 0)
                {
                    var zHtn = entMan.GetComponent<HTNComponent>(zombie);
                    trace += $"[t{i * 30}:d={(pos - start).Length():F2} op={zHtn.Plan?.CurrentOperator?.GetType().Name ?? "noplan"}]";
                }
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(maxDist, Is.GreaterThan(0.5f), trace);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieLosesLimbsFallsAndDies()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        var protos = server.ResolveDependency<IPrototypeManager>();
        var blunt = protos.Index<DamageTypePrototype>("Blunt");

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var body = entMan.System<BodySystem>();
            var damageable = entMan.System<DamageableSystem>();
            var mobState = entMan.System<MobStateSystem>();
            var standing = entMan.System<StandingStateSystem>();

            Assert.That(CountLimbs(body, zombie), Is.EqualTo(5));

            // Below the 50 damage threshold: nothing severs.
            damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 40), true);
            Assert.That(CountLimbs(body, zombie), Is.EqualTo(5));

            // Every 50 damage on a living zombie severs exactly one limb.
            // Once the head goes the zombie dies and the corpse is left alone.
            var calls = 0;
            for (var i = 0; i < 8 && !mobState.IsDead(zombie); i++)
            {
                var before = CountLimbs(body, zombie);
                damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 50), true);
                calls++;

                if (mobState.IsDead(zombie))
                    break;

                Assert.That(CountLimbs(body, zombie), Is.EqualTo(before - 1), $"Hit {calls} must sever exactly one limb");
                if (CountLegs(body, zombie) < 2)
                    Assert.That(standing.IsDown(zombie), Is.True, "Crippled zombie must fall");
            }

            var heads = new List<EntityUid>();
            foreach (var (id, _) in body.GetBodyChildrenOfType(zombie, BodyPartType.Head))
            {
                heads.Add(id);
            }

            Assert.Multiple(() =>
            {
                Assert.That(mobState.IsDead(zombie), Is.True, "Head loss must kill the zombie");
                Assert.That(heads, Is.Empty, "Head must be gone");
                Assert.That(CountLimbs(body, zombie), Is.EqualTo(5 - calls), "Corpse must keep the rest of its limbs");
                Assert.That(standing.IsDown(zombie), Is.True, "Dead zombie must be down");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieHeadLossDoesNotCascade()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var body = entMan.System<BodySystem>();
            var mobState = entMan.System<MobStateSystem>();
            var xformSys = entMan.System<SharedTransformSystem>();

            // Rip off the head directly: detaching the vital part fires nested
            // damage which used to strip every remaining limb as well.
            EntityUid? head = null;
            foreach (var (id, _) in body.GetBodyChildrenOfType(zombie, BodyPartType.Head))
            {
                head = id;
                break;
            }

            Assert.That(head, Is.Not.Null);
            xformSys.DetachEntity(head.Value, entMan.GetComponent<TransformComponent>(head.Value));

            var arms = 0;
            foreach (var _ in body.GetBodyChildrenOfType(zombie, BodyPartType.Arm))
            {
                arms++;
            }

            var legs = 0;
            foreach (var _ in body.GetBodyChildrenOfType(zombie, BodyPartType.Leg))
            {
                legs++;
            }

            Assert.Multiple(() =>
            {
                Assert.That(mobState.IsDead(zombie), Is.True, "Head loss must kill the zombie");
                Assert.That(arms, Is.EqualTo(2), "Headshot must not strip the arms");
                Assert.That(legs, Is.EqualTo(2), "Headshot must not strip the legs");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieBitesWhileProne()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new MapCoordinates(new Vector2(1, 0), map.MapId));
            var standing = entMan.System<StandingStateSystem>();
            var blocker = entMan.System<ActionBlockerSystem>();

            standing.Down(zombie, force: true);
            Assert.That(standing.IsDown(zombie), Is.True);
            Assert.That(blocker.CanAttack(zombie, dummy), Is.True, "Crawling zombie must be able to bite");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieSeveredPartsKeepSkinColor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        var protos = server.ResolveDependency<IPrototypeManager>();
        var blunt = protos.Index<DamageTypePrototype>("Blunt");

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var body = entMan.System<BodySystem>();
            var damageable = entMan.System<DamageableSystem>();
            var mobState = entMan.System<MobStateSystem>();
            var appearance = entMan.System<SharedAppearanceSystem>();
            var humanoid = entMan.GetComponent<HumanoidAppearanceComponent>(zombie);

            // Sanity: this zombie spawns whole (head, both arms, both legs).
            // Checked through its own body only: the server instance is
            // pooled, older tests may have left detached limbs on other maps.
            Assert.That(CountLimbs(body, zombie), Is.EqualTo(5));

            // Snapshot this zombie's own parts BEFORE damage: the server
            // instance is pooled and must not leak other tests' limbs in.
            var initialParts = new HashSet<EntityUid>();
            foreach (var (id, _) in body.GetBodyChildren(zombie))
            {
                initialParts.Add(id);
            }

            // Sever at least one limb through the real damage path.
            for (var i = 0; i < 8 && CountLimbs(body, zombie) == 5 && !mobState.IsDead(zombie); i++)
            {
                damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 50), true);
            }

            Assert.That(CountLimbs(body, zombie), Is.LessThan(5), "Something must have severed");

            // Every part detached from THIS zombie must carry the owner's skin
            // tone (client tints by it).
            var detached = 0;
            foreach (var part in initialParts)
            {
                var partComp = entMan.GetComponent<BodyPartComponent>(part);
                if (partComp.Body != null)
                    continue;

                detached++;
                var meta = entMan.GetComponent<MetaDataComponent>(part);
                Assert.That(
                    entMan.TryGetComponent<AppearanceComponent>(part, out var app)
                        && appearance.TryGetData<Color>(part, MriyaSeveredPartVisuals.SkinTint, out var tint, app)
                        && tint.Equals(humanoid.SkinColor),
                    Is.True,
                    $"Severed part {meta.EntityName} must carry the owner's skin tint");
            }

            Assert.That(detached, Is.GreaterThan(0));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieSpawnerWaves()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        int CountZombies()
        {
            var count = 0;
            var query = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent>();
            while (query.MoveNext(out _, out _))
            {
                count++;
            }

            return count;
        }

        EntityUid spawner = default!;
        await server.WaitAssertion(() =>
        {
            spawner = entMan.SpawnEntity("MRZombieSpawner", new EntityCoordinates(map.Grid, 0, 0));
            var comp = entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner);
            Assert.That(comp.Prototypes, Is.Not.Empty);
            Assert.That(comp.Schedule.Count, Is.EqualTo(12));
            // 11 minutes old: only the 10:01 wave is due.
            comp.BornAt = timing.CurTime - TimeSpan.FromMinutes(11);
        });

        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            Assert.That(CountZombies(), Is.EqualTo(3), "First pack fires at 10:01");
            Assert.That(entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner).FiredWaves, Is.EqualTo(1));
        });

        // Jump to 13 min old: the 12:00 wave fires too.
        await server.WaitAssertion(() =>
        {
            entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner).BornAt =
                timing.CurTime - TimeSpan.FromMinutes(13);
        });

        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            Assert.That(CountZombies(), Is.EqualTo(6));
        });

        // Jump past the whole timetable: everything fires, then silence.
        await server.WaitAssertion(() =>
        {
            entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner).BornAt =
                timing.CurTime - TimeSpan.FromMinutes(30);
        });

        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner).FiredWaves, Is.EqualTo(12));
            Assert.That(CountZombies(), Is.EqualTo(36), "12 packs of 3, then the spawner goes quiet");
        });

        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            Assert.That(CountZombies(), Is.EqualTo(36), "No spawns after the last wave");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieReachesPreyThroughStairRing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        EntityUid prey = default!;
        await server.WaitAssertion(() =>
        {
            // 3x3 hollow ring of stair platforms: no way around, must vault.
            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x == 0 && y == 0)
                        continue;

                    entMan.SpawnEntity("RMCPlatformStairRight", new EntityCoordinates(map.Grid, 2 + x, y));
                }
            }

            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            // Visible hostile prey on the other side: exercises vision aggro,
            // melee A* and vaulting end to end (no hearing involved).
            prey = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 6, 0));
            var factions = entMan.System<NpcFactionSystem>();
            factions.ClearFactions(prey, dirty: false);
            factions.AddFaction(prey, "UNMC");
        });

        await server.WaitRunTicks(30);

        var minDist = float.MaxValue;
        var trace = string.Empty;
        for (var i = 0; i < 10; i++)
        {
            await server.WaitRunTicks(40);
            await server.WaitAssertion(() =>
            {
                var zp = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                var pp = entMan.GetComponent<TransformComponent>(prey).Coordinates.Position;
                minDist = Math.Min(minDist, (pp - zp).Length());
                if (i % 3 == 0)
                {
                    var zHtn = entMan.GetComponent<HTNComponent>(zombie);
                    trace += $"[d={(pp - zp).Length():F1} op={zHtn.Plan?.CurrentOperator?.GetType().Name ?? "noplan"}]";
                }
            });
        }

        await server.WaitAssertion(() =>
        {
            // Melee engaged counts as reached: arrival tolerance sits around
            // body radii, not the exact tile.
            Assert.That(minDist, Is.LessThan(1.9f), $"Zombie must reach visible prey through the ring. {trace}");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieVaultsWallOnContact()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        await server.WaitAssertion(() =>
        {
            // Full-width wall of stairs: no way around, contact vault or smash.
            for (var y = -7; y <= 7; y++)
            {
                entMan.SpawnEntity("RMCPlatformStairRight", new EntityCoordinates(map.Grid, 2, y));
            }

            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 6, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        await server.WaitRunTicks(30);

        var maxX = float.MinValue;
        for (var i = 0; i < 10; i++)
        {
            await server.WaitRunTicks(40);
            await server.WaitAssertion(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                maxX = Math.Max(maxX, pos.X);
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(maxX, Is.GreaterThan(2.5f), "Zombie must cross the stair wall on contact");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieSmashesWallWhenStuck()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        EntityUid wall = default!;
        EntityUid dummy = default!;
        await server.WaitAssertion(() =>
        {
            // Prey sealed in a wall box: no way around. The zombie tracks
            // live prey (Target key) on the far side, so the stuck pursuit
            // must chew through instead of bumping forever.
            wall = entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, 0));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, 1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 6, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 6, 1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, 0));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, 1));
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 6, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        for (var i = 0; i < 15; i++)
        {
            await server.WaitRunTicks(30);
            await server.WaitAssertion(() =>
            {
                // Keep the live-prey lead pinned: only a chase chews walls.
                entMan.GetComponent<HTNComponent>(zombie).Blackboard.SetValue("Target", dummy);
            });
        }

        await server.WaitAssertion(() =>
        {
            var damage = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;
            Assert.That((float) damage, Is.GreaterThan(0f), "Stuck pursuit must bite the wall");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieOutbreakGearResolves()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var protos = server.ResolveDependency<IPrototypeManager>();
        var factory = server.ResolveDependency<IComponentFactory>();
        await server.WaitAssertion(() =>
        {
            var gears = new[]
            {
                "MRGearZombieRifleman",
                "MRGearZombieMedic",
                "MRGearZombieEngineer",
                "MRGearZombieChef",
                "MRGearZombieCourier",
            };

            var jobs = new[]
            {
                "MRZombieRifleman",
                "MRZombieMedic",
                "MRZombieEngineer",
                "MRZombieChef",
                "MRZombieCourier",
            };

            var markers = new[]
            {
                "MRZombieSpawnRifleman",
                "MRZombieSpawnMedic",
                "MRZombieSpawnEngineer",
                "MRZombieSpawnChef",
                "MRZombieSpawnCourier",
            };

            foreach (var gearId in gears)
            {
                Assert.That(protos.HasIndex<StartingGearPrototype>(gearId), Is.True, $"Missing loadout {gearId}");
                var gear = protos.Index<StartingGearPrototype>(gearId);
                foreach (var (_, item) in gear.Equipment)
                {
                    Assert.That(protos.HasIndex(item), Is.True, $"Missing item {item} in {gearId}");
                }

                foreach (var item in gear.Inhand)
                {
                    Assert.That(protos.HasIndex(item), Is.True, $"Missing inhand {item} in {gearId}");
                }

                foreach (var (_, items) in gear.Storage)
                {
                    foreach (var item in items)
                    {
                        Assert.That(protos.HasIndex(item), Is.True, $"Missing stored {item} in {gearId}");
                    }
                }
            }

            foreach (var jobId in jobs)
            {
                Assert.That(protos.HasIndex<JobPrototype>(jobId), Is.True, $"Missing job {jobId}");
            }

            foreach (var markerId in markers)
            {
                Assert.That(protos.HasIndex<EntityPrototype>(markerId), Is.True, $"Missing marker {markerId}");
            }

            var pouches = new[]
            {
                "MRPouchFuelTankZombieFilled",
                "MRPouchMagazineLargeM54CFilled",
                "MRPouchMagazineLargeNailgunFilled",
            };

            foreach (var pouchId in pouches)
            {
                Assert.That(protos.HasIndex<EntityPrototype>(pouchId), Is.True, $"Missing {pouchId}");
                var pouch = protos.Index<EntityPrototype>(pouchId);
                Assert.That(
                    pouch.TryGetComponent<StorageFillComponent>(out var fill, factory),
                    Is.True,
                    $"{pouchId} must be prefilled");
                foreach (var entry in fill.Contents)
                {
                    Assert.That(entry.PrototypeId != null && protos.HasIndex(entry.PrototypeId.Value), Is.True,
                        $"Missing fill {entry.PrototypeId} in {pouchId}");
                }
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public void ZombieBeaconClustering()
    {
        // Two pairs ~100m apart: two groups, closest centroid first.
        var points = new List<Vector2>
        {
            new(0, 0),
            new(5, 0),
            new(100, 100),
            new(105, 103),
        };

        var groups = MriyaZombieHearingSystem.ClusterBeacons(points, new Vector2(0, 0), 30f, 6);
        Assert.That(groups.Count, Is.EqualTo(2));
        Assert.That((groups[0] - new Vector2(2.5f, 0)).Length(), Is.LessThan(0.01f));
        Assert.That((groups[1] - new Vector2(102.5f, 101.5f)).Length(), Is.LessThan(0.01f));

        // Solos beyond radius stay separate, capped by maxGroups.
        var solos = new List<Vector2>();
        for (var i = 0; i < 10; i++)
        {
            solos.Add(new Vector2(i * 100f, 0));
        }

        Assert.That(MriyaZombieHearingSystem.ClusterBeacons(solos, Vector2.Zero, 30f, 6).Count, Is.EqualTo(6));
        Assert.That(MriyaZombieHearingSystem.ClusterBeacons(new List<Vector2>(), Vector2.Zero, 30f, 6), Is.Empty);
    }

    [Test]
    public async Task ZombieDriftNeedsPlayers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        await server.WaitAssertion(() =>
        {
            // No players on this map: nothing to migrate toward.
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 0, 0));
        });

        await server.WaitRunTicks(30);

        await server.WaitAssertion(() =>
        {
            var htn = entMan.GetComponent<HTNComponent>(zombie);
            Assert.That(
                htn.Blackboard.ContainsKey(MriyaZombieHearingSystem.DriftCoordsKey),
                Is.False,
                "No players, no drift target");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieOutbreakRuleStarts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Dirty = true,
            DummyTicker = false,
            InLobby = true,
        });
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        await pair.WaitCommand("forcepreset MRZombieOutbreak");
        await PoolManager.WaitUntil(server, () => server.System<GameTicker>().RunLevel != GameRunLevel.PreRoundLobby);

        await server.WaitAssertion(() =>
        {
            // Twenty-seven nests + day/night marker from the clone.
            var nests = 0;
            var nestsQuery = entMan.AllEntityQueryEnumerator<MriyaZombieSpawnerComponent>();
            while (nestsQuery.MoveNext(out _, out _))
            {
                nests++;
            }

            var cycles = 0;
            var cycleQuery = entMan.AllEntityQueryEnumerator<MriyaDayNightCycleComponent>();
            while (cycleQuery.MoveNext(out _, out _))
            {
                cycles++;
            }

            // Station with the five outbreak jobs.
            var stations = 0;
            var jobsQuery = entMan.AllEntityQueryEnumerator<StationJobsComponent>();
            while (jobsQuery.MoveNext(out _, out var jobs))
            {
                if (jobs.JobList.Count == 5)
                    stations++;
            }

            // Planet grid must be unpaused (ticks!).
            var ruleQuery = entMan.AllEntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
            var unpaused = false;
            while (ruleQuery.MoveNext(out _, out var rule))
            {
                if (rule.PlanetGrid != null
                    && entMan.TryGetComponent(rule.PlanetGrid.Value, out TransformComponent? gridXform)
                    && gridXform.MapUid != null
                    && entMan.TryGetComponent(gridXform.MapUid.Value, out MapComponent? mapComp))
                {
                    unpaused = !mapComp.MapPaused;
                }
            }

            // Shutters: the clone only keeps destructible zombie shutters
            // (zombies bump doors now; invulnerable legacy shutters are gone).
            // Scoped to the planet grid: the test rig may hold other maps.
            EntityUid? planetGrid = null;
            var ruleGridQuery = entMan.AllEntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
            while (ruleGridQuery.MoveNext(out _, out var ruleComp))
            {
                planetGrid = ruleComp.PlanetGrid;
            }

            var zombieShutters = 0;
            var legacyShutters = 0;
            var metaQuery = entMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (metaQuery.MoveNext(out _, out var meta, out var mxform))
            {
                if (mxform.GridUid != planetGrid)
                    continue;

                switch (meta.EntityPrototype?.ID)
                {
                    case "MRShutterHybrisaZombie":
                    case "MRShutterHybrisaWindowZombie":
                    case "RMCShutterAlmayer":
                        zombieShutters++;
                        break;
                    case "RMCShutterHybrisa":
                    case "RMCShutterHybrisaWindow":
                        legacyShutters++;
                        break;
                }
            }

            Assert.Multiple(() =>
            {
                Assert.That(nests, Is.EqualTo(27), "Clone must bring twenty-seven nests");
                Assert.That(cycles, Is.EqualTo(1), "Clone must bring the day/night marker");
                Assert.That(stations, Is.EqualTo(1), "Rule must create one station with five jobs");
                Assert.That(unpaused, Is.True, "Planet map must be unpaused after round start");
                Assert.That(zombieShutters, Is.EqualTo(4), "Only destructible zombie shutters may remain");
                Assert.That(legacyShutters, Is.EqualTo(0), "Invulnerable shutters must be gone");
            });

            // Rounds start at day: the marker snaps the planet grid ambient
            // to the day color on load.
            if (planetGrid != null
                && entMan.TryGetComponent(planetGrid.Value, out RMCAmbientLightComponent? ambient))
            {
                Assert.That(ambient.Colors[^1], Is.EqualTo(Color.FromHex("#FFE3B3")), "Round must start at day");
            }
            else
            {
                Assert.Fail("Planet grid must carry the day-snapped ambient light");
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieSmashesWallOnDriftIntent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        EntityUid wall = default!;
        await server.WaitAssertion(() =>
        {
            wall = entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 2, 0));
            for (var y = -7; y <= 7; y++)
            {
                if (y == 0)
                    continue;

                entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 2, y));
            }

            // No noise at all: only a migration drift key (cold trail re-armed
            // after being trapped). With no live prey the zombie must NOT
            // chew: the cold trail is dropped and the wall stays intact.
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            var htn = entMan.GetComponent<HTNComponent>(zombie);
            htn.Blackboard.SetValue(
                MriyaZombieHearingSystem.DriftCoordsKey,
                new EntityCoordinates(map.Grid, 6, 0));
        });

        for (var i = 0; i < 20; i++)
        {
            await server.WaitRunTicks(30);
        }

        await server.WaitAssertion(() =>
        {
            var damage = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;
            var htn = entMan.GetComponent<HTNComponent>(zombie);
            Assert.Multiple(() =>
            {
                Assert.That((float) damage, Is.EqualTo(0f), "Drifting zombie without prey must not bite the wall");
                Assert.That(
                    htn.Blackboard.ContainsKey(MriyaZombieHearingSystem.DriftCoordsKey),
                    Is.False,
                    "Cold drift trail must be dropped when stuck");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieDeathsTriggerEarlyWaveAndRot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var blunt = server.ResolveDependency<IPrototypeManager>().Index<DamageTypePrototype>("Blunt");

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid spawner = default!;
        await server.WaitAssertion(() =>
        {
            spawner = entMan.SpawnEntity("MRZombieSpawner", new EntityCoordinates(map.Grid, 0, 0));
            var spawnerComp = entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner);
            spawnerComp.BornAt = timing.CurTime - TimeSpan.FromMinutes(11);
            // Short bonus delay for a fast test: same mechanics, no 15s wait.
            spawnerComp.BonusDelay = TimeSpan.FromSeconds(1);
        });

        await server.WaitRunTicks(10);

        var waveOne = new List<EntityUid>();
        await server.WaitAssertion(() =>
        {
            var query = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent>();
            while (query.MoveNext(out var uid, out _))
            {
                waveOne.Add(uid);
            }

            Assert.That(waveOne, Has.Count.EqualTo(3), "First pack must fire at 10:01");
        });

        // Kill the whole first pack with real damage so limbs sever through
        // the system path: every third nest death must QUEUE a bonus pack
        // (lands after BonusDelay) without touching the schedule.
        await server.WaitAssertion(() =>
        {
            var damageable = entMan.System<DamageableSystem>();
            var mobState = entMan.System<MobStateSystem>();
            foreach (var zombie in waveOne)
            {
                for (var i = 0; i < 8 && !mobState.IsDead(zombie); i++)
                {
                    damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 50), true);
                }

                Assert.That(mobState.IsDead(zombie), Is.True, "Pack zombie must die from damage");
            }
        });

        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            var spawnerComp = entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner);
            Assert.Multiple(() =>
            {
                Assert.That(spawnerComp.FiredWaves, Is.EqualTo(1), "Bonus pack must not consume the schedule");
                Assert.That(CountZombies(), Is.EqualTo(3), "Bonus must wait out its delay, not fire instantly");
            });
        });

        // BonusDelay (1s here, 15s live) passes: the queued pack lands.
        await server.WaitRunTicks(120);

        int CountZombies()
        {
            var count = 0;
            var query = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent>();
            while (query.MoveNext(out _, out _))
            {
                count++;
            }

            return count;
        }

        await server.WaitAssertion(() =>
        {
            var spawnerComp = entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner);
            Assert.Multiple(() =>
            {
                Assert.That(spawnerComp.FiredWaves, Is.EqualTo(1), "Bonus pack must not consume the schedule");
                Assert.That(CountZombies(), Is.EqualTo(6));
            });

            // Corpses rot away in 5 minutes.
            var rotQuery = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent, MobStateComponent>();
            var rotters = 0;
            while (rotQuery.MoveNext(out var uid, out _, out var mobState))
            {
                if (mobState.CurrentState != MobState.Dead)
                    continue;

                rotters++;
                Assert.That(entMan.TryGetComponent<TimedDespawnComponent>(uid, out var despawn), Is.True);
                Assert.That(despawn.Lifetime, Is.EqualTo(300f).Within(5f));
            }

            Assert.That(rotters, Is.EqualTo(3), "All three kills must rot");

            // Severed limbs rot away in 2 minutes.
            var limbQuery = entMan.AllEntityQueryEnumerator<BodyPartComponent>();
            var rottedLimbs = 0;
            while (limbQuery.MoveNext(out var uid, out _))
            {
                if (!entMan.TryGetComponent<TimedDespawnComponent>(uid, out var despawn))
                    continue;

                rottedLimbs++;
                Assert.That(despawn.Lifetime, Is.EqualTo(120f).Within(5f));
            }

            Assert.That(rottedLimbs, Is.GreaterThanOrEqualTo(3), "Severed parts (at least the heads) must rot");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieFireDeathCountsForBonus()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var heat = server.ResolveDependency<IPrototypeManager>().Index<DamageTypePrototype>("Heat");

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid spawner = default!;
        await server.WaitAssertion(() =>
        {
            spawner = entMan.SpawnEntity("MRZombieSpawner", new EntityCoordinates(map.Grid, 0, 0));
            var spawnerComp = entMan.GetComponent<MriyaZombieSpawnerComponent>(spawner);
            spawnerComp.BornAt = timing.CurTime - TimeSpan.FromMinutes(11);
            spawnerComp.BonusDelay = TimeSpan.FromSeconds(1);
        });

        await server.WaitRunTicks(10);

        // Burn the whole first pack with heat damage (what flames apply):
        // thermal kills must count toward the bonus exactly like bullets.
        await server.WaitAssertion(() =>
        {
            var damageable = entMan.System<DamageableSystem>();
            var mobState = entMan.System<MobStateSystem>();
            var query = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent>();
            var burned = 0;
            while (query.MoveNext(out var zombie, out _))
            {
                for (var i = 0; i < 30 && !mobState.IsDead(zombie); i++)
                {
                    damageable.TryChangeDamage(zombie, new DamageSpecifier(heat, 50), true);
                }

                Assert.That(mobState.IsDead(zombie), Is.True, "Pack zombie must die from heat");
                burned++;
            }

            Assert.That(burned, Is.EqualTo(3), "First pack must fire at 10:01");
        });

        await server.WaitRunTicks(120);

        await server.WaitAssertion(() =>
        {
            var count = 0;
            var query = entMan.AllEntityQueryEnumerator<MriyaZombieNPCComponent, MobStateComponent>();
            while (query.MoveNext(out _, out _, out var mobState))
            {
                if (mobState.CurrentState == MobState.Dead)
                    continue;

                count++;
            }

            Assert.That(count, Is.EqualTo(3), "Burned pack must earn its delayed bonus pack");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieHearsNoise()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new MapCoordinates(new Vector2(3, 0), map.MapId));

            var hearing = entMan.System<MriyaZombieHearingSystem>();
            hearing.EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);

            var htn = entMan.GetComponent<HTNComponent>(zombie);
            Assert.That(
                htn.Blackboard.TryGetValue<EntityCoordinates>("MriyaInvestigateCoords", out var coords, entMan),
                Is.True,
                "Heard noise must set HTN investigate coordinates");
            Assert.That(coords.EntityId, Is.EqualTo(dummy));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieCannotBeRevivedShockedOrDisarmedBySound()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));

            Assert.Multiple(() =>
            {
                // No revival, ever.
                Assert.That(entMan.HasComponent<UnrevivableComponent>(zombie), Is.True);
                Assert.That(entMan.HasComponent<RMCRevivableComponent>(zombie), Is.False);
                // Electrified doors can't stop it.
                Assert.That(entMan.HasComponent<InsulatedComponent>(zombie), Is.True);
                // Vanilla zombie voices.
                Assert.That(entMan.HasComponent<AutoEmoteComponent>(zombie), Is.True);
                Assert.That(entMan.HasComponent<EmoteOnDamageComponent>(zombie), Is.True);
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieOpensDoorsWithAccess()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var htn = entMan.GetComponent<HTNComponent>(zombie);

            // Doors: click openers with a full access ring; climb kept.
            // No prying, no smashing: bump-open doors open on contact, and
            // only the live-prey fallback ever chews (walls, dead hatches).
            Assert.Multiple(() =>
            {
                Assert.That(
                    htn.Blackboard.TryGetValue<bool>(NPCBlackboard.NavInteract, out var interact, entMan) && interact,
                    Is.True, "Zombie must open doors instead of chewing them");
                Assert.That(
                    !htn.Blackboard.TryGetValue<bool>(NPCBlackboard.NavPry, out var pry, entMan) || !pry,
                    Is.True, "Zombie must bump doors, not pry them");
                Assert.That(
                    !htn.Blackboard.TryGetValue<bool>(NPCBlackboard.NavSmash, out var smashFlag, entMan) || !smashFlag,
                    Is.True, "Only the live-prey fallback chews, not steering");
                Assert.That(
                    htn.Blackboard.TryGetValue<bool>(NPCBlackboard.NavClimb, out var climb, entMan) && climb,
                    Is.True);
                Assert.That(entMan.HasComponent<MriyaZombieDoorAccessComponent>(zombie), Is.True, "Full door access");
                Assert.That(entMan.HasComponent<PryingComponent>(zombie), Is.False, "No pry bars");
            });

            var tags = entMan.System<AccessReaderSystem>().FindAccessTags(zombie);
            Assert.That(tags.Count, Is.GreaterThan(50), "Zombie access must cover the colony registry");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieBumpsOpenAccessDoorInsteadOfBiting()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        EntityUid door = default!;
        await server.WaitAssertion(() =>
        {
            // Corridor with a locked colony airlock as the only way through:
            // the zombie must bump it open, never chew it.
            for (var x = -5; x <= 8; x++)
            {
                entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, x, -2));
                entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, x, 2));
            }

            for (var y = -1; y <= 1; y++)
            {
                if (y == 0)
                    continue;

                entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 2, y));
            }

            for (var y = -2; y <= 2; y++)
            {
                entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 8, y));
            }

            door = entMan.SpawnEntity("CMAirlockSecureLockedColony", new EntityCoordinates(map.Grid, 2, 0));
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            Assert.That(
                entMan.System<AccessReaderSystem>().IsAllowed(zombie, door),
                Is.True,
                "Zombie access must unlock the colony airlock");

            // Test grid has no power: mirror the live colony feed.
            var power = new PowerChangedEvent(true, 0);
            entMan.EventBus.RaiseLocalEvent(door, ref power);

            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 6, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        var everOpened = false;
        var crossed = false;
        for (var i = 0; i < 15 && !crossed; i++)
        {
            await server.WaitRunTicks(30);
            await server.WaitAssertion(() =>
            {
                var state = entMan.GetComponent<DoorComponent>(door).State;
                if (state is DoorState.Opening or DoorState.Open)
                    everOpened = true;

                var pos = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                if (pos.X > 3.5f)
                    crossed = true;
            });
        }

        await server.WaitAssertion(() =>
        {
            var damage = entMan.GetComponent<DamageableComponent>(door).TotalDamage;
            Assert.Multiple(() =>
            {
                Assert.That(everOpened, Is.True, "Zombie must bump the locked airlock open");
                Assert.That(crossed, Is.True, "Zombie must walk through the opened airlock");
                Assert.That((float) damage, Is.EqualTo(0f), "Zombie must not bite the airlock");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieFallsWithOneLeg()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        var protos = server.ResolveDependency<IPrototypeManager>();
        var blunt = protos.Index<DamageTypePrototype>("Blunt");

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new MapCoordinates(Vector2.Zero, map.MapId));
            var body = entMan.System<BodySystem>();
            var damageable = entMan.System<DamageableSystem>();
            var standing = entMan.System<StandingStateSystem>();
            var xformSys = entMan.System<SharedTransformSystem>();

            // Rip off exactly one leg, bypassing the random sever pool.
            EntityUid? leg = null;
            foreach (var (id, _) in body.GetBodyChildrenOfType(zombie, BodyPartType.Leg))
            {
                leg = id;
                break;
            }

            Assert.That(leg, Is.Not.Null);
            xformSys.DetachEntity(leg.Value, entMan.GetComponent<TransformComponent>(leg.Value));

            // Any further damage enforces the leg rule: fewer than 2 legs = down.
            damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 5), true);
            Assert.That(standing.IsDown(zombie), Is.True, "One-legged zombie must fall");

            // And it must not get back up.
            standing.Stand(zombie);
            Assert.That(standing.IsDown(zombie), Is.True, "One-legged zombie must stay down");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieBitesThroughBarrierOnFreshNoise()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        EntityUid wall = default!;
        await server.WaitAssertion(() =>
        {
            // Prey sealed in a wall box, heard but never seen: no Target key,
            // only a fresh investigate lead. The zombie must still chew
            // through instead of sitting outside.
            wall = entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, 0));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 5, 1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 6, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 6, 1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, -1));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, 0));
            entMan.SpawnEntity("CMWallMetal", new EntityCoordinates(map.Grid, 7, 1));
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -2, 0));
            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 6, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        for (var i = 0; i < 15; i++)
        {
            await server.WaitRunTicks(30);
        }

        await server.WaitAssertion(() =>
        {
            var damage = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;
            var htn = entMan.GetComponent<HTNComponent>(zombie);
            Assert.Multiple(() =>
            {
                Assert.That((float) damage, Is.GreaterThan(0f), "Stuck zombie on a fresh lead must bite the wall");
                Assert.That(htn.Blackboard.ContainsKey("Target"), Is.False, "Prey must stay unseen (no Target)");
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieBitesDoesNotLoot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 0, 0));
            entMan.SpawnEntity("KitchenKnife", new EntityCoordinates(map.Grid, 1, 0));

            // Zombie HTN must be the custom compound without the weapon pickup branch.
            var htn = entMan.GetComponent<HTNComponent>(zombie);
            Assert.That(htn.RootTask.Task, Is.EqualTo("MRZombieHostileCompound"));

            // Bite-only unarmed attack: piercing, no blunt punch.
            var melee = entMan.GetComponent<MeleeWeaponComponent>(zombie);
            Assert.Multiple(() =>
            {
                Assert.That(melee.Damage.GetTotal(), Is.GreaterThan(FixedPoint2.Zero));
                Assert.That(melee.Damage.DamageDict.ContainsKey("Blunt"), Is.False, "Zombie must bite, not punch");
            });
        });

        await server.WaitRunTicks(150);

        await server.WaitAssertion(() =>
        {
            var zombie = entMan.AllEntities<MriyaZombieNPCComponent>().First().Owner;
            var hands = entMan.System<SharedHandsSystem>();
            var held = new List<EntityUid>(hands.EnumerateHeld(zombie));
            Assert.That(held, Is.Empty, "Zombie must not pick up weapons");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombiePursuesNoiseStanding()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);

        EntityUid zombie = default!;
        await server.WaitAssertion(() =>
        {
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 0, 0));
            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 5, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        var start = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
        var maxDist = 0f;
        var trace = string.Empty;
        for (var i = 0; i < 60; i++)
        {
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                maxDist = Math.Max(maxDist, (pos - start).Length());
                var zHtn = entMan.GetComponent<HTNComponent>(zombie);
                var op = zHtn.Plan?.CurrentOperator?.GetType().Name ?? "noplan";
                var steerText = entMan.TryGetComponent<NPCSteeringComponent>(zombie, out var steer)
                    ? steer.Status.ToString()
                    : "none";
                var job = zHtn.PlanningJob != null ? "job" : "-";
                trace += $"[{i}:d={(pos - start).Length():F2} op={op} steer={steerText}{job}]";
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(maxDist, Is.GreaterThan(0.5f), trace);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ZombieCrawlsToPrey()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        var map = await pair.CreateTestMap();
        await LayFloor(server, entMan, map);
        var protos = server.ResolveDependency<IPrototypeManager>();
        var blunt = protos.Index<DamageTypePrototype>("Blunt");

        EntityUid zombie = default!;
        EntityUid control = default!;
        await server.WaitAssertion(() =>
        {
            zombie = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, 0, 0));
            control = entMan.SpawnEntity("MRZombieFeral", new EntityCoordinates(map.Grid, -5, -5));
            var body = entMan.System<BodySystem>();
            var damageable = entMan.System<DamageableSystem>();
            var standing = entMan.System<StandingStateSystem>();
            var xformSys = entMan.System<SharedTransformSystem>();

            // Rip off both legs, then any damage engages crawl mode.
            foreach (var (id, _) in body.GetBodyChildrenOfType(zombie, BodyPartType.Leg))
            {
                xformSys.DetachEntity(id, entMan.GetComponent<TransformComponent>(id));
            }

            damageable.TryChangeDamage(zombie, new DamageSpecifier(blunt, 5), true);
            Assert.That(standing.IsDown(zombie), Is.True);

            var dummy = entMan.SpawnEntity("MRZombieNoiseDummy", new EntityCoordinates(map.Grid, 5, 0));
            entMan.System<MriyaZombieHearingSystem>().EmitNoise(dummy, MriyaZombieNoisePriority.CloseSteps);
        });

        var start = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
        var maxDist = 0f;
        var trace = string.Empty;
        for (var i = 0; i < 10; i++)
        {
            await server.WaitRunTicks(30);
            await server.WaitAssertion(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(zombie).Coordinates.Position;
                maxDist = Math.Max(maxDist, (pos - start).Length());
                var zHtn = entMan.GetComponent<HTNComponent>(zombie);
                var op = zHtn.Plan?.CurrentOperator?.GetType().Name ?? "noplan";
                var planning = zHtn.PlanningJob != null ? zHtn.PlanningJob.Status.ToString() : "none";
                var mover = entMan.GetComponent<InputMoverComponent>(zombie);
                var speed = entMan.GetComponent<MovementSpeedModifierComponent>(zombie);
                var steerText = entMan.TryGetComponent<NPCSteeringComponent>(zombie, out var steer)
                    ? steer.Status.ToString()
                    : "none";
                var hasTarget = zHtn.Blackboard.TryGetValue<EntityUid>("Target", out _, entMan);
                var active = entMan.HasComponent<ActiveNPCComponent>(zombie);
                var cHtn = entMan.GetComponent<HTNComponent>(control);
                var cOp = cHtn.Plan?.CurrentOperator?.GetType().Name ?? "noplan";
                trace += $"[t{i * 30}:d={(pos - start).Length():F2} op={op} tgt={hasTarget} steer={steerText} in={mover.CurTickSprintMovement} canMove={mover.CanMove} walk={speed.CurrentWalkSpeed:F2} active={active} en={zHtn.Enabled} job={planning} acc={zHtn.PlanAccumulator:F2} ctrl={cOp}]";
            });
        }

        await server.WaitAssertion(() =>
        {
            var standing = entMan.System<StandingStateSystem>();
            Assert.Multiple(() =>
            {
                Assert.That(maxDist, Is.GreaterThan(0.5f), trace);
                Assert.That(standing.IsDown(zombie), Is.True, "Crawling zombie stays prone");
            });
        });

        await pair.CleanReturnAsync();
    }
}
