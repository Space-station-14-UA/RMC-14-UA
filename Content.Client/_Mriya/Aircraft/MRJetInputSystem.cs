using Content.Shared._Mriya.Aircraft;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Shared.Timing;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;
using Content.Client._RMC14.Mobs;
using Content.Shared._RMC14.Input;
using Content.Shared.Input;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using System.Numerics;
using Content.Client.Construction;
using Content.Shared.Input;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Movement.Systems;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// While the local player sits in a jet: reads the keys directly and sends them when they change.
/// Shift / Ctrl = throttle up / down, W / S = nose up / down, A / D = turn.
/// Read as raw keys so no keybinds (upstream files) are needed; not read while typing in chat or a UI.
/// </summary>
public sealed class MRJetInputSystem : EntitySystem
{
    [Dependency] private readonly IInputManager _input = default!;
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IUserInterfaceManager _ui = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IEyeManager _eye = default!;
    [Dependency] private readonly MRJetTgpSystem _tgp = default!;

    private bool _tgpHeld;

    /// <summary>CCIP pipper on the HUD, toggled with V.</summary>
    public bool ShowCcip;

    private bool _ccipHeld;
    private bool _laserHeld;

    /// <summary>Resend now and then in case a message got lost.</summary>
    private static readonly TimeSpan Resend = TimeSpan.FromSeconds(1);

    private EntityUid? _jet;
    private MRJetButtons _sent;
    private TimeSpan _nextResend;

    /// <summary>Controls panel on the HUD, toggled with F4.</summary>
    public bool ShowControls;

    private bool _helpHeld;

