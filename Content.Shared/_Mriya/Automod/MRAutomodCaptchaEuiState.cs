using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.Automod;

[Serializable, NetSerializable]
public sealed class MRAutomodCaptchaEuiState(int index, string question, string status, bool canSwitch, TimeSpan? timeLeft) : EuiStateBase
{
    public readonly int Index = index;
    public readonly string Question = question;
    public readonly string Status = status;
    public readonly bool CanSwitch = canSwitch;
    public readonly TimeSpan? TimeLeft = timeLeft;
}

[Serializable, NetSerializable]
public sealed class MRAutomodCaptchaAnswerMsg(int index, string answer) : EuiMessageBase
{
    /// <summary>
    ///     The question that the player was looking at.
    /// </summary>
    public readonly int Index = index;
    public readonly string Answer = answer;
}

[Serializable, NetSerializable]
public sealed class MRAutomodCaptchaSwitchMsg : EuiMessageBase;
