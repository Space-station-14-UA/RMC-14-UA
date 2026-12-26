using System.Linq;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Server.Player;
using Robust.Shared.Console;

namespace Content.Server._Mriya.Automod;

[AdminCommand(AdminFlags.Ban)]
public sealed partial class MRAutomodResetCommand : LocalizedEntityCommands
{
    [Dependency] private MRAutomodSystem _automod = default!;
    [Dependency] private IPlayerLocator _locator = default!;
    [Dependency] private IPlayerManager _player = default!;

    public override string Command => "mriyaautomodreset";

    public override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1)
        {
            shell.WriteLine(Help);
            return;
        }

        var located = await _locator.LookupIdByNameOrIdAsync(args[0]);
        if (located == null)
        {
            shell.WriteError(Loc.GetString("cmd-mriyaautomodreset-not-found", ("player", args[0])));
            return;
        }

        var key = _automod.Reset(located.UserId) ? "cmd-mriyaautomodreset-done" : "cmd-mriyaautomodreset-clean";
        shell.WriteLine(Loc.GetString(key, ("player", located.Username)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1
            ? CompletionResult.FromOptions(_player.Sessions.Select(s => s.Name).Order())
            : CompletionResult.Empty;
    }
}
