using Content.Shared._RMC14.Dialog;
using Content.Shared._RMC14.ERT;
using Content.Shared._RMC14.Intel;
using Content.Shared._RMC14.Marines.Announce;
using Content.Shared._RMC14.Marines.GroundsideOperations;
using Content.Shared._RMC14.Megaphone;
using Content.Shared._RMC14.Overwatch;
using Content.Shared._RMC14.Xenonids.HiveTeam;
using Content.Shared._RMC14.Xenonids.Word;
using Content.Shared.CCVar;
using Content.Shared.Players.RateLimiting;
using Robust.Server.GameObjects;
using Robust.Shared.Player;

namespace Content.Server._Mriya.Automod;

/// <summary>
///     Checks text that players type into UIs for others to read: announcements, Words of the Queen, squad messages etc.
///     Done here instead of in the announce systems, as those also send messages written by the game.
/// </summary>
public sealed partial class MRAutomodSystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;

    private void InitializeAnnouncements()
    {
        SubscribeLocalEvent<BoundUserInterfaceMessageAttempt>(OnUIMessageAttempt);
    }

    private void OnUIMessageAttempt(ref BoundUserInterfaceMessageAttempt args)
    {
        if (args.Cancelled || GetTypedText(args)?.Trim() is not { Length: > 0 } text)
            return;

        if (!TryComp(args.Actor, out ActorComponent? actor))
            return;

        // The systems cut the text to their own limits later on, dialogs ignoring up to two thirds of it as extra spaces.
        var limit = _config.GetCVar(CCVars.ChatMaxMessageLength) * 3;
        if (text.Length > limit)
            text = text[..limit];

        if (_chatManager.HandleRateLimit(actor.PlayerSession) == RateLimitStatus.Allowed &&
            CanSend(actor.PlayerSession, text, args.Actor))
        {
            return;
        }

        args.Cancel();

        switch (args.Message)
        {
            // These expect to be closed after sending, and a dialog left open would block the next one.
            case DialogInputBuiMsg or XenoWordQueenBuiMsg:
                _ui.CloseUi(args.Target, args.UiKey, args.Actor);
                break;
            // The message window is locked until it gets a response.
            case OverwatchConsoleSendMessageBuiMsg:
                _ui.ServerSendUiMessage(args.Target, args.UiKey, new OverwatchConsoleSendMessageResultBuiMsg(false), args.Actor);
                break;
        }
    }

    private string? GetTypedText(BoundUserInterfaceMessageAttempt args)
    {
        return args.Message switch
        {
            MarineCommunicationsComputerMsg msg => msg.Text,
            XenoWordQueenBuiMsg msg => msg.Text,
            HiveLeaderSquadAnnounceMsg msg => msg.Message,
            OverwatchConsoleSendMessageBuiMsg msg => msg.Message,
            OverwatchConsoleSendLeaderMessageBuiMsg msg => msg.Message,
            OverwatchConsoleSetSquadObjectiveBuiMsg msg => msg.Objective,
            // DialogSystem raises the attempt again for the entity that opened the dialog, don't count it twice.
            DialogInputBuiMsg msg when args.Target == args.Actor && IsPublicDialog(args.Actor) => msg.Input,
            _ => null,
        };
    }

    private bool IsPublicDialog(EntityUid user)
    {
        return CompOrNull<DialogComponent>(user)?.InputEvent switch
        {
            null => false,
            // Spoken with the say command, which is checked already.
            MegaphoneInputEvent => false,
            // Codes, not messages.
            IntelDataTerminalPasswordInputEvent or IntelDiskReaderKeyInputEvent or IntelSafeCodeInputEvent => false,
            // Requests to admins.
            GroundsideOperationsHighCommandDialogEvent or RMCERTConsoleDistressReasonEvent or RMCERTHandheldDistressReasonEvent => false,
            _ => true,
        };
    }
}
