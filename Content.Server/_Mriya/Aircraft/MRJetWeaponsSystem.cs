using System.Linq;
using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Pylons: missile items (or ejector racks holding 2-3 of them) are loaded by hand on the ground (do-after),
/// unloaded with alt verbs, fired with Space, Q cycles types.
/// Flares (F) and chaff (C) are spawned as decoys; refilled with cartridge items.
/// </summary>
public sealed class MRJetWeaponsSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IPrototypeManager _prototype = default!;
    [Dependency] private readonly IComponentFactory _compFactory = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly MRMissileSystem _missile = default!;
    [Dependency] private readonly MRJetRadarSystem _radar = default!;
    [Dependency] private readonly MRBombSystem _bomb = default!;
    [Dependency] private readonly MRJetSystem _jet = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly DamageableSystem _damageable = default!;
    [Dependency] private readonly ViewSubscriberSystem _viewSubscriber = default!;
    [Dependency] private readonly SharedEyeSystem _eye = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;

    private readonly List<Round> _rounds = new();
    private readonly HashSet<Entity<DamageableComponent>> _hitBuffer = new();

    /// <summary>One autocannon round in flight (server-only; clients get a tracer event).</summary>
    private struct Round
    {
        public MapId Map;
        public Vector2 Position;
        public Vector2 Velocity;
        public float Altitude;
        public float VerticalSpeed;
        public float Gravity;
        public float Life;
        public EntityUid Shooter;
        public Entity<MRJetWeaponsComponent> Gun;
    }

    private static readonly TimeSpan ReadyInterval = TimeSpan.FromSeconds(0.25);
    private TimeSpan _nextReady;

    public override void Initialize()
    {
        SubscribeLocalEvent<MRJetWeaponsComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MRJetWeaponsComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MRJetWeaponsComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<MRJetWeaponsComponent, MRJetLoadMissileDoAfterEvent>(OnLoadDoAfter);
        SubscribeLocalEvent<MRJetWeaponsComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
        SubscribeLocalEvent<MRJetWeaponsComponent, MRJetUnloadMissileDoAfterEvent>(OnUnloadDoAfter);
        SubscribeLocalEvent<MRJetWeaponsComponent, EntityTerminatingEvent>(OnTerminating);
        SubscribeNetworkEvent<MRJetDesignateEvent>(OnDesignate);
        SubscribeNetworkEvent<MRJetTgpEvent>(OnTgp);
    }

    private void OnTerminating(Entity<MRJetWeaponsComponent> ent, ref EntityTerminatingEvent args)
    {
        LaserOff(ent);
        CloseTgp(ent);
    }

    private void OnMapInit(Entity<MRJetWeaponsComponent> ent, ref MapInitEvent args)
    {
        foreach (var pylon in ent.Comp.Pylons)
        {
            _container.EnsureContainer<ContainerSlot>(ent, pylon);
        }
    }

    private void OnExamined(Entity<MRJetWeaponsComponent> ent, ref ExaminedEvent args)
    {
        var loaded = Loaded(ent).GroupBy(x => x.Item.HudName).ToList();
        if (loaded.Count == 0)
        {
            args.PushMarkup(Loc.GetString("mriya-jet-pylons-empty"));
        }
        else
        {
            foreach (var group in loaded)
            {
                args.PushMarkup(Loc.GetString("mriya-jet-pylons-loaded",
                    ("name", Loc.GetString(group.Key)), ("count", group.Count())));
            }
        }

        var racks = 0;
        foreach (var pylon in ent.Comp.Pylons)
        {
            if (_container.TryGetContainer(ent, pylon, out var container) &&
                container is ContainerSlot { ContainedEntity: { } mounted } &&
                HasComp<MRJetEjectorRackComponent>(mounted))
            {
                racks++;
            }
        }

        if (racks > 0)
            args.PushMarkup(Loc.GetString("mriya-jet-pylons-racks", ("count", racks)));

        args.PushMarkup(Loc.GetString("mriya-jet-countermeasures",
            ("flares", ent.Comp.Flares), ("chaff", ent.Comp.Chaff)));
        args.PushMarkup(Loc.GetString("mriya-jet-gun-ammo", ("ammo", ent.Comp.GunAmmo), ("max", ent.Comp.GunMaxAmmo)));
    }

    #region Loading

    private void OnInteractUsing(Entity<MRJetWeaponsComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (TryComp(args.Used, out MRJetCountermeasureRefillComponent? refill))
        {
            args.Handled = true;
            Refill(ent, (args.Used, refill), args.User);
            return;
        }

        if (TryComp(args.Used, out MRJetGunAmmoRefillComponent? ammo))
        {
            args.Handled = true;
            if (ent.Comp.GunAmmo >= ent.Comp.GunMaxAmmo)
                return;

            ent.Comp.GunAmmo = Math.Min(ent.Comp.GunMaxAmmo, ent.Comp.GunAmmo + ammo.Amount);
            Dirty(ent);
            _audio.PlayPvs(ent.Comp.LoadSound, ent);
            _popup.PopupEntity(Loc.GetString("mriya-jet-gun-ammo", ("ammo", ent.Comp.GunAmmo), ("max", ent.Comp.GunMaxAmmo)),
                ent, args.User);
            QueueDel(args.Used);
            return;
        }

        if (!HasComp<MRMissileItemComponent>(args.Used) && !HasComp<MRJetEjectorRackComponent>(args.Used))
            return;

        args.Handled = true;
        if (!TryComp(ent, out MRJetComponent? jet) || jet.State != MRJetState.Grounded || jet.Speed > 0.5f)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-load-moving"), ent, args.User, PopupType.SmallCaution);
            return;
        }

        if (FreeSpot(ent, args.Used) == null)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-load-full"), ent, args.User, PopupType.SmallCaution);
            return;
        }

        var doAfter = new DoAfterArgs(EntityManager, args.User, ent.Comp.LoadDelay, new MRJetLoadMissileDoAfterEvent(), ent, ent, args.Used)
        {
            NeedHand = true,
            BreakOnMove = true,
            BlockDuplicate = true,
            DuplicateCondition = DuplicateConditions.SameEvent,
        };

        if (_doAfter.TryStartDoAfter(doAfter))
            _popup.PopupEntity(Loc.GetString("mriya-jet-load-start", ("missile", args.Used)), ent, args.User);
    }

    private void OnLoadDoAfter(Entity<MRJetWeaponsComponent> ent, ref MRJetLoadMissileDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Used is not { } used)
            return;

        if (!HasComp<MRMissileItemComponent>(used) && !HasComp<MRJetEjectorRackComponent>(used))
            return;

        args.Handled = true;
        if (FreeSpot(ent, used) is not { } spot || !_container.Insert(used, spot))
            return;

        _audio.PlayPvs(ent.Comp.LoadSound, ent);
        _popup.PopupEntity(Loc.GetString("mriya-jet-load-done", ("missile", used)), ent, args.User);

        if (HasComp<MRMissileItemComponent>(used) &&
            ent.Comp.Selected == null &&
            MetaData(used).EntityPrototype?.ID is { } loadedId)
        {
            ent.Comp.Selected = new EntProtoId(loadedId);
        }

        UpdateSelectedCount(ent);
    }

    private void Refill(Entity<MRJetWeaponsComponent> ent, Entity<MRJetCountermeasureRefillComponent> refill, EntityUid user)
    {
        var c = ent.Comp;
        if (refill.Comp.Kind == MRDecoyKind.Flare)
        {
            if (c.Flares >= c.MaxFlares)
                return;

            c.Flares = Math.Min(c.MaxFlares, c.Flares + refill.Comp.Amount);
        }
        else
        {
            if (c.Chaff >= c.MaxChaff)
                return;

            c.Chaff = Math.Min(c.MaxChaff, c.Chaff + refill.Comp.Amount);
        }

        Dirty(ent);
        _audio.PlayPvs(c.LoadSound, ent);
        _popup.PopupEntity(Loc.GetString("mriya-jet-countermeasures",
            ("flares", c.Flares), ("chaff", c.Chaff)), ent, user);
        QueueDel(refill);
    }

    /// <summary>
    /// Where <paramref name="item"/> goes. A rack only on an empty pylon.
    /// A munition: free room on a rack that takes it first (keeps bare pylons free for more racks), then an empty pylon.
    /// </summary>
    private BaseContainer? FreeSpot(Entity<MRJetWeaponsComponent> ent, EntityUid item)
    {
        var isRack = HasComp<MRJetEjectorRackComponent>(item);
        if (!isRack && TryComp(item, out MRMissileItemComponent? munition) && munition.Rackable)
        {
            foreach (var pylon in ent.Comp.Pylons)
            {
                if (_container.TryGetContainer(ent, pylon, out var container) &&
                    container is ContainerSlot { ContainedEntity: { } mounted } &&
                    TryComp(mounted, out MRJetEjectorRackComponent? rack))
                {
                    var stations = _container.EnsureContainer<Container>(mounted, rack.ContainerId);
                    if (stations.ContainedEntities.Count < rack.Capacity)
                        return stations;
                }
            }
        }

        foreach (var pylon in ent.Comp.Pylons)
        {
            var slot = _container.EnsureContainer<ContainerSlot>(ent, pylon);
            if (slot.ContainedEntity == null)
                return slot;
        }

        return null;
    }

    /// <summary>Every munition on the jet: straight on a pylon or on a rack's stations.</summary>
    private IEnumerable<(EntityUid Uid, MRMissileItemComponent Item, string? Proto)> Loaded(Entity<MRJetWeaponsComponent> ent)
    {
        foreach (var pylon in ent.Comp.Pylons)
        {
            if (!_container.TryGetContainer(ent, pylon, out var container) ||
                container is not ContainerSlot { ContainedEntity: { } mounted })
            {
                continue;
            }

            if (TryComp(mounted, out MRMissileItemComponent? missile))
            {
                yield return (mounted, missile, MetaData(mounted).EntityPrototype?.ID);
                continue;
            }

            if (!TryComp(mounted, out MRJetEjectorRackComponent? rack) ||
                !_container.TryGetContainer(mounted, rack.ContainerId, out var stations))
            {
                continue;
            }

            foreach (var item in stations.ContainedEntities.ToList())
            {
                if (TryComp(item, out MRMissileItemComponent? racked))
                    yield return (item, racked, MetaData(item).EntityPrototype?.ID);
            }
        }
    }

    private void UpdateSelectedCount(Entity<MRJetWeaponsComponent> ent)
    {
        var selected = ent.Comp.Selected?.Id;
        var count = selected == null ? 0 : Shots(ent, selected);
        if (count == 0)
        {
            // out of this type: switch to whatever is left
            var next = Loaded(ent).Select(x => x.Proto).FirstOrDefault(x => x != null);
            ent.Comp.Selected = next == null ? (EntProtoId?) null : new EntProtoId(next);
            count = next == null ? 0 : Shots(ent, next);
        }

        ent.Comp.SelectedCount = count;
        Dirty(ent);
    }

    private int Shots(Entity<MRJetWeaponsComponent> ent, string proto)
    {
        return Loaded(ent).Where(x => x.Proto == proto).Sum(x => Math.Max(0, x.Item.Shots - x.Item.ShotsFired));
    }

    #endregion

    #region Unloading

    /// <summary>
    /// "Unload" verbs on a jet stopped on the ground: one per munition (on a pylon or a rack),
    /// and one per empty rack.
    /// </summary>
    private void OnGetVerbs(Entity<MRJetWeaponsComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        if (!TryComp(ent, out MRJetComponent? jet) || jet.State != MRJetState.Grounded || jet.Speed > 0.5f)
            return;

        var user = args.User;
        for (var i = 0; i < ent.Comp.Pylons.Count; i++)
        {
            if (!_container.TryGetContainer(ent, ent.Comp.Pylons[i], out var container) ||
                container is not ContainerSlot { ContainedEntity: { } mounted })
            {
                continue;
            }

            var pylonNumber = i + 1;
            if (TryComp(mounted, out MRJetEjectorRackComponent? rack) &&
                _container.TryGetContainer(mounted, rack.ContainerId, out var stations) &&
                stations.ContainedEntities.Count > 0)
            {
                foreach (var item in stations.ContainedEntities)
                {
                    AddUnloadVerb(ref args, ent, user, item, pylonNumber);
                }

                continue;
            }

            // a bare munition, or an empty rack
            AddUnloadVerb(ref args, ent, user, mounted, pylonNumber);
        }
    }

    private void AddUnloadVerb(ref GetVerbsEvent<AlternativeVerb> args, Entity<MRJetWeaponsComponent> ent,
        EntityUid user, EntityUid item, int pylon)
    {
        var netItem = GetNetEntity(item);
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("mriya-jet-unload-verb", ("missile", item), ("pylon", pylon)),
            Act = () => StartUnload(ent, user, netItem),
            Priority = -pylon,
        });
    }

    private void StartUnload(Entity<MRJetWeaponsComponent> ent, EntityUid user, NetEntity item)
    {
        var doAfter = new DoAfterArgs(EntityManager, user, ent.Comp.LoadDelay, new MRJetUnloadMissileDoAfterEvent(item), ent, ent)
        {
            NeedHand = true,
            BreakOnMove = true,
            BlockDuplicate = true,
            DuplicateCondition = DuplicateConditions.SameEvent,
        };

        _doAfter.TryStartDoAfter(doAfter);
    }

    private void OnUnloadDoAfter(Entity<MRJetWeaponsComponent> ent, ref MRJetUnloadMissileDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled)
            return;

        args.Handled = true;
        if (!TryComp(ent, out MRJetComponent? jet) || jet.State != MRJetState.Grounded ||
            !TryGetEntity(args.Item, out var item) ||
            !IsMountedOn(ent, item.Value) ||
            !_container.TryGetContainingContainer((item.Value, null), out var container))
        {
            return;
        }

        // a rack only comes off empty
        if (TryComp(item, out MRJetEjectorRackComponent? rack) &&
            _container.TryGetContainer(item.Value, rack.ContainerId, out var stations) &&
            stations.ContainedEntities.Count > 0)
        {
            return;
        }

        if (!_container.Remove(item.Value, container))
            return;

        _hands.PickupOrDrop(args.User, item.Value);
        _audio.PlayPvs(ent.Comp.LoadSound, ent);
        _popup.PopupEntity(Loc.GetString("mriya-jet-unload-done", ("missile", item.Value)), ent, args.User);
        UpdateSelectedCount(ent);
    }

    /// <summary>On one of this jet's pylons, directly or on a rack there.</summary>
    private bool IsMountedOn(Entity<MRJetWeaponsComponent> ent, EntityUid item)
    {
        if (!_container.TryGetContainingContainer((item, null), out var container))
            return false;

        if (container.Owner == ent.Owner)
            return ent.Comp.Pylons.Contains(container.ID);

        return HasComp<MRJetEjectorRackComponent>(container.Owner) &&
               _container.TryGetContainingContainer((container.Owner, null), out var pylon) &&
               pylon.Owner == ent.Owner &&
               ent.Comp.Pylons.Contains(pylon.ID);
    }

    #endregion

    #region Controls (called from MRJetSystem input)

    /// <summary>
    /// GUN → each loaded pylon type → GUN ... With a WSO aboard the gun is the pilot's (always on the trigger)
    /// and the WSO only cycles the pylons.
    /// </summary>
    public void CycleWeapon(Entity<MRJetWeaponsComponent> ent, bool includeGun = true)
    {
        var types = Loaded(ent).Select(x => x.Proto).Where(x => x != null).Distinct().ToList();
        if (!includeGun && ent.Comp.GunSelected)
            ent.Comp.Selected = null;

        if (!includeGun && types.Count > 0)
        {
            ent.Comp.GunSelected = false;
            var current = ent.Comp.Selected is { } sel ? types.IndexOf(sel.Id) : -1;
            ent.Comp.Selected = new EntProtoId(types[(current + 1) % types.Count]!);
            UpdateSelectedCount(ent);
            return;
        }

        if (ent.Comp.GunSelected)
        {
            if (types.Count > 0)
            {
                ent.Comp.GunSelected = false;
                ent.Comp.Selected = new EntProtoId(types[0]!);
            }
        }
        else
        {
            var index = ent.Comp.Selected is { } selected ? types.IndexOf(selected.Id) : -1;
            if (index + 1 >= types.Count)
                ent.Comp.GunSelected = true;
            else
                ent.Comp.Selected = new EntProtoId(types[index + 1]!);
        }

        UpdateSelectedCount(ent);
    }

    /// <summary>Pylon release by <paramref name="user"/> (WSO, or the pilot flying alone).</summary>
    public void Fire(Entity<MRJetComponent, MRJetWeaponsComponent> ent, EntityUid user)
    {
        var (uid, jet, weapons) = ent;
        var pilot = user;
        if (jet.State != MRJetState.Airborne)
            return;

        // the gun fires while Space is held, see UpdateGun
        if (weapons.GunSelected && jet.Wso == null)
            return;

        var selected = weapons.Selected?.Id;
        var loaded = Loaded((uid, weapons))
            .FirstOrDefault(x => selected != null && x.Proto == selected && x.Item.ShotsFired < x.Item.Shots);
        if (loaded.Item == null)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-fire-empty"), pilot, pilot, PopupType.SmallCaution);
            return;
        }

        if (TryGetMissile(loaded.Item.Missile, out var missile))
        {
            if (!TryGetLaunchTarget((uid, jet), missile, out var target, out var reason))
            {
                _popup.PopupEntity(Loc.GetString(reason), pilot, pilot, PopupType.SmallCaution);
                return;
            }

            _missile.Launch(loaded.Item.Missile, (uid, jet), target);
        }
        else
        {
            // bomb / rocket: no conditions, aiming is on you (CCIP)
            _bomb.Release(loaded.Item.Missile, (uid, jet));
        }

        loaded.Item.ShotsFired++;
        if (loaded.Item.ShotsFired >= loaded.Item.Shots)
            Del(loaded.Uid);

        UpdateSelectedCount((uid, weapons));
    }

    public void Release(Entity<MRJetComponent, MRJetWeaponsComponent> ent, MRDecoyKind kind)
    {
        var (uid, jet, weapons) = ent;
        var now = _timing.CurTime;
        if (jet.State != MRJetState.Airborne || now < weapons.NextCountermeasure)
            return;

        if (kind == MRDecoyKind.Flare)
        {
            if (weapons.Flares <= 0)
                return;

            weapons.Flares--;
        }
        else
        {
            if (weapons.Chaff <= 0)
                return;

            weapons.Chaff--;
        }

        weapons.NextCountermeasure = now + weapons.CountermeasureCooldown;
        Dirty(uid, weapons);

        var xform = Transform(uid);
        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var decoy = Spawn(kind == MRDecoyKind.Flare ? weapons.Flare : weapons.ChaffCloud, new MapCoordinates(pos, xform.MapID));
        var decoyComp = EnsureComp<MRDecoyComponent>(decoy);
        decoyComp.Kind = kind;
        decoyComp.Altitude = jet.Altitude;
        decoyComp.Velocity = rot.ToWorldVec() * jet.Speed * 0.4f + _random.NextVector2(2f);
        decoyComp.DieAt = now + decoyComp.Lifetime;
        Dirty(decoy, decoyComp);

        _audio.PlayPvs(weapons.CountermeasureSound, uid);
        _missile.OnDecoyReleased((uid, jet), (decoy, decoyComp));

        if (kind == MRDecoyKind.Chaff)
            _radar.BreakLocks(uid);
    }

    #endregion

    #region Launch conditions

    private bool TryGetMissile(EntProtoId proto, out MRMissileComponent missile)
    {
        missile = default!;
        if (!_prototype.TryIndex(proto, out var entProto) ||
            !entProto.TryGetComponent(out MRMissileComponent? comp, _compFactory))
        {
            return false;
        }

        missile = comp;
        return true;
    }

    /// <summary>
    /// IR: needs a tone (heat source in the seeker). Semi-active: needs an STT lock.
    /// Active: uses the lock or the first tracked contact, or goes out "maddog" (own radar on from launch).
    /// </summary>
    private bool TryGetLaunchTarget(Entity<MRJetComponent> jet, MRMissileComponent missile, out EntityUid? target, out string reason)
    {
        target = null;
        reason = string.Empty;
        TryComp(jet, out MRJetRadarComponent? radar);

        switch (missile.Seeker)
        {
            case MRMissileSeeker.Infrared:
                target = _missile.FindIrTarget(jet, missile);
                reason = "mriya-jet-fire-no-tone";
                return target != null;

            case MRMissileSeeker.SemiActive:
                if (radar != null && MRRadarModes.Working(jet.Comp, radar) && radar.Mode == MRRadarMode.STT && radar.Lock != null)
                    target = radar.Lock;

                reason = "mriya-jet-fire-no-lock";
                return target != null;

            case MRMissileSeeker.Active:
                if (radar != null && MRRadarModes.Working(jet.Comp, radar))
                {
                    target = radar.Lock;
                    if (target == null)
                    {
                        foreach (var contact in radar.Contacts)
                        {
                            if (!contact.Tracked || contact.Friendly)
                                continue;

                            target = GetEntity(contact.Id);
                            break;
                        }
                    }
                }

                return true;
        }

        return false;
    }

    public override void Update(float frameTime)
    {
        UpdateGun(frameTime);
        UpdateRounds(frameTime);

        var now = _timing.CurTime;
        if (now < _nextReady)
            return;

        _nextReady = now + ReadyInterval;
        UpdateLasers();
        var query = EntityQueryEnumerator<MRJetComponent, MRJetWeaponsComponent>();
        while (query.MoveNext(out var uid, out var jet, out var weapons))
        {
            var ready = false;
            if (weapons.GunSelected && jet.Wso == null)
            {
                ready = jet.State == MRJetState.Airborne && weapons.GunAmmo > 0;
            }
            else if (MRJetHelpers.HasCrew(jet) &&
                jet.State == MRJetState.Airborne &&
                weapons.Selected is { } selected &&
                _prototype.TryIndex(selected, out var itemProto) &&
                itemProto.TryGetComponent(out MRMissileItemComponent? item, _compFactory))
            {
                if (TryGetMissile(item.Missile, out var missile))
                {
                    ready = TryGetLaunchTarget((uid, jet), missile, out var target, out _) &&
                            (missile.Seeker != MRMissileSeeker.Active || target != null);
                }
                else
                {
                    // bombs: "ready" = a laser spot for guided ones, always for dumb ones
                    ready = !_bomb.IsLaserGuided(item.Missile) || _bomb.HasLaserSpot(uid);
                }
            }

            if (ready == weapons.Ready)
                continue;

            weapons.Ready = ready;
            Dirty(uid, weapons);
        }
    }

    #endregion

    #region Autocannon

    /// <summary>Holding Space with the gun selected: rounds along the nose, following the flight path.</summary>
    private void UpdateGun(float dt)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MRJetComponent, MRJetWeaponsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var weapons, out var xform))
        {
            var firing = (weapons.GunSelected || jet.Wso != null) &&
                         jet.State == MRJetState.Airborne &&
                         jet.Pilot != null &&
                         (jet.Buttons & MRJetButtons.Fire) != 0 &&
                         weapons.GunAmmo > 0;

            if (!firing)
            {
                weapons.GunAccumulator = 0f;
                continue;
            }

            weapons.GunAccumulator += weapons.GunRate * dt;
            var (pos, rot) = _transform.GetWorldPositionRotation(xform);
            var shot = false;
            while (weapons.GunAccumulator >= 1f && weapons.GunAmmo > 0)
            {
                weapons.GunAccumulator -= 1f;
                weapons.GunAmmo--;
                shot = true;

                var spread = Angle.FromDegrees(_random.NextFloat(-weapons.GunSpread, weapons.GunSpread));
                var dir = (rot + spread).ToWorldVec();
                var speed = jet.Speed + weapons.GunMuzzleSpeed;
                var vz = MRBallistics.LaunchVerticalSpeed(jet.Speed, jet.VerticalSpeed, speed, followNose: true);
                var start = pos + rot.ToWorldVec() * 2.5f;

                _rounds.Add(new Round
                {
                    Map = xform.MapID,
                    Position = start,
                    Velocity = dir * speed,
                    Altitude = jet.Altitude,
                    VerticalSpeed = vz,
                    Gravity = weapons.GunGravity,
                    Life = weapons.GunLifetime,
                    Shooter = uid,
                    Gun = (uid, weapons),
                });

                RaiseNetworkEvent(new MRJetGunShotEvent(xform.MapID, start, dir * speed, jet.Altitude, vz,
                    weapons.GunGravity, weapons.GunLifetime), Filter.BroadcastMap(xform.MapID));
            }

            if (!shot)
                continue;

            Dirty(uid, weapons);
            if (now >= weapons.NextGunSound)
            {
                _audio.PlayPvs(weapons.GunSound, uid);
                weapons.NextGunSound = now + TimeSpan.FromSeconds(0.25);
            }
        }
    }

    private void UpdateRounds(float dt)
    {
        for (var i = _rounds.Count - 1; i >= 0; i--)
        {
            var round = _rounds[i];
            round.Life -= dt;
            round.VerticalSpeed -= round.Gravity * dt;
            round.Altitude += round.VerticalSpeed * dt;
            round.Position += round.Velocity * dt;

            if (round.Altitude <= 0f)
            {
                GroundImpact(round);
                _rounds.RemoveAt(i);
                continue;
            }

            if (round.Life <= 0f || AirImpact(round))
            {
                _rounds.RemoveAt(i);
                continue;
            }

            _rounds[i] = round;
        }
    }

    private bool AirImpact(Round round)
    {
        var gun = round.Gun.Comp;
        var query = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var xform))
        {
            if (uid == round.Shooter ||
                jet.State != MRJetState.Airborne ||
                jet.Crashed ||
                xform.MapID != round.Map ||
                MathF.Abs(jet.Altitude - round.Altitude) > gun.GunAirAltitude ||
                (_transform.GetWorldPosition(xform) - round.Position).Length() > gun.GunAirRadius)
            {
                continue;
            }

            _jet.HitJet((uid, jet), gun.GunAirHE);
            return true;
        }

        return false;
    }

    private void GroundImpact(Round round)
    {
        var coords = new MapCoordinates(round.Position, round.Map);
        if (TerminatingOrDeleted(round.Gun))
            return;

        var gun = round.Gun.Comp;
        if (gun.GunImpactEffect is { } effect)
            Spawn(effect, coords);

        _hitBuffer.Clear();
        _lookup.GetEntitiesInRange(coords, gun.GunGroundRadius, _hitBuffer);
        foreach (var hit in _hitBuffer)
        {
            // grounded jets take it on the fuselage through their own damage handler
            _damageable.TryChangeDamage(hit, gun.GunGroundDamage, origin: round.Shooter);
        }
    }

    #endregion

    #region Targeting pod / laser

    private void OnDesignate(MRJetDesignateEvent ev, EntitySessionEventArgs args)
    {
        if (!TryGetEntity(ev.Jet, out var jetUid) ||
            !TryComp(jetUid, out MRJetComponent? jet) ||
            !TryComp(jetUid, out MRJetWeaponsComponent? weapons) ||
            args.SenderSession.AttachedEntity is not { } pilot ||
            !MRJetHelpers.IsCrew(jet, pilot))
        {
            return;
        }

        var ent = (jetUid.Value, jet, weapons);
        if (ev.Position is not { } position)
        {
            LaserOff((jetUid.Value, weapons));
            return;
        }

        var map = new MapCoordinates(position, Transform(jetUid.Value).MapID);
        if (!PodWorks(ent) || !PodSees(ent, position) || !_map.TryFindGridAt(map, out _, out _))
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-laser-cant"), pilot, pilot, PopupType.SmallCaution);
            return;
        }

        weapons.LaserOn = true;
        weapons.LaserMasked = false;
        weapons.LaserPosition = position;
        PlaceSpot(ent);
        Dirty(jetUid.Value, weapons);
    }

    /// <summary>Airborne and the pod (optics) alive. Failing this switches the laser off for good.</summary>
    private static bool PodWorks(Entity<MRJetComponent, MRJetWeaponsComponent> ent)
    {
        return ent.Comp1.State == MRJetState.Airborne && MRJetHelpers.PartRatio(ent.Comp1, MRJetPart.Optics) > 0f;
    }

    /// <summary>Spot within range and gimbal. Failing this only masks the laser until the jet turns back.</summary>
    private bool PodSees(Entity<MRJetComponent, MRJetWeaponsComponent> ent, Vector2 position)
    {
        var (pos, rot) = _transform.GetWorldPositionRotation(ent.Owner);
        var delta = position - pos;
        var distance = delta.Length();
        if (distance > ent.Comp2.TgpRange)
            return false;

        return distance < 0.5f ||
               Vector2.Dot(rot.ToWorldVec(), delta / distance) >= MathF.Cos(ent.Comp2.TgpHalfAngle * MathF.PI / 180f);
    }

    private void PlaceSpot(Entity<MRJetComponent, MRJetWeaponsComponent> ent)
    {
        var weapons = ent.Comp2;
        if (weapons.LaserSpotEntity is { } old && !TerminatingOrDeleted(old))
            QueueDel(old);

        var spot = Spawn(weapons.LaserSpot, new MapCoordinates(weapons.LaserPosition, Transform(ent.Owner).MapID));
        var spotComp = EnsureComp<MRJetLaserSpotComponent>(spot);
        spotComp.Jet = ent.Owner;
        Dirty(spot, spotComp);
        weapons.LaserSpotEntity = spot;
    }

    private void RemoveSpot(MRJetWeaponsComponent weapons)
    {
        if (weapons.LaserSpotEntity is { } spot && !TerminatingOrDeleted(spot))
            QueueDel(spot);

        weapons.LaserSpotEntity = null;
    }

    /// <summary>Mask the laser when the pod loses sight of the spot, bring it back when it sees it again.</summary>
    private void UpdateLasers()
    {
        var query = EntityQueryEnumerator<MRJetComponent, MRJetWeaponsComponent>();
        while (query.MoveNext(out var uid, out var jet, out var weapons))
        {
            if (weapons.TgpCamera != null && !MRJetHelpers.HasCrew(jet))
                CloseTgp((uid, weapons));

            if (!weapons.LaserOn)
                continue;

            var ent = (uid, jet, weapons);
            if (!PodWorks(ent))
            {
                LaserOff((uid, weapons));
                foreach (var crew in MRJetHelpers.Crew(jet))
                {
                    _popup.PopupEntity(Loc.GetString("mriya-jet-laser-lost"), crew, crew, PopupType.SmallCaution);
                }

                continue;
            }

            var sees = PodSees(ent, weapons.LaserPosition);
            if (sees == !weapons.LaserMasked)
                continue;

            weapons.LaserMasked = !sees;
            if (sees)
                PlaceSpot(ent);
            else
                RemoveSpot(weapons);

            Dirty(uid, weapons);
        }
    }

    public void LaserOff(Entity<MRJetWeaponsComponent> ent)
    {
        RemoveSpot(ent.Comp);
        if (!ent.Comp.LaserOn)
            return;

        ent.Comp.LaserOn = false;
        ent.Comp.LaserMasked = false;
        Dirty(ent);
    }

    /// <summary>
    /// Pod window: a camera entity on the ground the pilot gets PVS around, so the pod can look far past the screen.
    /// </summary>
    private void OnTgp(MRJetTgpEvent ev, EntitySessionEventArgs args)
    {
        if (!TryGetEntity(ev.Jet, out var jetUid) ||
            !TryComp(jetUid, out MRJetComponent? jet) ||
            !TryComp(jetUid, out MRJetWeaponsComponent? weapons) ||
            !MRJetHelpers.IsCrew(jet, args.SenderSession.AttachedEntity))
        {
            return;
        }

        if (!ev.Open)
        {
            CloseTgp((jetUid.Value, weapons));
            return;
        }

        var xform = Transform(jetUid.Value);
        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var look = ev.Look ??
                   (weapons.TgpCamera is { } current && !TerminatingOrDeleted(current)
                       ? _transform.GetWorldPosition(current)
                       : weapons.LaserOn ? weapons.LaserPosition : pos + rot.ToWorldVec() * 20f);

        var delta = look - pos;
        if (delta.Length() > weapons.TgpRange)
            look = pos + Vector2.Normalize(delta) * weapons.TgpRange;

        var map = new MapCoordinates(look, xform.MapID);
        if (weapons.TgpCamera is not { } camera || TerminatingOrDeleted(camera))
        {
            camera = Spawn(weapons.TgpCameraProto, map);
            _viewSubscriber.AddViewSubscriber(camera, args.SenderSession);
            weapons.TgpCamera = camera;
            Dirty(jetUid.Value, weapons);
        }
        else
        {
            _transform.SetMapCoordinates(camera, map);
        }

        var zoom = Math.Clamp(ev.Zoom, weapons.TgpMinZoom, weapons.TgpMaxZoom);
        _eye.SetZoom(camera, new Vector2(zoom, zoom));
    }

    public void CloseTgp(Entity<MRJetWeaponsComponent> ent)
    {
        if (ent.Comp.TgpCamera is not { } camera)
            return;

        if (!TerminatingOrDeleted(camera))
            QueueDel(camera);

        ent.Comp.TgpCamera = null;
        Dirty(ent);
    }

    #endregion
}