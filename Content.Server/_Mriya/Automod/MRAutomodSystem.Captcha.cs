using System.Linq;
using System.Text;
using Content.Shared._Mriya.Automod;
using Content.Shared.Database;
using Content.Shared.Players.RateLimiting;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Server._Mriya.Automod;

public sealed partial class MRAutomodSystem
{
    /// <summary>
    ///     Captchas that have to be answered. Kept by user id, so reconnecting doesn't get rid of them.
    /// </summary>
    private readonly Dictionary<NetUserId, ActiveCaptcha> _captchas = new();

    public MRAutomodCaptchaEuiState GetCaptchaState(NetUserId user)
    {
        if (!_captchas.TryGetValue(user, out var captcha))
            return new MRAutomodCaptchaEuiState(0, string.Empty, string.Empty, false, null);

        var questions = captcha.Prototype.Questions;
        var status = captcha.WrongAnswers == 0
            ? string.Empty
            : Loc.GetString("mriya-automod-captcha-wrong", ("left", captcha.Prototype.Attempts - captcha.WrongAnswers));

        return new MRAutomodCaptchaEuiState(captcha.Question, Loc.GetString(questions[captcha.Question].Text), status, questions.Count > 1, captcha.Deadline - _timing.RealTime);
    }

    /// <summary>
    ///     Makes a player answer a captcha, even if they already passed it.
    ///     Failing it is a violation of the rule that uses this captcha. If there is none, admins are only notified.
    /// </summary>
    public void SendCaptcha(ICommonSession player, MRAutomodCaptchaPrototype prototype, ICommonSession? admin)
    {
        Violation? violation = null;
        foreach (var (rule, _) in _rules)
        {
            if (rule.Captcha != prototype.ID)
                continue;

            var max = rule.MaxPunishment > rule.MinPunishment ? rule.MaxPunishment : rule.MinPunishment;
            violation = new Violation(rule, prototype.ID, false, rule.MinPunishment, max);
            break;
        }

        _adminLog.Add(LogType.Chat, LogImpact.Medium, $"{admin?.Name ?? "Server"} sent automod captcha {prototype.ID} to {player:Player}");
        RemoveCaptcha(player.UserId);
        _captchas[player.UserId] = new ActiveCaptcha(prototype, violation, Loc.GetString("mriya-automod-captcha-by-admin"), true);
        ShowCaptcha(player);
    }

    public void SwitchCaptchaQuestion(NetUserId user)
    {
        if (!_captchas.TryGetValue(user, out var captcha))
            return;

        captcha.Question = (captcha.Question + 1) % captcha.Prototype.Questions.Count;
        captcha.Eui?.StateDirty();
    }

    public void AnswerCaptcha(ICommonSession player, int index, string answer)
    {
        if (!_captchas.TryGetValue(player.UserId, out var captcha) ||
            !captcha.Prototype.Questions.TryGetValue(index, out var question) ||
            _chatManager.HandleRateLimit(player) != RateLimitStatus.Allowed)
        {
            return;
        }

        if (answer.Length > MaxQuoteLength)
            answer = answer[..MaxQuoteLength];

        if (question.Answers.Any(a => IsAnswerCorrect(answer, a, captcha.Prototype.MaxTypos)))
        {
            _adminLog.Add(LogType.Chat, LogImpact.Low, $"{player:Player} passed automod captcha {captcha.Prototype.ID}: {answer}");
            _records.GetOrNew(player.UserId).PassedCaptchas[captcha.Prototype.ID] = DateTimeOffset.UtcNow;
            SaveRecords();
            RemoveCaptcha(player.UserId);

            var key = captcha.ByAdmin ? "mriya-automod-captcha-passed-by-admin" : "mriya-automod-captcha-passed";
            _chatManager.DispatchServerMessage(player, Loc.GetString(key), true);
            if (captcha.ByAdmin)
                NotifyCaptcha("mriya-automod-admin-captcha-passed", player, captcha);

            return;
        }

        _adminLog.Add(LogType.Chat, LogImpact.Low, $"{player:Player} gave a wrong answer to automod captcha {captcha.Prototype.ID}: {answer}");
        captcha.Question = (index + 1) % captcha.Prototype.Questions.Count;
        captcha.WrongAnswers++;
        if (captcha.WrongAnswers >= captcha.Prototype.Attempts)
        {
            // They still have to pass it afterwards.
            captcha.WrongAnswers = 0;
            captcha.Deadline = _timing.RealTime + captcha.Prototype.TimeLimit;
            FailCaptcha(player, captcha);
        }

        captcha.Eui?.StateDirty();
    }

    public void OnCaptchaClosed(MRAutomodCaptchaEui eui)
    {
        if (!_captchas.TryGetValue(eui.Player.UserId, out var captcha) || captcha.Eui != eui)
            return;

        captcha.Eui = null;

        // Don't punish for a lost connection. The chat stays blocked, and the timer starts again on their next message.
        if (eui.Player.Status == SessionStatus.Disconnected)
            captcha.Deadline = null;
    }

