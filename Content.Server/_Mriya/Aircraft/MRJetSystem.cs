using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mriya.Aircraft;
using Content.Shared._RMC14.ParaDrop;
using Content.Shared.Audio;
using Content.Shared.Body.Systems;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Whitelist;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Content.Shared._RMC14.Atmos;
using Content.Shared._RMC14.Weapons.Ranged.IFF;
using System.Linq;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Content.Shared._RMC14.Explosion;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Jet flight. The canopy (child entity) is a seat: buckle in to fly, unbuckle on the ground to get out,
/// unbuckle in the air to eject (RMC paradrop). Throttle, pitch and turn come from the pilot's keys.
/// The jet is moved by setting its position every tick (no physics while flying), so it ignores everything
/// on the ground once airborne; the buckled pilot rides along. On the ground it's a static body.
/// </summary>
public sealed partial class MRJetSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedPhysicsSystem _physics = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly SharedEyeSystem _eye = default!;
    [Dependency] private readonly SharedContentEyeSystem _contentEye = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedAmbientSoundSystem _ambient = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly SharedParaDropSystem _paraDrop = default!;
    [Dependency] private readonly ExplosionSystem _explosion = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly EntityWhitelistSystem _whitelist = default!;
    [Dependency] private readonly SharedRMCFlammableSystem _flammable = default!;
    [Dependency] private readonly MRJetRadarSystem _radar = default!;
    [Dependency] private readonly GunIFFSystem _iff = default!;
    [Dependency] private readonly MRJetWeaponsSystem _weapons = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;

    private readonly List<EntityUid> _toDrop = new();

    /// <summary>Throttle lost per second with nobody (alive) at the controls.</summary>
    private const float UnmannedThrottleDecay = 0.1f;

    private static readonly TimeSpan CollisionCooldown = TimeSpan.FromSeconds(2);

    private readonly List<Entity<MRJetComponent, TransformComponent>> _airborne = new();
    private readonly List<EntityUid> _toCrash = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<MRJetComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MRJetComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MRJetComponent, BeforeDamageChangedEvent>(OnJetBeforeDamage);
        SubscribeLocalEvent<MRJetComponent, EntityTerminatingEvent>(OnTerminating);

        SubscribeLocalEvent<MRJetCanopyComponent, StrapAttemptEvent>(OnStrapAttempt);
        SubscribeLocalEvent<MRJetCanopyComponent, StrappedEvent>(OnStrapped);
        SubscribeLocalEvent<MRJetCanopyComponent, UnstrappedEvent>(OnUnstrapped);

        SubscribeLocalEvent<MRJetPilotComponent, BeforeDamageChangedEvent>(OnPilotBeforeDamage);
        SubscribeLocalEvent<MRJetPilotComponent, GettingAttackedAttemptEvent>(OnPilotAttacked);

        SubscribeNetworkEvent<MRJetInputEvent>(OnInput);
        SubscribeLocalEvent<MRJetPilotComponent, BeforeExplosionRecievedEvent>(OnPilotBeforeExplosion);

        InitializeDamage();
    }

    private void OnMapInit(Entity<MRJetComponent> ent, ref MapInitEvent args)
    {
        InitParts(ent.Comp);
        Dirty(ent);
        SetGrounded(ent, true);
        UpdateBand(ent, force: true);

        if (ent.Comp.Canopy is not { } canopyProto || ent.Comp.CanopyEntity != null)
            return;

        var canopy = SpawnAttachedTo(canopyProto, new EntityCoordinates(ent, ent.Comp.CanopyOffset));
        var canopyComp = EnsureComp<MRJetCanopyComponent>(canopy);
        canopyComp.Jet = ent;
        Dirty(canopy, canopyComp);

        ent.Comp.CanopyEntity = canopy;
        Dirty(ent);
    }

    private void OnExamined(Entity<MRJetComponent> ent, ref ExaminedEvent args)
    {
        if (ent.Comp.EngineFailed)
            args.PushMarkup(Loc.GetString("mriya-jet-examine-engine"));

        if (ent.Comp.FuselageBroken)
            args.PushMarkup(Loc.GetString("mriya-jet-examine-fuselage"));

        foreach (var part in ent.Comp.PartMaxHealth.Keys)
        {
            var ratio = MRJetHelpers.PartRatio(ent.Comp, part);
            if (ratio < 1f)
                args.PushMarkup(Loc.GetString("mriya-jet-examine-part", ("part", PartName(part)), ("percent", (int) MathF.Round(ratio * 100))));
        }
    }

    /// <summary>
    /// The pilot sits on the canopy, a child of the jet: get them off before the jet (and its children) go.
    /// </summary>
    private void OnTerminating(Entity<MRJetComponent> ent, ref EntityTerminatingEvent args)
    {
        foreach (var crew in MRJetHelpers.Crew(ent.Comp).ToList())
        {
            ReleaseCrew(ent, crew);
            _buckle.Unbuckle((crew, null), null);
        }
        DropLoose(ent);
    }

    #region Pseudo z-level

    /// <summary>
    /// A flying jet and its pilot are on another "z-level": nothing on the ground (explosions included) touches them.
    /// </summary>
    private void OnJetBeforeDamage(Entity<MRJetComponent> ent, ref BeforeDamageChangedEvent args)
    {
        // high enough: on another "z-level", nothing from the ground reaches it
        if (ent.Comp.State == MRJetState.Airborne && ent.Comp.Altitude >= ent.Comp.GroundHitAltitude)
            args.Cancelled = true;
    }

    private void OnPilotBeforeDamage(Entity<MRJetPilotComponent> ent, ref BeforeDamageChangedEvent args)
    {
        if (IsFlying(ent) && !_pilotDamageAllowed)
            args.Cancelled = true;
    }

    private void OnPilotAttacked(Entity<MRJetPilotComponent> ent, ref GettingAttackedAttemptEvent args)
    {
        if (IsFlying(ent))
            args.Cancelled = true;
    }

    private bool IsFlying(Entity<MRJetPilotComponent> pilot)
    {
        return TryComp(pilot.Comp.Jet, out MRJetComponent? jet) && jet.State == MRJetState.Airborne;
    }

    /// <summary>
    /// RMC's explosion reactions (stun, knockback, gib) read this damage. Zero it for a flying crew:
    /// a low blast hits the plane (HitJet), not the people inside.
    /// </summary>
    private void OnPilotBeforeExplosion(Entity<MRJetPilotComponent> ent, ref BeforeExplosionRecievedEvent args)
    {
        if (IsFlying(ent))
            args.Damage = new DamageSpecifier();
    }

    #endregion

    #region Seat

    private void OnStrapAttempt(Entity<MRJetCanopyComponent> ent, ref StrapAttemptEvent args)
    {
        if (args.Cancelled || !TryComp(ent.Comp.Jet, out MRJetComponent? jet))
            return;

        LocId? reason = null;
        if (jet.State != MRJetState.Grounded || jet.Speed > 0.5f)
            reason = "mriya-jet-board-moving";
        else if (jet.Pilot != null && (!jet.HasWso || jet.Wso != null))
            reason = "mriya-jet-board-occupied";
        else if (jet.PilotWhitelist is { } whitelist && _whitelist.IsWhitelistFail(whitelist, args.Buckle))
            reason = "mriya-jet-board-cant";

        if (reason == null)
            return;

        args.Cancelled = true;
        if (args.Popup && args.User is { } user)
            _popup.PopupEntity(Loc.GetString(reason.Value), ent, user);
    }

    private void OnStrapped(Entity<MRJetCanopyComponent> ent, ref StrappedEvent args)
    {
        if (!TryComp(ent.Comp.Jet, out MRJetComponent? jet))
            return;

        var who = args.Buckle.Owner;
        var seat = jet.Pilot == null ? MRJetSeat.Pilot : MRJetSeat.Wso;
        if (seat == MRJetSeat.Pilot)
        {
            jet.Pilot = who;
            jet.Buttons = MRJetButtons.None;
        }
        else
        {
            jet.Wso = who;
            jet.WsoButtons = MRJetButtons.None;
        }

        Dirty(ent.Comp.Jet, jet);

        var crewComp = EnsureComp<MRJetPilotComponent>(who);
        crewComp.Jet = ent.Comp.Jet;
        crewComp.Seat = seat;

        // Static while seated: explosions and other throws skip static bodies, so nothing pushes them off the seat
        // (a forced unbuckle in the air would count as an ejection)
        if (TryComp(who, out PhysicsComponent? body))
        {
            crewComp.PreviousBodyType = body.BodyType;
            _physics.SetBodyType(who, BodyType.Static, body: body);
        }

        Dirty(who, crewComp);

        // sits inside the fuselage: no bumping into it
        _physics.SetCanCollide(who, false);

        if (TryComp(who, out EyeComponent? eye))
        {
            if (seat == MRJetSeat.Pilot)
                jet.PilotHadFov = eye.DrawFov;
            else
                jet.WsoHadFov = eye.DrawFov;
        }

        _contentEye.SetZoom(who, MRJetHelpers.GetZoom(jet, MRJetHelpers.GetBand(jet)), ignoreLimits: true);
        _popup.PopupEntity(Loc.GetString(seat == MRJetSeat.Pilot ? "mriya-jet-seat-pilot" : "mriya-jet-seat-wso"), who, who);

        // IFF transponder: the pilot's faction, or the WSO's if nobody set it yet
        if (TryComp(ent.Comp.Jet, out MRJetRadarComponent? radar) &&
            (seat == MRJetSeat.Pilot || radar.IffFaction == null) &&
            _iff.TryGetFaction(who, out var faction))
        {
            radar.IffFaction = faction;
            Dirty(ent.Comp.Jet, radar);
        }
    }

    /// <summary>
    /// Every way out ends here. In the air (and not because of a crash) that's an ejection.
    /// </summary>
    private void OnUnstrapped(Entity<MRJetCanopyComponent> ent, ref UnstrappedEvent args)
    {
        var who = args.Buckle.Owner;
        if (!TryComp(ent.Comp.Jet, out MRJetComponent? jet) || !MRJetHelpers.IsCrew(jet, who))
            return;

        var eject = jet.State == MRJetState.Airborne;
        ReleaseCrew((ent.Comp.Jet, jet), who);

        if (TerminatingOrDeleted(who))
            return;

        // unbuckling leaves them parented to the canopy: put them back on the ground
        _transform.AttachToGridOrMap(who);

        if (!eject)
            return;

        var coords = Transform(ent.Comp.Jet).Coordinates;
        _audio.PlayPvs(jet.EjectSound, coords);
        _popup.PopupEntity(Loc.GetString("mriya-jet-ejected"), who, who, PopupType.LargeCaution);
        _paraDrop.DoParaDrop(who, coords, 1.5f, 4f, null, dropScatter: 2);
    }

    /// <summary>Undo everything boarding did for one seat. Cleared first, so a following unbuckle doesn't eject.</summary>
    private void ReleaseCrew(Entity<MRJetComponent> jet, EntityUid who)
    {
        bool hadFov;
        if (jet.Comp.Pilot == who)
        {
            jet.Comp.Pilot = null;
            jet.Comp.Buttons = MRJetButtons.None;
            hadFov = jet.Comp.PilotHadFov;
        }
        else if (jet.Comp.Wso == who)
        {
            jet.Comp.Wso = null;
            jet.Comp.WsoButtons = MRJetButtons.None;
            hadFov = jet.Comp.WsoHadFov;
        }
        else
        {
            return;
        }

        Dirty(jet);
        if (TerminatingOrDeleted(who))
            return;

        if (TryComp(who, out MRJetPilotComponent? crewComp) && TryComp(who, out PhysicsComponent? body))
            _physics.SetBodyType(who, crewComp.PreviousBodyType, body: body);

        RemComp<MRJetPilotComponent>(who);
        _physics.SetCanCollide(who, true);
        _contentEye.ResetZoom(who);

        if (TryComp(who, out EyeComponent? eye))
            _eye.SetDrawFov(who, hadFov, eye);
    }

    private void OnInput(MRJetInputEvent ev, EntitySessionEventArgs args)
    {
        if (!TryGetEntity(ev.Jet, out var jetUid) ||
            !TryComp(jetUid, out MRJetComponent? jet) ||
            args.SenderSession.AttachedEntity is not { } sender ||
            !MRJetHelpers.IsCrew(jet, sender))
        {
            return;
        }

        var seat = sender == jet.Pilot ? MRJetSeat.Pilot : MRJetSeat.Wso;
        var previous = seat == MRJetSeat.Pilot ? jet.Buttons : jet.WsoButtons;
        var buttons = ev.Buttons & MRJetHelpers.AllowedButtons(jet, seat);
        var pressed = buttons & ~previous;
        var uid = jetUid.Value;

        // toggles fire on key press, not hold
        if ((pressed & MRJetButtons.Airbrake) != 0)
            ToggleAirbrake((uid, jet));

        if ((pressed & MRJetButtons.AutoLevel) != 0)
        {
            jet.AutoLevel = !jet.AutoLevel;
            Dirty(uid, jet);
        }

        if ((pressed & MRJetButtons.AltitudeHold) != 0)
            ToggleAltitudeHold((uid, jet));

        if ((pressed & MRJetButtons.Engine) != 0)
            ToggleEngine((uid, jet));

        if (TryComp(uid, out MRJetRadarComponent? radar))
        {
            var r = (uid, radar);
            if ((pressed & MRJetButtons.Radar) != 0)
                _radar.Toggle(r);
            if ((pressed & MRJetButtons.RadarMode) != 0)
                _radar.CycleMode(r);
            if ((pressed & MRJetButtons.RadarLock) != 0)
                _radar.LockNext(r);
            if ((pressed & MRJetButtons.RadarUnlock) != 0)
                _radar.Unlock(r);
        }

        if (TryComp(uid, out MRJetWeaponsComponent? weapons))
        {
            if ((pressed & MRJetButtons.WeaponCycle) != 0)
                _weapons.CycleWeapon((uid, weapons), includeGun: jet.Wso == null);

            // pylons: the WSO, or the pilot flying alone (with a WSO the pilot's trigger is the gun)
            if ((pressed & MRJetButtons.Fire) != 0 && (seat == MRJetSeat.Wso || jet.Wso == null))
                _weapons.Fire((uid, jet, weapons), sender);

            if ((pressed & MRJetButtons.Flare) != 0)
                _weapons.Release((uid, jet, weapons), MRDecoyKind.Flare);
            if ((pressed & MRJetButtons.Chaff) != 0)
                _weapons.Release((uid, jet, weapons), MRDecoyKind.Chaff);
        }

        if (seat == MRJetSeat.Pilot)
            jet.Buttons = buttons;
        else
            jet.WsoButtons = buttons;
    }

    /// <summary>
    /// Buckling parents people to the canopy (a child of the jet), and unbuckling leaves them there,
    /// so they'd ride along. Anything loose on the jet or canopy goes back onto the ground.
    /// Kept: the canopy, the crew, pylon contents, the jet's own sounds.
    /// </summary>
    private void DropLoose(Entity<MRJetComponent> jet)
    {
        DropChildren(jet.Owner, jet.Comp);
        if (jet.Comp.CanopyEntity is { } canopy && !TerminatingOrDeleted(canopy))
            DropChildren(canopy, jet.Comp);
    }

    private void DropChildren(EntityUid parent, MRJetComponent jet)
    {
        _toDrop.Clear();
        var children = Transform(parent).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (child == jet.CanopyEntity ||
                MRJetHelpers.IsCrew(jet, child) ||
                _container.IsEntityInContainer(child) ||
                HasComp<AudioComponent>(child))
            {
                continue;
            }

            _toDrop.Add(child);
        }

        foreach (var uid in _toDrop)
        {
            _transform.AttachToGridOrMap(uid);
        }
    }

    #endregion

    #region Flight

    public override void Update(float frameTime)
    {
        _airborne.Clear();
        _toCrash.Clear();

        var query = EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var xform))
        {
            if (jet.Crashed)
                continue;
            if (xform.MapUid == null)
                continue;

            if (Fly((uid, jet, xform), frameTime))
                _toCrash.Add(uid);
            else if (jet.State == MRJetState.Airborne)
                _airborne.Add((uid, jet, xform));
        }

        CheckCollisions();

        foreach (var crashed in _toCrash)
        {
            if (TryComp(crashed, out MRJetComponent? jet))
                Crash((crashed, jet), groundExplosion: true);
        }
    }

    /// <returns>True if it crashed into the ground this tick.</returns>
    private bool Fly(Entity<MRJetComponent, TransformComponent> ent, float dt)
    {
        var (uid, jet, xform) = ent;
        var pilotAlive = jet.Pilot is { } pilot && !_mobState.IsIncapacitated(pilot);
        var buttons = pilotAlive ? jet.Buttons : MRJetButtons.None;
        var airborne = jet.State == MRJetState.Airborne;

        if (jet.EngineState == MRJetEngineState.Starting && _timing.CurTime >= jet.EngineReadyAt)
        {
            jet.EngineState = MRJetEngineState.Running;
            jet.StartupStream = null;
            Dirty(uid, jet);
        }

        UpdateFuel((uid, jet), dt);
        var engine = MRJetHelpers.EngineWorking(jet);

        // throttle
        var throttle = jet.Throttle;
        if ((buttons & MRJetButtons.ThrottleUp) != 0)
            throttle += jet.ThrottleRate * dt;
        if ((buttons & MRJetButtons.ThrottleDown) != 0)
            throttle -= jet.ThrottleRate * dt;
        if (!pilotAlive)
            throttle -= UnmannedThrottleDecay * dt;

        throttle = Math.Clamp(throttle, 0f, 1f);

        jet.Throttle = throttle;

        UpdateAfterburner((uid, jet));

        // speed
        var maxSpeed = jet.AirbrakeOpen ? jet.MaxSpeed * jet.AirbrakeSpeedFactor : jet.MaxSpeed;
        var drag = jet.AirbrakeOpen ? jet.Drag + jet.AirbrakeDrag : jet.Drag;
        var target = !engine ? 0f : throttle * maxSpeed * MRJetHelpers.EngineThrust(jet);
        jet.Speed = jet.Speed < target
            ? MathF.Min(target, jet.Speed + jet.Acceleration * dt)
            : MathF.Max(target, jet.Speed - drag * dt);

        // heading: SS14 angles are counter-clockwise, so left is +
        var oldHeading = _transform.GetWorldRotation(xform);
        var heading = oldHeading;
        if (jet.FuselageBroken && airborne)
        {
            heading += Angle.FromDegrees(jet.SpinRate * dt);
        }
        else
        {
            var turnTarget = ((buttons & MRJetButtons.Left) != 0 ? 1f : 0f) - ((buttons & MRJetButtons.Right) != 0 ? 1f : 0f);
            jet.TurnInput = Ramp(jet.TurnInput, turnTarget, jet.InputRampUp, jet.InputRampDown, dt);
            var turn = jet.TurnInput;
            var rate = (airborne
                ? jet.TurnRate
                : jet.TaxiTurnRate * MathF.Min(1f, jet.Speed / 2f)) * MRJetHelpers.SteeringFactor(jet);
            heading += Angle.FromDegrees(turn * rate * dt);
        }

        // altitude
        var pitchKeys = ((buttons & MRJetButtons.PitchUp) != 0 ? 1f : 0f) - ((buttons & MRJetButtons.PitchDown) != 0 ? 1f : 0f);
        if (jet.AltitudeHold && airborne)
        {
            // autopilot flies the nose, W/S move the target
            jet.TargetAltitude = Math.Clamp(jet.TargetAltitude + pitchKeys * jet.TargetAltitudeRate * dt,
                jet.AltitudeHoldMin, jet.MaxAltitude);
            var hold = Math.Clamp((jet.TargetAltitude - jet.Altitude) * jet.AltitudeHoldGain, -1f, 1f);
            jet.PitchInput = Ramp(jet.PitchInput, hold, jet.InputRampUp, jet.InputRampDown, dt);
        }
        else if (pitchKeys != 0f || jet.AutoLevel || !airborne)
        {
            jet.PitchInput = Ramp(jet.PitchInput, pitchKeys, jet.InputRampUp, jet.InputRampDown, dt);
        }
        // else: auto-level off and keys released, the nose stays where it was

        var pitch = jet.PitchInput;
        if (airborne && pitch < 0f)
            pitch *= MRJetHelpers.LandingPitchFactor(jet);
        if (airborne)
        {
            var lift = jet.Speed / jet.MaxSpeed;
            var vs = jet.FuselageBroken ? -jet.SpinSink : pitch * jet.ClimbRate * lift;

            if (jet.Speed < jet.StallSpeed)
                vs = MathF.Min(vs, 0f) - jet.StallSink * (1f - jet.Speed / jet.StallSpeed);

            if (!engine)
                vs -= jet.GlideSink;

            jet.VerticalSpeed = vs;
            jet.Altitude = MathF.Min(jet.MaxAltitude, jet.Altitude + vs * dt);
        }
        else
        {
            jet.VerticalSpeed = 0;
            if (pitch > 0 && jet.Speed >= jet.TakeoffSpeed && engine)
            {
                jet.State = MRJetState.Airborne;
                jet.Altitude = 1f;
                SetGrounded((uid, jet), false);
                airborne = true;
            }
        }

        // move
        var moved = false;
        if (jet.Speed > 0.001f)
        {
            var pos = _transform.GetMapCoordinates(uid, xform);
            var next = pos.Offset(heading.ToWorldVec() * jet.Speed * dt);

            if (!airborne && IsBlocked(next, jet.FootprintRadius))
            {
                if (jet.Speed >= jet.TaxiCrashSpeed)
                    return true;

                jet.Speed = 0;
            }
            else
            {
                _transform.SetMapCoordinates((uid, xform), next);
                moved = true;
            }
        }

        if (!heading.EqualsApprox(oldHeading))
            _transform.SetWorldRotation(uid, heading);

        // touchdown
        if (airborne && jet.Altitude <= 0f)
        {
            jet.Altitude = 0;
            if (jet.Speed > jet.LandingMaxSpeed ||
                jet.VerticalSpeed < -jet.LandingMaxSink ||
                jet.FuselageBroken ||
                IsBlocked(_transform.GetMapCoordinates(uid, xform), jet.FootprintRadius))
            {
                return true;
            }

            jet.State = MRJetState.Grounded;
            jet.AltitudeHold = false;
            jet.VerticalSpeed = 0;
            SetGrounded((uid, jet), true);
        }

        UpdateBand((uid, jet));

        if (moved || airborne || throttle > 0 || jet.Speed > 0)
            Dirty(uid, jet);

        return false;
    }

    /// <summary>
    /// Ground: a static body that blocks mobs and can be shot; air: no collision at all.
    /// The pilot's FOV is off while flying (walls don't block the view from above).
    /// </summary>
    private void SetGrounded(Entity<MRJetComponent> jet, bool grounded)
    {
        if (!grounded)
            DropLoose(jet);
        if (TryComp(jet, out PhysicsComponent? physics))
        {
            _physics.SetBodyType(jet, BodyType.Static, body: physics);
            _physics.SetLinearVelocity(jet, Vector2.Zero, body: physics);
            _physics.SetCanCollide(jet, grounded, body: physics);
        }

        if (jet.Comp.Pilot is { } pilot && TryComp(pilot, out EyeComponent? eye))
            _eye.SetDrawFov(pilot, grounded && jet.Comp.PilotHadFov, eye);

        if (jet.Comp.Wso is { } wso && TryComp(wso, out EyeComponent? wsoEye))
            _eye.SetDrawFov(wso, grounded && jet.Comp.WsoHadFov, wsoEye);
    }

    /// <summary>
    /// Space, a missing tile or a hard anchored thing (wall, window, structure) under the footprint.
    /// </summary>
    private bool IsBlocked(MapCoordinates coords, float r)
    {
        if (!_map.TryFindGridAt(coords, out var gridUid, out var grid))
            return true;

        var area = Box2.CenteredAround(coords.Position, new Vector2(r * 2, r * 2));
        var tiles = _map.GetTilesIntersecting(gridUid, grid, area, ignoreEmpty: false);
        while (tiles.MoveNext(out var tile))
        {
            if (tile.Tile.IsEmpty)
                return true;

            var anchored = _map.GetAnchoredEntitiesEnumerator(gridUid, grid, tile.GridIndices);
            while (anchored.MoveNext(out var anchoredUid))
            {
                if (TryComp(anchoredUid, out PhysicsComponent? body) &&
                    body.CanCollide &&
                    body.Hard &&
                    (body.CollisionLayer & (int) CollisionGroup.Impassable) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ToggleAltitudeHold(Entity<MRJetComponent> jet)
    {
        if (jet.Comp.AltitudeHold)
        {
            jet.Comp.AltitudeHold = false;
        }
        else if (jet.Comp.State == MRJetState.Airborne)
        {
            jet.Comp.AltitudeHold = true;
            jet.Comp.TargetAltitude = MathF.Max(jet.Comp.Altitude, jet.Comp.AltitudeHoldMin);
        }

        Dirty(jet);
    }

    private void ToggleAirbrake(Entity<MRJetComponent> jet)
    {
        jet.Comp.AirbrakeOpen = !jet.Comp.AirbrakeOpen;
        Dirty(jet);
        _audio.PlayPvs(jet.Comp.AirbrakeSound, jet);
    }

    private void ToggleEngine(Entity<MRJetComponent> jet)
    {
        var c = jet.Comp;
        if (c.EngineState != MRJetEngineState.Off)
        {
            StopEngine(jet);
            return;
        }

        if (c.EngineFailed)
        {
            PilotPopup(jet, "mriya-jet-engine-dead");
            return;
        }

        if (c.FuelFraction <= 0f)
        {
            PilotPopup(jet, "mriya-jet-no-fuel");
            return;
        }

        c.EngineState = MRJetEngineState.Starting;
        c.EngineReadyAt = _timing.CurTime + c.StartupTime;
        c.StartupStream = _audio.PlayPvs(c.StartupSound, jet)?.Entity;
        Dirty(jet);
    }

    private void StopEngine(Entity<MRJetComponent> jet)
    {
        var c = jet.Comp;
        c.EngineState = MRJetEngineState.Off;
        c.StartupStream = _audio.Stop(c.StartupStream);
        c.AfterburnerStream = _audio.Stop(c.AfterburnerStream);
        Dirty(jet);
        UpdateBand(jet, force: true);
    }

    private void UpdateAfterburner(Entity<MRJetComponent> jet)
    {
        var c = jet.Comp;
        var band = MRJetHelpers.GetBand(c);
        var want = c.AfterburnerSound != null &&
                   MRJetHelpers.EngineWorking(c) &&
                   c.Throttle >= c.AfterburnerThreshold &&
                   band != MRAltitudeBand.High;

        var playing = c.AfterburnerStream is { } stream && Exists(stream);
        if (want == playing)
            return;

        if (!want)
        {
            c.AfterburnerStream = _audio.Stop(c.AfterburnerStream);
            return;
        }

        var range = band switch
        {
            MRAltitudeBand.Ground => c.GroundSoundRange,
            MRAltitudeBand.Low => c.LowSoundRange,
            _ => c.MidSoundRange,
        };
        var volume = band == MRAltitudeBand.Mid ? c.MidSoundVolume : 0f;
        var audioParams = c.AfterburnerSound!.Params.WithLoop(true).WithMaxDistance(range).WithVolume(volume);
        c.AfterburnerStream = _audio.PlayPvs(c.AfterburnerSound, jet, audioParams)?.Entity;
    }

    #endregion

    #region Band: sound + pilot zoom

    /// <summary>
    /// On a band change: outside engine sound (ground / low loud, mid distant, high silent, off with the engine off)
    /// and the pilot's zoom (higher = the ground looks smaller).
    /// </summary>
    private void UpdateBand(Entity<MRJetComponent> jet, bool force = false)
    {
        var band = MRJetHelpers.GetBand(jet.Comp);
        var engineOn = MRJetHelpers.EngineWorking(jet.Comp);
        if (!force && band == jet.Comp.LastBand && engineOn == jet.Comp.LastEngineOn)
            return;

        var bandChanged = band != jet.Comp.LastBand;
        jet.Comp.LastBand = band;
        jet.Comp.LastEngineOn = engineOn;

        if (bandChanged)
            jet.Comp.AfterburnerStream = _audio.Stop(jet.Comp.AfterburnerStream);

        if (bandChanged)
        {
            foreach (var crew in MRJetHelpers.Crew(jet.Comp))
            {
                _contentEye.SetZoom(crew, MRJetHelpers.GetZoom(jet.Comp, band), ignoreLimits: true);
            }
        }

        if (!HasComp<AmbientSoundComponent>(jet))
            return;

        var (on, range, volume) = band switch
        {
            MRAltitudeBand.Ground => (engineOn, jet.Comp.GroundSoundRange, 0f),
            MRAltitudeBand.Low => (engineOn, jet.Comp.LowSoundRange, 0f),
            MRAltitudeBand.Mid => (engineOn, jet.Comp.MidSoundRange, jet.Comp.MidSoundVolume),
            _ => (false, 0f, 0f),
        };

        _ambient.SetAmbience(jet, on);
        if (on)
        {
            _ambient.SetRange(jet, range);
            _ambient.SetVolume(jet, volume);
        }
    }

    #endregion

    #region Crashes

    /// <summary>
    /// Airborne jets within CollisionRadius tiles and CollisionAltitude meters hit each other:
    /// each rolls instant explosion / engine failure / broken fuselage.
    /// </summary>
    private void CheckCollisions()
    {
        var now = _timing.CurTime;
        for (var i = 0; i < _airborne.Count; i++)
        {
            for (var j = i + 1; j < _airborne.Count; j++)
            {
                var a = _airborne[i];
                var b = _airborne[j];
                if (a.Comp2.MapID != b.Comp2.MapID ||
                    now < a.Comp1.NextCollision ||
                    now < b.Comp1.NextCollision ||
                    MathF.Abs(a.Comp1.Altitude - b.Comp1.Altitude) > MathF.Max(a.Comp1.CollisionAltitude, b.Comp1.CollisionAltitude))
                {
                    continue;
                }

                var distance = (_transform.GetWorldPosition(a.Comp2) - _transform.GetWorldPosition(b.Comp2)).Length();
                if (distance > MathF.Max(a.Comp1.CollisionRadius, b.Comp1.CollisionRadius))
                    continue;

                a.Comp1.NextCollision = now + CollisionCooldown;
                b.Comp1.NextCollision = now + CollisionCooldown;
                _audio.PlayPvs(a.Comp1.CollisionSound, a.Owner);

                RollCollision((a.Owner, a.Comp1));
                RollCollision((b.Owner, b.Comp1));
            }
        }
    }

    private void RollCollision(Entity<MRJetComponent> jet)
    {
        var c = jet.Comp;
        var total = Math.Max(1, c.CollisionExplodeWeight + c.CollisionEngineWeight + c.CollisionFuselageWeight);
        var roll = _random.Next(total);

        if (roll < c.CollisionExplodeWeight)
        {
            // debris only reaches the ground from low altitude
            Crash(jet, groundExplosion: MRJetHelpers.GetBand(c) == MRAltitudeBand.Low);
            return;
        }

        if (roll < c.CollisionExplodeWeight + c.CollisionEngineWeight)
            DamagePart(jet, MRJetPart.Engine, float.MaxValue);
        else
            DamagePart(jet, MRJetPart.Fuselage, MathF.Max(0.01f, c.PartHealth.GetValueOrDefault(MRJetPart.Fuselage)));
    }

    private void PilotPopup(Entity<MRJetComponent> jet, string message)
    {
        foreach (var crew in MRJetHelpers.Crew(jet.Comp))
        {
            _popup.PopupEntity(Loc.GetString(message), crew, crew, PopupType.LargeCaution);
        }
    }

    /// <summary>
    /// Kills the pilot (gibbed), blows up on the ground if asked, leaves a wreck, deletes the jet.
    /// </summary>
    private void Crash(Entity<MRJetComponent> jet, bool groundExplosion)
    {
        if (jet.Comp.Crashed)
            return;

        jet.Comp.Crashed = true;

        var coords = _transform.GetMapCoordinates(jet);
        var heading = _transform.GetWorldRotation(jet);

        // released first: the unbuckle below must not count as an ejection
        foreach (var crew in MRJetHelpers.Crew(jet.Comp).ToList())
        {
            ReleaseCrew(jet, crew);
            _buckle.Unbuckle((crew, null), null);
            _body.GibBody(crew);
        }

        _audio.PlayPvs(jet.Comp.CrashSound, Transform(jet).Coordinates);

        if (groundExplosion)
        {
            for (var i = 0; i < jet.Comp.CrashFireCount; i++)
            {
                var spot = coords.Offset(_random.NextVector2(jet.Comp.CrashFireRadius));
                if (!_map.TryFindGridAt(spot, out var gridUid, out var grid))
                    continue;

                var tile = _map.TileIndicesFor(gridUid, grid, spot);
                var spotCoords = _map.GridTileToLocal(gridUid, grid, tile);
                _flammable.SpawnFireDiamond(jet.Comp.CrashFire, spotCoords, jet.Comp.CrashFireRange,
                    jet.Comp.CrashFireIntensity, jet.Comp.CrashFireDuration);
            }

            _explosion.QueueExplosion(coords,
                jet.Comp.CrashExplosion,
                jet.Comp.CrashIntensity,
                jet.Comp.CrashSlope,
                jet.Comp.CrashMaxTileIntensity,
                cause: jet,
                tileBreakScale: jet.Comp.CrashTileBreakScale,
                canCreateVacuum: false);

            if (jet.Comp.Wreck is { } wreck)
            {
                var wreckUid = Spawn(wreck, coords);
                _transform.SetWorldRotation(wreckUid, heading);
            }
        }

        QueueDel(jet);
    }

    #endregion
    
    #region Helpers

    private static float Ramp(float current, float target, float up, float down, float dt)
    {
        // letting go or reversing uses the faster return rate
        var rate = target == 0f || MathF.Sign(target) != MathF.Sign(current) ? down : up;
        return MathF.Abs(target - current) <= rate * dt
            ? target
            : current + MathF.Sign(target - current) * rate * dt;
    }

    #endregion
}