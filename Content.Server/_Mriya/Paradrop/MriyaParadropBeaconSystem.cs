using Content.Server._CMU14.Announce;
using Content.Server._RMC14.ParaDrop;
using Content.Server.Humanoid.Components;
using Content.Server.Humanoid.Systems;
using Content.Server.Mind;
using Content.Server.Roles;
using Content.Shared._CMU14.Announce;
using Content.Shared._Mriya.Paradrop;
using Content.Shared._RMC14.Folded;
using Content.Server.Ghost.Roles;
using Content.Server.Ghost.Roles.Components;
using Content.Shared.Examine;
using Content.Shared.Foldable;
using Content.Shared.GameTicking;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Popups;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Robust.Server.GameObjects;

namespace Content.Server._Mriya.Paradrop;

public sealed class MriyaParadropBeaconSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IComponentFactory _componentFactory = default!;
    [Dependency] private readonly RandomHumanoidSystem _randomHumanoid = default!;
    [Dependency] private readonly GhostRoleSystem _ghostRoles = default!;
    [Dependency] private readonly GeneralAnnounceSystem _announce = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly FoldableSystem _foldable = default!;
    [Dependency] private readonly RMCFoldableSystem _rmcFoldable = default!;
    [Dependency] private readonly ParaDropSystem _paraDrop = default!;
    [Dependency] private readonly MindSystem _mind = default!;
    [Dependency] private readonly RoleSystem _role = default!;

    private static readonly EntProtoId OfferProtoId = "MMCParadropOffer";

    private static readonly string KmpOnAnnouncement =
        "На зв'язку черговий капітан Стельмах - КМПОН, патрульний корабель Атлант. Ваш сигнал лиха прийнято, висилаємо штатну десантну групу морпіхів. Орієнтовний час прибуття: 10 хвилин. І не надто там годуйте мерців.";

    private static readonly string ItcAnnouncement =
        "На зв'язку командир загону \"Бета\", спецпідрозділ планетарних операцій ІТС. Ваш сигнал зафіксовано. Група прибуде за 10 хвилин для врегулювання ситуації та порятунку вцілілих.";

    private bool _callUsed;

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<MriyaParadropBeaconComponent>(MriyaParadropBeaconUiKey.Key, subs =>
        {
            subs.Event<MriyaParadropBeaconSelectMessage>(OnSelect);
        });

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);
        SubscribeLocalEvent<MriyaParadropOfferComponent, TakeGhostRoleEvent>(OnTakeOffer);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, FoldAttemptEvent>(OnFoldAttempt);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, FoldedEvent>(OnFolded);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, ActivatableUIOpenAttemptEvent>(OnUiOpenAttempt);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, BeforeActivatableUIOpenEvent>(OnBeforeUiOpen);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAlternativeVerbs);
        SubscribeLocalEvent<MriyaParadropBeaconComponent, ExaminedEvent>(OnExamined);
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent args)
    {
        _callUsed = false;

        var query = EntityQueryEnumerator<MriyaParadropBeaconComponent>();
        while (query.MoveNext(out var uid, out var beacon))
        {
            beacon.Faction = null;
            beacon.Deployed = false;
            beacon.ArrivalTime = TimeSpan.Zero;
            Dirty(uid, beacon);

            if (TryComp<FoldableComponent>(uid, out var foldable))
                SetFoldLocked(uid, foldable, true);
        }
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MriyaParadropBeaconComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var beacon, out var xform))
        {
            if (!beacon.Deployed || beacon.ArrivalTime == TimeSpan.Zero || now < beacon.ArrivalTime)
                continue;

            beacon.ArrivalTime = TimeSpan.Zero;
            Dirty(uid, beacon);

            SpawnDrop((uid, beacon, xform));
        }
    }

    private void OnSelect(Entity<MriyaParadropBeaconComponent> ent, ref MriyaParadropBeaconSelectMessage args)
    {
        if (ent.Comp.Deployed)
            return;

        if (_callUsed)
        {
            _popup.PopupEntity("Більше не лишилося когось хто б міг відгукнутися на виклик.", ent.Owner, args.Actor, PopupType.SmallCaution);
            return;
        }

        var faction = NormalizeFaction(args.Faction);
        if (faction == null)
            return;

        ent.Comp.Faction = faction;
        Dirty(ent.Owner, ent.Comp);

        if (TryComp<FoldableComponent>(ent.Owner, out var foldable) && foldable.IsFolded)
            SetFoldLocked(ent.Owner, foldable, false);

        _audio.PlayPvs(ent.Comp.SelectSound, ent.Owner);
        _popup.PopupEntity(
            $"Обрано підкріплення: {GetFactionName(faction)}. Розгорніть маяк для передачі місцезнаходження.",
            ent.Owner,
            args.Actor);

        _ui.SetUiState(ent.Owner, MriyaParadropBeaconUiKey.Key, BuildState(ent.Comp));
        _ui.CloseUi(ent.Owner, MriyaParadropBeaconUiKey.Key, args.Actor);
    }

    private void OnFoldAttempt(Entity<MriyaParadropBeaconComponent> ent, ref FoldAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (args.Comp.IsFolded)
        {
            if (ent.Comp.Deployed || string.IsNullOrEmpty(ent.Comp.Faction) || _callUsed)
                args.Cancelled = true;
        }
        else if (ent.Comp.Deployed)
        {
            args.Cancelled = true;
        }
    }

    private void OnFolded(Entity<MriyaParadropBeaconComponent> ent, ref FoldedEvent args)
    {
        if (args.IsFolded || ent.Comp.Deployed)
            return;

        if (string.IsNullOrEmpty(ent.Comp.Faction) || _callUsed)
        {
            if (TryComp<FoldableComponent>(ent.Owner, out var foldable))
                _foldable.SetFolded(ent.Owner, foldable, true);
            return;
        }

        ActivateBeacon(ent);
    }

    private void ActivateBeacon(Entity<MriyaParadropBeaconComponent> ent)
    {
        if (ent.Comp.Deployed || _callUsed)
            return;

        _callUsed = true;
        ent.Comp.Deployed = true;
        ent.Comp.ArrivalTime = _timing.CurTime + ent.Comp.Delay;
        Dirty(ent.Owner, ent.Comp);

        if (TryComp<FoldableComponent>(ent.Owner, out var foldable))
            SetFoldLocked(ent.Owner, foldable, true);

        var isIts = ent.Comp.Faction == "ITS";
        _announce.AnnounceAdvanced(new AnnouncementRequest
        {
            Preset = "MarineCommand",
            Message = isIts ? ItcAnnouncement : KmpOnAnnouncement,
            Target = AnnouncementTarget.All,
            Speaker = ent.Owner,
            SpeakerNameOverride = isIts ? "Командир Загону" : "Капітан Корабля",
        });
        _audio.PlayPvs(ent.Comp.DeploySound, ent.Owner);
        _popup.PopupEntity(
            $"Маяк розгорнуто. Підкріплення прибуде за {ent.Comp.Delay.TotalMinutes:0} хвилин.",
            ent.Owner);
    }

    private void OnUiOpenAttempt(Entity<MriyaParadropBeaconComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (ent.Comp.Deployed)
        {
            args.Cancel();
            _popup.PopupEntity("Маяк уже розгорнуто.", ent.Owner, args.User, PopupType.SmallCaution);
            return;
        }

        if (_callUsed)
        {
            args.Cancel();
            _popup.PopupEntity("Більше не лишилося когось хто б міг відгукнутися на виклик.", ent.Owner, args.User, PopupType.SmallCaution);
            return;
        }

        if (TryComp<FoldableComponent>(ent.Owner, out var foldable) && !foldable.IsFolded)
        {
            args.Cancel();
            _popup.PopupEntity("Спочатку згорніть маяк.", ent.Owner, args.User, PopupType.SmallCaution);
        }
    }

    private void OnBeforeUiOpen(Entity<MriyaParadropBeaconComponent> ent, ref BeforeActivatableUIOpenEvent args)
    {
        _ui.SetUiState(ent.Owner, MriyaParadropBeaconUiKey.Key, BuildState(ent.Comp));
    }

    private void OnGetAlternativeVerbs(Entity<MriyaParadropBeaconComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        if (!TryComp<FoldableComponent>(ent.Owner, out var foldable) || !foldable.IsFolded || !foldable.IsLocked)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Act = () => ShowLockedMessage(ent, user),
            Text = "Розгорнути маяк",
            Icon = new SpriteSpecifier.Texture(new("/Textures/Interface/VerbIcons/fold.svg.192dpi.png")),
            Priority = 1,
        });
    }

    private void ShowLockedMessage(Entity<MriyaParadropBeaconComponent> ent, EntityUid user)
    {
        if (_callUsed)
        {
            _popup.PopupEntity("Більше не лишилося когось хто б міг відгукнутися на виклик.", ent.Owner, user, PopupType.SmallCaution);
            return;
        }

        if (string.IsNullOrEmpty(ent.Comp.Faction))
        {
            _popup.PopupEntity("Спочатку оберіть частоту.", ent.Owner, user, PopupType.SmallCaution);
            return;
        }

        _popup.PopupEntity("Маяк уже розгорнуто.", ent.Owner, user, PopupType.SmallCaution);
    }

    private void OnExamined(Entity<MriyaParadropBeaconComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (ent.Comp.Deployed)
        {
            args.PushText(ent.Comp.ArrivalTime == TimeSpan.Zero
                ? "Маяк активовано. Підкріплення вже прибуло."
                : "Маяк активовано. Очікується прибуття підкріплення.");
            return;
        }

        if (_callUsed)
        {
            args.PushText("Більше не лишилося когось хто б міг відгукнутися на виклик.");
            return;
        }

        args.PushText(string.IsNullOrEmpty(ent.Comp.Faction)
            ? "Частоту не обрано. Оберіть кого прикликаєте на допомогу."
            : $"Обрано частоту: {GetFactionName(ent.Comp.Faction)}. Розгорніть маяк.");
    }

    private MriyaParadropBeaconState BuildState(MriyaParadropBeaconComponent comp)
    {
        return new MriyaParadropBeaconState(
            comp.Deployed,
            comp.Faction == null ? null : GetFactionName(comp.Faction),
            comp.ArrivalTime == TimeSpan.Zero ? null : comp.ArrivalTime);
    }

    private static string? NormalizeFaction(string faction)
    {
        return faction switch
        {
            "UNMC" => "UNMC",
            "ITS" => "ITS",
            _ => null,
        };
    }

    private static string GetFactionName(string faction)
    {
        return faction == "ITS" ? "ІТС" : "КМПОН";
    }

    private void SetFoldLocked(EntityUid uid, FoldableComponent foldable, bool locked)
    {
        if (!_rmcFoldable.TryLockFold(uid, locked, foldable))
            return;

        Dirty(uid, foldable);
    }

    private void SpawnDrop(Entity<MriyaParadropBeaconComponent, TransformComponent> beacon)
    {
        var center = _transform.GetMapCoordinates(beacon.Owner, beacon.Comp2);
        if (!TryFindGrid(beacon.Owner, out var gridUid, out var grid))
            return;

        var faction = beacon.Comp1.Faction;
        var spawnerIds = faction == "ITS"
            ? new EntProtoId[]
            {
                "MMCSpawnParadropITSCommander",
                "MMCSpawnParadropITSMedic",
                "MMCSpawnParadropITSAgent",
                "MMCSpawnParadropITSAgent",
                "MMCSpawnParadropITSAgent",
            }
            : new EntProtoId[]
            {
                "MMCSpawnParadropUNMCRifleman",
                "MMCSpawnParadropUNMCRifleman",
                "MMCSpawnParadropUNMCRifleman",
                "MMCSpawnParadropUNMCMedic",
                "MMCSpawnParadropUNMCMachineGunner",
            };

        foreach (var spawnerId in spawnerIds)
        {
            if (!TryFindFreeTile(gridUid, grid, center, beacon.Comp1.Radius, out var tile))
                continue;

            if (!_prototypes.TryIndex(spawnerId, out EntityPrototype? spawnerProto) ||
                !spawnerProto.TryComp<MriyaParadropSpawnComponent>(out var spawnComp, _componentFactory) ||
                spawnComp.Roles.Count == 0)
                continue;

            var coords = _map.GridTileToLocal(gridUid, grid, tile);
            var roleId = _random.Pick(spawnComp.Roles);
            if (TryGetParadropSettings(roleId, spawnComp, out var settingsId))
                SpawnParadropOffer(settingsId, coords, spawnerProto.Name);
        }
    }

    private bool TryGetParadropSettings(EntProtoId roleId, MriyaParadropSpawnComponent spawnComp,
        out ProtoId<RandomHumanoidSettingsPrototype> settingsId)
    {
        if (_prototypes.TryIndex(roleId, out EntityPrototype? roleProto) &&
            roleProto.TryComp<RandomHumanoidSpawnerComponent>(out var humanoidSpawner, _componentFactory) &&
            humanoidSpawner.SettingsPrototypeId is { } spawnerSettings)
        {
            settingsId = spawnerSettings;
            return true;
        }

        if (spawnComp.RandomHumanoidSettings is { } settings)
        {
            settingsId = settings;
            return true;
        }

        settingsId = default;
        return false;
    }

    private void SpawnParadropOffer(ProtoId<RandomHumanoidSettingsPrototype> settingsId,
        EntityCoordinates coords, string name)
    {
        if (!_prototypes.TryIndex<RandomHumanoidSettingsPrototype>(settingsId, out var settings) ||
            settings.Components?.TryGetComponent("GhostRole", out var ghostComponent) != true ||
            ghostComponent is not GhostRoleComponent settingsGhost)
        {
            return;
        }

        var offer = Spawn(OfferProtoId, coords);
        var offerComp = EnsureComp<MriyaParadropOfferComponent>(offer);
        offerComp.Settings = settingsId;
        offerComp.Name = name;

        var ghostRole = EnsureComp<GhostRoleComponent>(offer);
        ghostRole.RoleName = settingsGhost.RoleName;
        ghostRole.RoleDescription = settingsGhost.RoleDescription;
        ghostRole.RoleRules = settingsGhost.RoleRules;
        ghostRole.JobProto = settingsGhost.JobProto;
        ghostRole.MindRoles.Clear();
    }

    private void OnTakeOffer(Entity<MriyaParadropOfferComponent> ent, ref TakeGhostRoleEvent args)
    {
        if (args.TookRole ||
            Paused(ent.Owner) ||
            !TryComp<GhostRoleComponent>(ent.Owner, out var ghost) ||
            !_prototypes.HasIndex<RandomHumanoidSettingsPrototype>(ent.Comp.Settings))
        {
            return;
        }

        var coords = _transform.GetMoverCoordinates(ent.Owner);
        var mob = _randomHumanoid.SpawnRandomHumanoid(ent.Comp.Settings, coords, ent.Comp.Name);

        RemComp<GhostRoleComponent>(mob);
        RemComp<GhostTakeoverAvailableComponent>(mob);

        _paraDrop.DoParaDrop(mob, coords, 0f, 4f, null, dropScatter: 0);

        _ghostRoles.GhostRoleInternalCreateMindAndTransfer(args.Player, ent.Owner, mob, ghost);
        if (_mind.TryGetMind(args.Player, out var mindId, out _))
            _role.MindAddJobRole(mindId, jobPrototype: ghost.JobProto);

        _ghostRoles.UnregisterGhostRole((ent.Owner, ghost));
        QueueDel(ent.Owner);
        args.TookRole = true;
    }

    private bool TryFindGrid(EntityUid uid, out EntityUid gridUid, out MapGridComponent grid)
    {
        var xform = Transform(uid);
        if (xform.GridUid is not { } foundGrid)
        {
            gridUid = EntityUid.Invalid;
            grid = default!;
            return false;
        }

        if (!TryComp(foundGrid, out MapGridComponent? foundGridComp))
        {
            gridUid = EntityUid.Invalid;
            grid = default!;
            return false;
        }

        gridUid = foundGrid;
        grid = foundGridComp;
        return true;
    }

    private bool TryFindFreeTile(EntityUid gridUid, MapGridComponent grid, MapCoordinates center,
        int radius, out Vector2i tile)
    {
        var centerTile = _map.WorldToTile(gridUid, grid, center.Position);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            tile = centerTile + new Vector2i(_random.Next(-radius, radius + 1), _random.Next(-radius, radius + 1));

            if (!_map.TryGetTileRef(gridUid, grid, tile, out var tileRef) || tileRef.Tile.IsEmpty)
                continue;

            var coords = _map.GridTileToLocal(gridUid, grid, tile);
            if (_lookup.GetEntitiesInRange(coords, 0.35f).Count > 0)
                continue;

            return true;
        }

        tile = default;
        return false;
    }
}
