using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Automod;

[Serializable, NetSerializable]
public sealed class MRAutomodEuiState(string title, string text) : EuiStateBase
{
    public readonly string Title = title;
    public readonly string Text = text;
}
