using Content.Shared._Mriya.Aircraft;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Shared.Timing;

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

        return buttons;
    }
}
