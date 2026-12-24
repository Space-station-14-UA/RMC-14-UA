using System.Numerics;
using Content.Client.Eui;
using Content.Shared._Mriya.Automod;
using Content.Shared.Eui;
using JetBrains.Annotations;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Automod;

// The name must match the server-side EUI.
[UsedImplicitly]
public sealed class MRAutomodCaptchaEui : BaseEui
{
    private readonly CaptchaWindow _window;
    private readonly RichTextLabel _question = new() { VerticalExpand = true };
    private readonly RichTextLabel _status = new();
    private readonly LineEdit _answer = new();
    private readonly Button _switch = new() { Text = Loc.GetString("mriya-automod-captcha-switch"), HorizontalExpand = true };
    private bool _closedByServer;
    private int _index;

    public MRAutomodCaptchaEui()
    {
        _answer.PlaceHolder = Loc.GetString("mriya-automod-captcha-placeholder");
        _answer.OnTextEntered += _ => Submit();
        _switch.OnPressed += _ =>
        {
            _answer.Clear();
            SendMessage(new MRAutomodCaptchaSwitchMsg());
        };

        var submit = new Button { Text = Loc.GetString("mriya-automod-captcha-submit"), HorizontalExpand = true };
        submit.OnPressed += _ => Submit();

        var buttons = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        buttons.AddChild(_switch);
        buttons.AddChild(submit);

        _window = new CaptchaWindow
        {
            Title = Loc.GetString("mriya-automod-captcha-title"),
            MinSize = new Vector2(450, 220),
        };

        var box = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 8,
        };
        box.AddChild(_question);
        box.AddChild(_status);
        box.AddChild(_window.Timer);
        box.AddChild(_answer);
        box.AddChild(buttons);

        _window.Contents.AddChild(box);
        _window.OnClose += () =>
        {
            if (!_closedByServer)
                SendMessage(new CloseEuiMessage());
        };
    }

    private void Submit()
    {
        if (string.IsNullOrWhiteSpace(_answer.Text))
            return;

        SendMessage(new MRAutomodCaptchaAnswerMsg(_index, _answer.Text));
        _answer.Clear();
    }

    public override void Opened()
    {
        _window.OpenCentered();
        _answer.GrabKeyboardFocus();
    }

    public override void HandleState(EuiStateBase state)
    {
        if (state is not MRAutomodCaptchaEuiState s)
            return;

        _index = s.Index;
        _question.SetMessage(s.Question);
        _status.SetMessage(s.Status, Color.Orange);
        _switch.Visible = s.CanSwitch;
        _window.TimeLeft = (float?) s.TimeLeft?.TotalSeconds;
    }

    public override void Closed()
    {
        _closedByServer = true;
        _window.Close();
    }

    private sealed class CaptchaWindow : DefaultWindow
    {
        public readonly Label Timer = new();
        public float? TimeLeft;

        protected override void FrameUpdate(FrameEventArgs args)
        {
            base.FrameUpdate(args);

            Timer.Visible = TimeLeft != null;
            if (TimeLeft == null)
                return;

            TimeLeft = Math.Max(0, TimeLeft.Value - args.DeltaSeconds);
            Timer.Text = Loc.GetString("mriya-automod-captcha-timer", ("seconds", (int) Math.Ceiling(TimeLeft.Value)));
        }
    }
}
