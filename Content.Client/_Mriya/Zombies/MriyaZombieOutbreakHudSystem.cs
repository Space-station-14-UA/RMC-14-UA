using Content.Client.Gameplay;
using Content.Shared._Mriya.Zombies;
using Content.Shared.GameTicking;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Zombies;

public sealed class MriyaZombieOutbreakHudSystem : EntitySystem
{
    [Dependency] private readonly IUserInterfaceManager _ui = default!;
    [Dependency] private readonly IStateManager _state = default!;

    public MriyaZombieOutbreakPhase Phase { get; private set; }
    public int PhaseNumber { get; private set; }
    public int PhaseCount { get; private set; }
    public TimeSpan PhaseEndsAt { get; private set; }
    public TimeSpan PhaseDuration { get; private set; }

    public NetEntity? EvacuationTarget { get; private set; }

    private MriyaZombieOutbreakHudControl? _control;

    public override void Initialize()
    {
        SubscribeNetworkEvent<MriyaZombieOutbreakHudEvent>(OnHud);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        HideHud();
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_control == null)
            return;

        var screen = _state.CurrentState is GameplayStateBase ? _ui.ActiveScreen : null;
        if (_control.Parent == screen)
            return;

        _control.Orphan();
        screen?.AddChild(_control);
    }

    private void OnHud(MriyaZombieOutbreakHudEvent ev)
    {
        Phase = ev.Phase;
        PhaseNumber = ev.PhaseNumber;
        PhaseCount = ev.PhaseCount;
        PhaseEndsAt = ev.PhaseEndsAt;
        PhaseDuration = ev.PhaseDuration;
        EvacuationTarget = ev.EvacuationTarget;

        if (Phase != MriyaZombieOutbreakPhase.None)
            ShowHud();
        else
            HideHud();
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent ev)
    {
        Phase = MriyaZombieOutbreakPhase.None;
        PhaseNumber = 0;
        PhaseCount = 0;
        PhaseEndsAt = TimeSpan.Zero;
        PhaseDuration = TimeSpan.Zero;
        EvacuationTarget = null;
        HideHud();
    }

    private void ShowHud()
    {
        _control ??= new MriyaZombieOutbreakHudControl(this);
    }

    private void HideHud()
    {
        _control?.Orphan();
        _control = null;
    }
}
