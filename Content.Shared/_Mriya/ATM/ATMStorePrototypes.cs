using Robust.Shared.Localization;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._Mriya.ATM;

[Prototype("atmStoreCategory")]
public sealed partial class ATMStoreCategoryPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    [DataField]
    public int Priority;

    [DataField]
    public SpriteSpecifier? Icon;

    [DataField]
    public bool CompatibilityFilter;
}

[Prototype("atmStoreEntry")]
public sealed partial class ATMStoreEntryPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public EntProtoId Proto;

    [DataField(required: true)]
    public ProtoId<ATMStoreCategoryPrototype> Category;

    [DataField(required: true)]
    public int Price;

    [DataField]
    public LocId? Name;

    [DataField]
    public bool Quick;

    [DataField]
    public int MaxPerPurchase = 10;
}
