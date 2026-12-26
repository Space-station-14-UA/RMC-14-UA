using Robust.Shared.Prototypes;

namespace Content.Shared._Mriya.Automod;

[Prototype("mriyaAutomodRule")]
public sealed partial class MRAutomodRulePrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    ///     Why this is a violation. Shown to the player and used in the ban reason.
    /// </summary>
    [DataField(required: true)]
    public LocId Reason;

    /// <summary>
    ///     Forbidden words or phrases, case-insensitive, matched as whole words.
    ///     Use * at the start and/or end to match any prefix/suffix: "word*", "*word*".
    /// </summary>
    [DataField]
    public List<string> Words = new();

    /// <summary>
    ///     Raw regular expressions for anything <see cref="Words"/> can't express.
    /// </summary>
    [DataField]
    public List<string> Regexes = new();

    /// <summary>
    ///     Harmless words that would otherwise be caught by a wildcard. Same syntax as <see cref="Words"/>.
    /// </summary>
    [DataField]
    public List<string> Exceptions = new();

    [DataField]
    public MRAutomodPunishment MinPunishment = MRAutomodPunishment.Notice;

    [DataField]
    public MRAutomodPunishment MaxPunishment = MRAutomodPunishment.BanLong;

    /// <summary>
    ///     Minimum punishment if the word was disguised to get past the filter ("w.o.r.d", "w0rd", mixed alphabets).
    ///     Overrides both limits above. If null, a disguised word is punished like a normal one.
    /// </summary>
    [DataField]
    public MRAutomodPunishment? BypassMinPunishment;

    /// <summary>
    ///     If set, the player has to pass this captcha instead of being punished right away.
    ///     The message is always blocked, and the rule no longer applies to them once they pass.
    /// </summary>
    [DataField]
    public ProtoId<MRAutomodCaptchaPrototype>? Captcha;

    /// <summary>
    ///     Whether the violating message is stopped from being sent.
    /// </summary>
    [DataField]
    public bool BlockMessage = true;

    /// <summary>
    ///     Check speech, whispers, radio and emotes.
    /// </summary>
    [DataField("ic")]
    public bool IC = true;

    /// <summary>
    ///     Check OOC, LOOC and dead chat.
    /// </summary>
    [DataField("ooc")]
    public bool OOC = true;
}

/// <summary>
///     Punishments in order of severity.
/// </summary>
public enum MRAutomodPunishment : byte
{
    Notice,
    Mute,
    BanShort,
    BanMedium,
    BanLong,
}
