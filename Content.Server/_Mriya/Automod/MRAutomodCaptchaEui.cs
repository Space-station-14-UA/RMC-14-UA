using Content.Server.EUI;
using Content.Shared._Mriya.Automod;
using Content.Shared.Eui;

namespace Content.Server._Mriya.Automod;

public sealed class MRAutomodCaptchaEui(MRAutomodSystem automod) : BaseEui
{
    public override void Opened()
    {
        StateDirty();
    }

    public override void Closed()
    {
        automod.OnCaptchaClosed(this);
    }

    public override EuiStateBase GetNewState()
    {
        return automod.GetCaptchaState(Player.UserId);
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        base.HandleMessage(msg);

        switch (msg)
        {
            case MRAutomodCaptchaAnswerMsg answer:
                automod.AnswerCaptcha(Player, answer.Index, answer.Answer);
                break;
            case MRAutomodCaptchaSwitchMsg:
                automod.SwitchCaptchaQuestion(Player.UserId);
                break;
        }
    }
}
