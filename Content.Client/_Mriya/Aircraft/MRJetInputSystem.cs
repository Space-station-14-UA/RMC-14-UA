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
