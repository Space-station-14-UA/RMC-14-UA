using Content.Shared._Mriya.Paradrop;
using Robust.Client.UserInterface;

namespace Content.Client._Mriya.Paradrop;

public sealed class MriyaParadropBeaconBoundUserInterface : BoundUserInterface
{
    private MriyaParadropBeaconWindow? _window;

    public MriyaParadropBeaconBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = new MriyaParadropBeaconWindow();
        _window.UNMCButton.OnPressed += _ => SendMessage(new MriyaParadropBeaconSelectMessage("UNMC"));
        _window.ITSButton.OnPressed += _ => SendMessage(new MriyaParadropBeaconSelectMessage("ITS"));
        _window.OpenCentered();
    }

    protected override void Dispose(bool willDispose)
    {
        base.Dispose(willDispose);
        _window?.Dispose();
        _window = null;
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is MriyaParadropBeaconState cast)
            _window?.SetState(cast.Deployed, cast.FactionName);
    }
}
