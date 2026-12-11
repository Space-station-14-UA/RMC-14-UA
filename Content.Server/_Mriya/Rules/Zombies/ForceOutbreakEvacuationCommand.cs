using Content.Server._Mriya.Rules.Zombies;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Toolshed;

namespace Content.Server._Mriya.Rules.Zombies;

[ToolshedCommand, AdminCommand(AdminFlags.Round)]
public sealed class ForceOutbreakEvacuationCommand : ToolshedCommand
{
    [CommandImplementation]
    public void Run(IInvocationContext ctx)
    {
        if (!Sys<MriyaZombieOutbreakRuleSystem>().ForceEvacuation())
        {
            ctx.WriteLine("Режим MRZombieOutbreak не активний.");
            return;
        }

        ctx.WriteLine("Почато евакуацію.");
    }
}
