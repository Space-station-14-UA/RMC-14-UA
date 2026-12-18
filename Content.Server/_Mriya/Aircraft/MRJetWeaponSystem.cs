using System.Linq;
using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Pylons: missile items are loaded by hand on the ground (do-after), fired with Space, Q cycles types.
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

    private static readonly TimeSpan ReadyInterval = TimeSpan.FromSeconds(0.25);
    private TimeSpan _nextReady;

    public override void Initialize()
    {
        SubscribeLocalEvent<MRJetWeaponsComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MRJetWeaponsComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MRJetWeaponsComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<MRJetWeaponsComponent, MRJetLoadMissileDoAfterEvent>(OnLoadDoAfter);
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

        args.PushMarkup(Loc.GetString("mriya-jet-countermeasures",
            ("flares", ent.Comp.Flares), ("chaff", ent.Comp.Chaff)));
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

        if (!HasComp<MRMissileItemComponent>(args.Used))
            return;

        args.Handled = true;
        if (!TryComp(ent, out MRJetComponent? jet) || jet.State != MRJetState.Grounded || jet.Speed > 0.5f)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-load-moving"), ent, args.User, PopupType.SmallCaution);
            return;
        }

        if (FreePylon(ent) == null)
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
        if (args.Cancelled || args.Handled || args.Used is not { } used || !HasComp<MRMissileItemComponent>(used))
            return;

        args.Handled = true;
        if (FreePylon(ent) is not { } slot)
            return;

        if (!_container.Insert(used, slot))
            return;

        _audio.PlayPvs(ent.Comp.LoadSound, ent);
        _popup.PopupEntity(Loc.GetString("mriya-jet-load-done", ("missile", used)), ent, args.User);

        if (ent.Comp.Selected == null && MetaData(used).EntityPrototype?.ID is { } loadedId)
            ent.Comp.Selected = new EntProtoId(loadedId);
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

    private ContainerSlot? FreePylon(Entity<MRJetWeaponsComponent> ent)
    {
        foreach (var pylon in ent.Comp.Pylons)
        {
            var slot = _container.EnsureContainer<ContainerSlot>(ent, pylon);
            if (slot.ContainedEntity == null)
                return slot;
        }

        return null;
    }

    private IEnumerable<(EntityUid Uid, MRMissileItemComponent Item, string? Proto)> Loaded(Entity<MRJetWeaponsComponent> ent)
    {
        foreach (var pylon in ent.Comp.Pylons)
        {
            if (!_container.TryGetContainer(ent, pylon, out var container) ||
                container is not ContainerSlot { ContainedEntity: { } item } ||
                !TryComp(item, out MRMissileItemComponent? missile))
            {
                continue;
            }

            yield return (item, missile, MetaData(item).EntityPrototype?.ID);
        }
    }

    private void UpdateSelectedCount(Entity<MRJetWeaponsComponent> ent)
    {
        var selected = ent.Comp.Selected?.Id;
        var count = selected == null ? 0 : Loaded(ent).Count(x => x.Proto == selected);
        if (count == 0)
        {
            // out of this type: switch to whatever is left
            var next = Loaded(ent).Select(x => x.Proto).FirstOrDefault(x => x != null);
            ent.Comp.Selected = next == null ? (EntProtoId?) null : new EntProtoId(next);
            count = next == null ? 0 : Loaded(ent).Count(x => x.Proto == next);
        }

        ent.Comp.SelectedCount = count;
        Dirty(ent);
    }

    #endregion

    #region Controls (called from MRJetSystem input)

    public void CycleWeapon(Entity<MRJetWeaponsComponent> ent)
    {
        var types = Loaded(ent).Select(x => x.Proto).Where(x => x != null).Distinct().ToList();
        if (types.Count == 0)
        {
            ent.Comp.Selected = null;
            UpdateSelectedCount(ent);
            return;
        }

        var index = ent.Comp.Selected is { } selected ? types.IndexOf(selected.Id) : -1;
        ent.Comp.Selected = new EntProtoId(types[(index + 1) % types.Count]!);
        UpdateSelectedCount(ent);
    }

    public void Fire(Entity<MRJetComponent, MRJetWeaponsComponent> ent)
    {
        var (uid, jet, weapons) = ent;
        if (jet.State != MRJetState.Airborne || jet.Pilot is not { } pilot)
            return;

        var selected = weapons.Selected?.Id;
        var loaded = Loaded((uid, weapons)).FirstOrDefault(x => x.Proto == selected && selected != null);
        if (loaded.Item == null)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-fire-empty"), pilot, pilot, PopupType.SmallCaution);
            return;
        }

        if (!TryGetMissile(loaded.Item.Missile, out var missile))
            return;

        if (!TryGetLaunchTarget((uid, jet), missile, out var target, out var reason))
        {
            _popup.PopupEntity(Loc.GetString(reason), pilot, pilot, PopupType.SmallCaution);
            return;
        }

        Del(loaded.Uid);
        _missile.Launch(loaded.Item.Missile, (uid, jet), target);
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
        var now = _timing.CurTime;
        if (now < _nextReady)
            return;

        _nextReady = now + ReadyInterval;
        var query = EntityQueryEnumerator<MRJetComponent, MRJetWeaponsComponent>();
        while (query.MoveNext(out var uid, out var jet, out var weapons))
        {
            var ready = false;
            if (jet.Pilot != null &&
                jet.State == MRJetState.Airborne &&
                weapons.Selected is { } selected &&
                _prototype.TryIndex(selected, out var itemProto) &&
                itemProto.TryGetComponent(out MRMissileItemComponent? item, _compFactory) &&
                TryGetMissile(item.Missile, out var missile))
            {
                ready = TryGetLaunchTarget((uid, jet), missile, out var target, out _) &&
                        (missile.Seeker != MRMissileSeeker.Active || target != null);
            }

            if (ready == weapons.Ready)
                continue;

            weapons.Ready = ready;
            Dirty(uid, weapons);
        }
    }

    #endregion
}