using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._Mriya.Paradrop;

public sealed class MriyaParadropBeaconWindow : DefaultWindow
{
    public readonly Label StatusLabel;
    public readonly Button UNMCButton;
    public readonly Button ITSButton;

    public MriyaParadropBeaconWindow()
    {
        Title = "Калібрування маяка";
        MinSize = new Vector2(420, 220);

        StatusLabel = new Label { Text = "Оберіть частоту" };
        UNMCButton = new Button { Text = "КМПОН", MinSize = new Vector2(190, 50) };
        ITSButton = new Button { Text = "ІТС", MinSize = new Vector2(190, 50) };

        var buttons = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 12,
        };
        buttons.AddChild(UNMCButton);
        buttons.AddChild(ITSButton);

        var root = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 12,
        };
        root.AddChild(StatusLabel);
        root.AddChild(buttons);
        Contents.AddChild(root);
    }

    public void SetState(bool deployed, string? factionName)
    {
        UNMCButton.Disabled = deployed;
        ITSButton.Disabled = deployed;

        if (deployed)
            StatusLabel.Text = $"Маяк активовано: {factionName}. Очікується прибуття підкріплення.";
        else if (!string.IsNullOrEmpty(factionName))
            StatusLabel.Text = $"Обрано: {factionName}. Розгорніть маяк.";
        else
            StatusLabel.Text = "Оберіть частоту.";
    }
}