    private void UpdateCaptchas()
    {
        if (_captchas.Count == 0)
            return;

        foreach (var (user, captcha) in _captchas.ToArray())
        {
            if (captcha.Deadline is not { } deadline || _timing.RealTime < deadline)
                continue;

            // Starts again on their next message, so being AFK is only punished once.
            captcha.Deadline = null;
            captcha.WrongAnswers = 0;
            captcha.Eui?.Close();

            if (!_player.TryGetSessionById(user, out var player))
                continue;

            _adminLog.Add(LogType.Chat, LogImpact.Low, $"{player:Player} ran out of time for automod captcha {captcha.Prototype.ID}");
            _chatManager.DispatchServerMessage(player, Loc.GetString("mriya-automod-captcha-timeout"), true);
            FailCaptcha(player, captcha);
        }
    }

    private void FailCaptcha(ICommonSession player, ActiveCaptcha captcha)
    {
        // Admins can be sent a captcha to try it out, but they shouldn't get banned by it.
        if (captcha.Violation == null || IsExempt(player))
            NotifyCaptcha("mriya-automod-admin-captcha-failed", player, captcha);
        else
            HandleViolation(player, captcha.Message, captcha.Violation);
    }

    private void NotifyCaptcha(string key, ICommonSession player, ActiveCaptcha captcha)
    {
        _chatManager.SendAdminAnnouncement(Loc.GetString(key, ("player", player.Name), ("captcha", captcha.Prototype.ID)));
    }

    private bool HasPassedCaptcha(NetUserId user, MRAutomodRulePrototype rule)
    {
        if (rule.Captcha is not { } id ||
            !_records.TryGetValue(user, out var record) ||
            !record.PassedCaptchas.TryGetValue(id, out var passedAt))
        {
            return false;
        }

        return !_prototype.TryIndex(id, out var captcha) ||
               captcha.RepeatAfter is not { } repeat ||
               DateTimeOffset.UtcNow < passedAt + repeat;
    }

    /// <returns>False if the captcha isn't set up properly.</returns>
    private bool TryStartCaptcha(ICommonSession player, string message, Violation violation)
    {
        if (!_prototype.TryIndex(violation.Rule.Captcha, out var prototype) || prototype.Questions.Count == 0)
        {
            Log.Error($"Automod rule {violation.Rule.ID} has an invalid captcha: {violation.Rule.Captcha}");
            return false;
        }

        _adminLog.Add(LogType.Chat, LogImpact.Low, $"{player:Player} has to pass automod captcha {prototype.ID} because of rule {violation.Rule.ID}: {message}");
        _captchas[player.UserId] = new ActiveCaptcha(prototype, violation, message, false);
        ShowCaptcha(player);
        return true;
    }

    /// <summary>
    ///     Reminds the player about their captcha, opening its window again if they closed it.
    /// </summary>
    /// <returns>False if the player has no captcha to answer.</returns>
    private bool ShowCaptcha(ICommonSession player)
    {
        if (!_captchas.TryGetValue(player.UserId, out var captcha))
            return false;

        captcha.Deadline ??= _timing.RealTime + captcha.Prototype.TimeLimit;

        if (captcha.Eui == null)
        {
            captcha.Eui = new MRAutomodCaptchaEui(this);
            _eui.OpenEui(captcha.Eui, player);
        }

        _chatManager.DispatchServerMessage(player, Loc.GetString("mriya-automod-captcha-required"), true);
        return true;
    }

    private bool RemoveCaptcha(NetUserId user)
    {
        if (!_captchas.Remove(user, out var captcha))
            return false;

        captcha.Eui?.Close();
        return true;
    }

    private static bool IsAnswerCorrect(string answer, string expected, int maxTypos)
    {
        answer = NormalizeAnswer(answer);
        expected = NormalizeAnswer(expected);
        return CountTypos(answer, expected) <= Math.Min(maxTypos, expected.Length / 5);
    }

    /// <summary>
    ///     Levenshtein distance: how many letters have to be replaced, added or removed to get the other string.
    /// </summary>
    private static int CountTypos(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var replace = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(replace, Math.Min(previous[j], current[j - 1]) + 1);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static string NormalizeAnswer(string answer)
    {
        var builder = new StringBuilder(answer.Length);
        foreach (var c in answer.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            // Some layouts have no Ukrainian і, and type the apostrophe as a modifier letter.
            if (c == 'i')
                builder.Append('і');
            else if (char.IsLetterOrDigit(c) && c != '\u02BC')
                builder.Append(c);
        }

        return builder.ToString();
    }

    private sealed class ActiveCaptcha(MRAutomodCaptchaPrototype prototype, Violation? violation, string message, bool byAdmin)
    {
        public readonly MRAutomodCaptchaPrototype Prototype = prototype;
        public readonly Violation? Violation = violation;
        public readonly string Message = message;
        public readonly bool ByAdmin = byAdmin;
        public MRAutomodCaptchaEui? Eui;
        public int Question;
        public int WrongAnswers;
        public TimeSpan? Deadline;
    }
}
