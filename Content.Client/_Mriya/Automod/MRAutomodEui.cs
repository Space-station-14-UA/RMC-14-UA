using System.Numerics;
using Content.Client.Eui;
using Content.Shared._Mriya.Automod;
using Content.Shared.Eui;
using JetBrains.Annotations;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._Mriya.Automod;

// The name must match the server-side EUI.
[UsedImplicitly]
public sealed class MRAutomodEui : BaseEui
{
    private readonly DefaultWindow _window;
    private readonly RichTextLabel _label;

    public MRAutomodEui()
    {
        _label = new RichTextLabel { VerticalExpand = true };

        var button = new Button { Text = Loc.GetString("mriya-automod-window-accept") };
        button.OnPressed += _ => _window!.Close();

        var box = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 8,
        };
        box.AddChild(_label);
        box.AddChild(button);

        _window = new DefaultWindow { MinSize = new Vector2(450, 220) };
        _window.Contents.AddChild(box);
        _window.OnClose += () => SendMessage(new CloseEuiMessage());
    }

    public override void Opened()
    {
        _window.OpenCentered();
    }

    public override void HandleState(EuiStateBase state)
    {
        if (state is not MRAutomodEuiState s)
            return;

        _window.Title = s.Title;
        _label.SetMessage(s.Text);
    }

    public override void Closed()
    {
        _window.Close();
    }
}
