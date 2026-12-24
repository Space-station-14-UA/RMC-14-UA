using Robust.Shared.Prototypes;

namespace Content.Shared._Mriya.Automod;

/// <summary>
///     Questions that a player has to answer before they can chat again. Used by <see cref="MRAutomodRulePrototype.Captcha"/>.
/// </summary>
[Prototype("mriyaAutomodCaptcha")]
public sealed partial class MRAutomodCaptchaPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    ///     The first one is asked by default, the player can switch between them. Answering any of them is enough.
    /// </summary>
    [DataField(required: true)]
    public List<MRAutomodCaptchaQuestion> Questions = new();

    /// <summary>
    ///     How many wrong answers count as a violation of the rule.
    /// </summary>
    [DataField]
    public int Attempts = 3;

    /// <summary>
    ///     Not answering in this time counts as a violation of the rule. If null, there is no time limit.
    /// </summary>
    [DataField]
    public TimeSpan? TimeLimit;

    /// <summary>
    ///     How long after passing it the captcha can be asked again. If null, it's only passed once.
    /// </summary>
    [DataField]
    public TimeSpan? RepeatAfter;
}

[DataDefinition]
public sealed partial class MRAutomodCaptchaQuestion
{
    [DataField(required: true)]
    public LocId Text;

    /// <summary>
    ///     Accepted answers. Case, punctuation and extra spaces don't matter.
    /// </summary>
    [DataField(required: true)]
    public List<string> Answers = new();
}
