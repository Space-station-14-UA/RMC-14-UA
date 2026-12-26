using Robust.Shared;
using Robust.Shared.Configuration;

namespace Content.Shared._Mriya.Automod;

[CVarDefs]
public sealed partial class MRAutomodCVars : CVars
{
    public static readonly CVarDef<bool> Enabled =
        CVarDef.Create("mriya.automod.enabled", true, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    ///     How many seconds to wait for another violation before a punishment is applied.
    /// </summary>
    public static readonly CVarDef<float> Delay =
        CVarDef.Create("mriya.automod.delay", 10f, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    ///     Mute length in minutes. 0 mutes until an admin resets the player.
    /// </summary>
    public static readonly CVarDef<int> MuteMinutes =
        CVarDef.Create("mriya.automod.mute_minutes", 60, CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> BanShortDays =
        CVarDef.Create("mriya.automod.ban_short_days", 3, CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> BanMediumDays =
        CVarDef.Create("mriya.automod.ban_medium_days", 7, CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> BanLongDays =
        CVarDef.Create("mriya.automod.ban_long_days", 30, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    ///     Skips active admins. De-admin to test the filter on yourself.
    /// </summary>
    public static readonly CVarDef<bool> IgnoreAdmins =
        CVarDef.Create("mriya.automod.ignore_admins", true, CVar.SERVERONLY | CVar.ARCHIVE);
}