    public override void Initialize()
    {
        base.Initialize();

        var builder = CommandBinds.Builder
            .BindBefore(CMKeyFunctions.RMCResist, new BlockWhilePiloting(this), typeof(RMCResistKeybindSystem))
            .BindBefore(ContentKeyFunctions.OpenCraftingMenu, new BlockWhilePiloting(this), typeof(ConstructionSystem))
            .BindBefore(ContentKeyFunctions.OpenBackpack, new BlockWhilePiloting(this), typeof(SharedStorageSystem))
            .BindBefore(EngineKeyFunctions.MoveUp, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.MoveDown, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.MoveLeft, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.MoveRight, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.CameraRotateLeft, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.CameraRotateRight, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .BindBefore(EngineKeyFunctions.CameraReset, new BlockWhilePiloting(this), typeof(SharedMoverController))
            .Bind(ContentKeyFunctions.OpenInventoryMenu, new BlockWhilePiloting(this))
            .Bind(ContentKeyFunctions.RotateObjectClockwise, new BlockWhilePiloting(this))
            .Bind(CMKeyFunctions.RMCPickUpDroppedItems, new BlockWhilePiloting(this));
            
        foreach (var function in new[] { "Drop", "CMUniqueAction", "FlipObject", "CMHolsterPrimary", "RMCInteractWithOtherHand" })
        {
            builder.Bind(new BoundKeyFunction(function), new BlockWhilePiloting(this));
        }

        builder.Register<MRJetInputSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<MRJetInputSystem>();
    }

    private bool IsPiloting()
    {
        return HasComp<MRJetPilotComponent>(_player.LocalEntity);
    }

    private sealed class BlockWhilePiloting(MRJetInputSystem system) : InputCmdHandler
    {
        public override bool FireOutsidePrediction => true;

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            // true = handled, not sent to the server
            return system.IsPiloting();
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        EntityUid? jet = null;
        if (_player.LocalEntity is { } local && TryComp(local, out MRJetPilotComponent? pilot))
            jet = pilot.Jet;

        // left the jet: let go of everything
        if (jet != _jet)
        {
            if (_jet is { } old && Exists(old) && _sent != MRJetButtons.None)
                RaiseNetworkEvent(new MRJetInputEvent(GetNetEntity(old), MRJetButtons.None));

            _jet = jet;
            _sent = MRJetButtons.None;
        }

        if (jet is not { } current)
            return;

        // F4 toggles the controls panel (local only)
        var help = _ui.KeyboardFocused == null && _input.IsKeyDown(Keyboard.Key.F4);
        if (help && !_helpHeld)
            ShowControls = !ShowControls;
        _helpHeld = help;

        var noFocus = _ui.KeyboardFocused == null;

        var ccip = noFocus && _input.IsKeyDown(Keyboard.Key.V);
        if (ccip && !_ccipHeld)
            ShowCcip = !ShowCcip;
        _ccipHeld = ccip;

        // G: laser the spot under the mouse; G near the current spot switches it off
        var laser = noFocus && _input.IsKeyDown(Keyboard.Key.G);
        if (laser && !_laserHeld && TryComp(current, out MRJetWeaponsComponent? weapons))
        {
            var mouse = _eye.PixelToMap(_input.MouseScreenPosition);
            Vector2? position = mouse.MapId == MapId.Nullspace ? null : mouse.Position;
            if (weapons.LaserOn && position is { } p && (p - weapons.LaserPosition).Length() < 1.5f)
                position = null;

            RaiseNetworkEvent(new MRJetDesignateEvent(GetNetEntity(current), position));
        }
        _laserHeld = laser;

        var tgp = noFocus && _input.IsKeyDown(Keyboard.Key.O);
        if (tgp && !_tgpHeld)
            _tgp.Toggle(current);
        _tgpHeld = tgp;

        var buttons = ReadButtons();
        var now = _timing.RealTime;
        if (buttons == _sent && (buttons == MRJetButtons.None || now < _nextResend))
            return;

        _sent = buttons;
        _nextResend = now + Resend;
        RaiseNetworkEvent(new MRJetInputEvent(GetNetEntity(current), buttons));
    }

    private MRJetButtons ReadButtons()
    {
        if (_ui.KeyboardFocused != null)
            return MRJetButtons.None;

        var buttons = MRJetButtons.None;
        if (_input.IsKeyDown(Keyboard.Key.Shift))
            buttons |= MRJetButtons.ThrottleUp;
        if (_input.IsKeyDown(Keyboard.Key.Control))
            buttons |= MRJetButtons.ThrottleDown;
        if (_input.IsKeyDown(Keyboard.Key.S))
            buttons |= MRJetButtons.PitchUp;
        if (_input.IsKeyDown(Keyboard.Key.W))
            buttons |= MRJetButtons.PitchDown;
        if (_input.IsKeyDown(Keyboard.Key.A))
            buttons |= MRJetButtons.Left;
        if (_input.IsKeyDown(Keyboard.Key.D))
            buttons |= MRJetButtons.Right;
        if (_input.IsKeyDown(Keyboard.Key.B))
            buttons |= MRJetButtons.Airbrake;
        if (_input.IsKeyDown(Keyboard.Key.L))
            buttons |= MRJetButtons.AutoLevel;
        if (_input.IsKeyDown(Keyboard.Key.J))
            buttons |= MRJetButtons.AltitudeHold;
        if (_input.IsKeyDown(Keyboard.Key.I))
            buttons |= MRJetButtons.Engine;
        if (_input.IsKeyDown(Keyboard.Key.R))
            buttons |= MRJetButtons.Radar;
        if (_input.IsKeyDown(Keyboard.Key.M))
            buttons |= MRJetButtons.RadarMode;
        if (_input.IsKeyDown(Keyboard.Key.N))
            buttons |= MRJetButtons.RadarLock;
        if (_input.IsKeyDown(Keyboard.Key.U))
            buttons |= MRJetButtons.RadarUnlock;
        if (_input.IsKeyDown(Keyboard.Key.Q))
            buttons |= MRJetButtons.WeaponCycle;
        if (_input.IsKeyDown(Keyboard.Key.Space))
            buttons |= MRJetButtons.Fire;
        if (_input.IsKeyDown(Keyboard.Key.F))
            buttons |= MRJetButtons.Flare;
        if (_input.IsKeyDown(Keyboard.Key.C))
            buttons |= MRJetButtons.Chaff;

        return buttons;
    }
}
