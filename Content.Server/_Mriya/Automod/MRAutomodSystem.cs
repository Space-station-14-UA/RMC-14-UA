using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Chat.Managers;
using Content.Server.Chat.Systems;
using Content.Server.Connection;
using Content.Server.Discord;
using Content.Server.EUI;
using Content.Shared._Mriya.Automod;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Mriya.Automod;

/// <summary>
///     Checks player chat against <see cref="MRAutomodRulePrototype"/>s and punishes repeated violations.
/// </summary>
public sealed partial class MRAutomodSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private IAdminManager _admin = default!;
    [Dependency] private IBanManager _bans = default!;
    [Dependency] private IChatManager _chatManager = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private DiscordWebhook _discord = default!;
    [Dependency] private EuiManager _eui = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IResourceManager _resource = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ChatSystem _chat = default!;

    private const int MaxQuoteLength = 500;

    // Kept in the server's data folder so that restarts don't wipe strikes and mutes.
    private static readonly ResPath SavePath = new("/mriya_automod.json");
    private static readonly ResPath SaveBackupPath = new("/mriya_automod.broken.json");

    private readonly List<(MRAutomodRulePrototype Rule, MRAutomodFilter Filter)> _rules = new();
    private readonly Dictionary<NetUserId, Pending> _pending = new();
    private Dictionary<Guid, Record> _records = new();
    private WebhookIdentifier? _webhook;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        Subs.CVar(_config, CCVars.DiscordAHelpWebhook, OnWebhookChanged, true);

        InitializeAnnouncements();
        LoadRules();
        LoadRecords();
    }

    public override void Update(float frameTime)
    {
        UpdateCaptchas();

        if (_pending.Count == 0)
            return;

        foreach (var (user, pending) in _pending.ToArray())
        {
            if (_timing.RealTime < pending.ExecuteAt)
                continue;

            _pending.Remove(user);
            Punish(user, pending);
        }
    }

    /// <summary>
    ///     Checks a message that a player is trying to send, handling any violations.
    /// </summary>
    /// <param name="player">The player sending the message.</param>
    /// <param name="message">The raw message.</param>
    /// <param name="speaker">The speaking entity if the message is in-character, null otherwise.</param>
    /// <returns>False if the message must not be sent.</returns>
    public bool CanSend(ICommonSession player, string message, EntityUid? speaker = null)
    {
        if (!_config.GetCVar(MRAutomodCVars.Enabled))
            return true;

        if (IsMuted(player.UserId))
        {
            // No player is passed, so this doesn't end up back here.
            if (speaker != null)
                _chat.TrySendInGameICMessage(speaker.Value, Loc.GetString("mriya-automod-muted-emote"), InGameICChatType.Emote, false, checkRadioPrefix: false);
            else
                _chatManager.DispatchServerMessage(player, Loc.GetString("mriya-automod-muted"), true);

            return false;
        }

        if (IsExempt(player))
            return true;

        if (ShowCaptcha(player))
            return false;

        // Otherwise the channel key would be glued to the first word.
        var text = message.Trim();
        if (speaker != null)
            _chat.GetRadioKeycodePrefix(speaker.Value, text, out text, out _);

        // Some announcements allow markup, which could be used to split a word: "wo[bold][/bold]rd".
        var ic = speaker != null;
        var violation = FindViolation(player.UserId, text, ic) ??
                        FindViolation(player.UserId, FormattedMessage.RemoveMarkupPermissive(text), ic);
        if (violation == null)
            return true;

        if (violation.Rule.Captcha != null)
            return !TryStartCaptcha(player, message, violation);

        HandleViolation(player, message, violation);
        return !violation.Rule.BlockMessage;
    }

    private bool IsExempt(ICommonSession player)
    {
        return !_config.GetCVar(MRAutomodCVars.Enabled) ||
               _config.GetCVar(MRAutomodCVars.IgnoreAdmins) && _admin.IsAdmin(player);
    }

    public bool IsMuted(NetUserId user)
    {
        return _records.TryGetValue(user, out var record) && record.MutedUntil > DateTimeOffset.UtcNow;
    }

    /// <summary>
    ///     Clears strikes, the mute, captchas and any punishment waiting to be applied. Doesn't lift bans.
    /// </summary>
    /// <returns>False if there was nothing to clear.</returns>
    public bool Reset(NetUserId user)
    {
        var hadPending = _pending.Remove(user);
        var hadCaptcha = RemoveCaptcha(user);
        if (!_records.Remove(user))
            return hadPending || hadCaptcha;

        SaveRecords();
        return true;
    }

    /// <summary>
    ///     Finds the most severe rule that the message violates.
    /// </summary>
    private Violation? FindViolation(NetUserId user, string text, bool ic)
    {
        Violation? worst = null;
        foreach (var (rule, filter) in _rules)
        {
            if ((ic ? !rule.IC : !rule.OOC) || HasPassedCaptcha(user, rule))
                continue;

            try
            {
                if (!filter.TryMatch(text, out var match, out var bypass))
                    continue;

                var min = rule.MinPunishment;
                if (bypass && rule.BypassMinPunishment > min)
                    min = rule.BypassMinPunishment.Value;

                var max = rule.MaxPunishment > min ? rule.MaxPunishment : min;
                if (worst == null || min > worst.Min || min == worst.Min && max > worst.Max)
                    worst = new Violation(rule, match, bypass, min, max);
            }
            catch (RegexMatchTimeoutException)
            {
                Log.Error($"Automod rule {rule.ID} took too long to check a message, simplify its regexes.");
            }
        }

        return worst;
    }

    private void HandleViolation(ICommonSession player, string message, Violation violation)
    {
        var user = player.UserId;
        _pending.TryGetValue(user, out var pending);
        var last = pending?.Punishment ?? _records.GetValueOrDefault(user)?.Last;

        // First violation is a notice, then each one is a step up from the last, within the limits of the rule.
        var next = last switch
        {
            null => MRAutomodPunishment.Notice,
            MRAutomodPunishment.BanLong => MRAutomodPunishment.BanLong,
            _ => last.Value + 1,
        };

        if (next < violation.Min)
            next = violation.Min;
        else if (next > violation.Max)
            next = violation.Max;

        // A milder rule doesn't soften a punishment that is already on its way.
        if (pending != null && next < pending.Punishment)
            next = pending.Punishment;

        if (message.Length > MaxQuoteLength)
            message = $"{message[..MaxQuoteLength]}...";

        // Once it can't get any worse the timer isn't restarted, or spamming would postpone the ban forever.
        var executeAt = _timing.RealTime + TimeSpan.FromSeconds(_config.GetCVar(MRAutomodCVars.Delay));
        if (pending != null && next == pending.Punishment)
            executeAt = pending.ExecuteAt;

        pending = new Pending(
            next,
            executeAt,
            player.Name,
            player.Channel.UserData.GetModernHwid(),
            message,
            Loc.GetString(violation.Rule.Reason));

        NotifyViolation(player, violation, pending);

        if (next == MRAutomodPunishment.Notice)
        {
            Punish(user, pending);
            return;
        }

        _pending[user] = pending;
        _chatManager.DispatchServerMessage(player, Loc.GetString("mriya-automod-violation", ("reason", pending.Reason)), true);
    }

    private void Punish(NetUserId user, Pending pending)
    {
        var record = _records.GetOrNew(user);
        if (record.Last == null || record.Last < pending.Punishment)
            record.Last = pending.Punishment;

        var args = new (string, object)[] { ("message", pending.Message), ("reason", pending.Reason) };
        switch (pending.Punishment)
        {
            case MRAutomodPunishment.Notice:
                OpenWindow(user, "mriya-automod-notice-title", Loc.GetString("mriya-automod-notice-text", args));
                break;
            case MRAutomodPunishment.Mute:
                var minutes = _config.GetCVar(MRAutomodCVars.MuteMinutes);
                record.MutedUntil = minutes > 0
                    ? DateTimeOffset.UtcNow + TimeSpan.FromMinutes(minutes)
                    : DateTimeOffset.MaxValue;

                OpenWindow(user, "mriya-automod-mute-title", Loc.GetString("mriya-automod-mute-text", [..args, ("minutes", minutes)]));
                break;
            default:
                var days = _config.GetCVar(pending.Punishment switch
                {
                    MRAutomodPunishment.BanShort => MRAutomodCVars.BanShortDays,
                    MRAutomodPunishment.BanMedium => MRAutomodCVars.BanMediumDays,
                    _ => MRAutomodCVars.BanLongDays,
                });

                // 0 minutes would be a permanent ban.
                var banMinutes = (uint) Math.Max(1, days) * 24 * 60;
                _bans.CreateServerBan(user, pending.Name, null, null, pending.Hwid, banMinutes, NoteSeverity.High, Loc.GetString("mriya-automod-ban-reason", args));
                break;
        }

        SaveRecords();

        // The notice is already covered by the violation message.
        if (pending.Punishment == MRAutomodPunishment.Notice)
            return;

        var text = Loc.GetString("mriya-automod-admin-punished",
            ("player", pending.Name),
            ("punishment", GetName(pending.Punishment)));

        _adminLog.Add(LogType.Chat, LogImpact.High, $"Automod punished {pending.Name} ({user}) with {pending.Punishment}: {pending.Message}");
        _chatManager.SendAdminAnnouncement(text);
        SendDiscord(text, 0xFF0000);
    }

    private void NotifyViolation(ICommonSession player, Violation violation, Pending pending)
    {
        var text = Loc.GetString("mriya-automod-admin-violation",
            ("player", player.Name),
            ("rule", violation.Rule.ID),
            ("match", violation.Match),
            ("bypass", violation.Bypass ? "true" : "false"),
            ("punishment", GetName(pending.Punishment)),
            ("instant", pending.Punishment == MRAutomodPunishment.Notice ? "true" : "false"),
            ("delay", (int) Math.Ceiling((pending.ExecuteAt - _timing.RealTime).TotalSeconds)));

        _adminLog.Add(LogType.Chat, LogImpact.Medium, $"Automod rule {violation.Rule.ID} violated by {player:Player}, next punishment {pending.Punishment}: {pending.Message}");
        _chatManager.SendAdminAnnouncement($"{text}\n{pending.Message}");
        SendDiscord($"{FormatDiscord(text)}\n```\n{pending.Message.Replace("`", "'")}\n```", 0xFFA500);
    }

    private void OpenWindow(NetUserId user, string title, string text)
    {
        // They may have left while the punishment was pending.
        if (_player.TryGetSessionById(user, out var session))
            _eui.OpenEui(new MRAutomodEui(Loc.GetString(title), text), session);
    }

    private string GetName(MRAutomodPunishment punishment)
    {
        return Loc.GetString($"mriya-automod-punishment-{punishment.ToString().ToLowerInvariant()}");
    }

    private static string FormatDiscord(string text)
    {
        return Regex.Replace(text, @"([\\*_~`|>\[\]])", @"\$1");
    }

    private async void SendDiscord(string text, int color)
    {
        if (_webhook == null)
            return;

        try
        {
            await _discord.CreateMessage(_webhook.Value, new WebhookPayload
            {
                Username = Loc.GetString("mriya-automod-discord-name"),
                Embeds = [new WebhookEmbed { Description = text, Color = color, Fields = [] }],
            });
        }
        catch (Exception e)
        {
            Log.Error($"Error sending automod message to Discord:\n{e}");
        }
    }

    private void OnWebhookChanged(string url)
    {
        _webhook = null;
        if (!string.IsNullOrWhiteSpace(url))
            _discord.GetWebhook(url, data => _webhook = data.ToIdentifier());
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs ev)
    {
        if (ev.WasModified<MRAutomodRulePrototype>())
            LoadRules();
    }

    private void LoadRules()
    {
        _rules.Clear();
        foreach (var rule in _prototype.EnumeratePrototypes<MRAutomodRulePrototype>())
        {
            try
            {
                _rules.Add((rule, new MRAutomodFilter(rule.Words, rule.Regexes, rule.Exceptions)));
            }
            catch (ArgumentException e)
            {
                Log.Error($"Automod rule {rule.ID} has an invalid regex and was skipped:\n{e}");
            }
        }
    }

    private void LoadRecords()
    {
        try
        {
            if (_resource.UserData.Exists(SavePath))
                _records = JsonSerializer.Deserialize<Dictionary<Guid, Record>>(_resource.UserData.ReadAllText(SavePath)) ?? new();
        }
        catch (Exception e)
        {
            Log.Error($"Error loading automod records, starting from scratch. The old file was kept as {SaveBackupPath}:\n{e}");
            _resource.UserData.Delete(SaveBackupPath);
            _resource.UserData.Rename(SavePath, SaveBackupPath);
        }
    }

    private void SaveRecords()
    {
        try
        {
            _resource.UserData.WriteAllText(SavePath, JsonSerializer.Serialize(_records));
        }
        catch (Exception e)
        {
            Log.Error($"Error saving automod records:\n{e}");
        }
    }

    private sealed record Violation(
        MRAutomodRulePrototype Rule,
        string Match,
        bool Bypass,
        MRAutomodPunishment Min,
        MRAutomodPunishment Max);

    private sealed record Pending(
        MRAutomodPunishment Punishment,
        TimeSpan ExecuteAt,
        string Name,
        ImmutableTypedHwid? Hwid,
        string Message,
        string Reason);

    private sealed class Record
    {
        /// <summary>
        ///     The most severe punishment received so far.
        /// </summary>
        public MRAutomodPunishment? Last { get; set; }

        public DateTimeOffset? MutedUntil { get; set; }

        /// <summary>
        ///     Ids of passed captchas and when that happened.
        /// </summary>
        public Dictionary<string, DateTimeOffset> PassedCaptchas { get; set; } = new();
    }
}
