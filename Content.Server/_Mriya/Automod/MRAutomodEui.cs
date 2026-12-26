using Content.Server.EUI;
using Content.Shared._Mriya.Automod;
using Content.Shared.Eui;

namespace Content.Server._Mriya.Automod;

public sealed class MRAutomodEui(string title, string text) : BaseEui
{
    public override void Opened()
    {
        StateDirty();
    }

    public override EuiStateBase GetNewState()
    {
        return new MRAutomodEuiState(title, text);
    }
}
