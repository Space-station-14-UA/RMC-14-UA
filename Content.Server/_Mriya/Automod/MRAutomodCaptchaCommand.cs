using System.Linq;
using Content.Server.Administration;
using Content.Shared._Mriya.Automod;
using Content.Shared.Administration;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server._Mriya.Automod;

[AdminCommand(AdminFlags.Ban)]
public sealed partial class MRAutomodCaptchaCommand : LocalizedEntityCommands
{
    [Dependency] private MRAutomodSystem _automod = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototype = default!;

    public override string Command => "mriyaautomodcaptcha";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 2)
        {
            shell.WriteLine(Help);
            return;
        }

        if (!_player.TryGetSessionByUsername(args[0], out var target))
        {
            shell.WriteError(Loc.GetString("cmd-mriyaautomodcaptcha-not-found", ("player", args[0])));
            return;
        }

        if (!_prototype.TryIndex<MRAutomodCaptchaPrototype>(args[1], out var captcha) || captcha.Questions.Count == 0)
        {
            shell.WriteError(Loc.GetString("cmd-mriyaautomodcaptcha-invalid", ("captcha", args[1])));
            return;
        }

        _automod.SendCaptcha(target, captcha, shell.Player);
        shell.WriteLine(Loc.GetString("cmd-mriyaautomodcaptcha-done", ("player", target.Name), ("captcha", captcha.ID)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length switch
        {
            1 => CompletionResult.FromOptions(_player.Sessions.Select(s => s.Name).Order()),
            2 => CompletionResult.FromOptions(_prototype.EnumeratePrototypes<MRAutomodCaptchaPrototype>().Select(p => p.ID).Order()),
            _ => CompletionResult.Empty,
        };
    }
}
