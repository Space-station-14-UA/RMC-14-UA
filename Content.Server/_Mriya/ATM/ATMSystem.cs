using System.Linq;
using Content.Server._RMC14.SupplyDrop;
using Content.Shared._Mriya.ATM;
using Content.Shared._Mriya.Rules.Contact;
using Content.Shared._RMC14.Attachable.Components;
using Content.Shared._RMC14.Weapons.Ranged.Ammo.BulletBox;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Players;
using Content.Shared.Popups;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.Tag;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.ATM;

public sealed class ATMSystem : EntitySystem
{
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly IMapManager _map = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedStackSystem _stack = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SupplyDropSystem _supplyDrop = default!;
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IComponentFactory _compFactory = default!;
    [Dependency] private readonly ItemSlotsSystem _itemSlots = default!;

    private static readonly string[] LinkSyllables =
    {
        "MU", "TH", "UK", "KA", "RI", "ZO", "VE", "NA", "LO", "SY", "XE", "NO", "TE", "RA", "MI", "QU",
    };

    private const string ForYouCategoryName = "ДЛЯ ВАС";

    private const string MagazineSlot = "gun_magazine";

    private const string WeaponsCategoryName = "ЗБРОЯ";

    private static readonly HashSet<string> WeaponCategoryIds = new()
    {
        "ATMLongArms",
        "ATMShortArms",
        "ATMMelee",
    };

    private const int PriceScale = 4;
    private const int MinPrice = 1;

    private static readonly TimeSpan ShopUpdateEvery = TimeSpan.FromSeconds(1);

    private const string FirstAidKit = "CMFirstAidKitFilled";
    private const string TraumaKit = "CMTraumaKit10";
    private const string BurnKit = "CMBurnKit10";

    private TimeSpan _nextShopUpdate;
    private List<ATMShopCategory>? _cachedCategories;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ATMComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<ATMComponent, BeforeActivatableUIOpenEvent>(OnBeforeOpen);
        SubscribeLocalEvent<ATMComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);

        Subs.BuiEvents<ATMComponent>(ATMUIKey.Key, subs =>
        {
            subs.Event<ATMBuyMsg>(OnBuy);
            subs.Event<ATMWithdrawMsg>(OnWithdraw);
        });
    }

    private void OnMapInit(Entity<ATMComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.TerminalNumber = _random.Next(1, 100);
        var a = _random.Pick(LinkSyllables);
        var b = _random.Pick(LinkSyllables);
        var c = _random.Pick(LinkSyllables);
        ent.Comp.LinkCode = $"{a}-{b}-{c}{_random.Next(10, 100)}";
    }

    private void OnPlayerAttached(PlayerAttachedEvent ev)
    {
        EnsureComp<BankAccountComponent>(ev.Entity);
    }

    private void OnBeforeOpen(Entity<ATMComponent> ent, ref BeforeActivatableUIOpenEvent args)
    {
        foreach (var other in _ui.GetActors(ent.Owner, ATMUIKey.Key).ToList())
        {
            if (other != args.User)
                _ui.CloseUi(ent.Owner, ATMUIKey.Key, other);
        }

        EnsureComp<BankAccountComponent>(args.User);
        SendState(ent, args.User);
    }

    private void OnInteractUsing(Entity<ATMComponent> ent, ref InteractUsingEvent args)
    {
        if (!TryComp(args.User, out BankAccountComponent? account))
            return;

        if (!TryComp(args.Used, out StackComponent? stack) || stack.StackTypeId != "Dollar")
            return;

        var count = _stack.GetCount(args.Used, stack);
        account.Balance += count;
        QueueDel(args.Used);
        args.Handled = true;
        _popup.PopupEntity($"Внесено {count}$.", args.User, args.User);
        SendState(ent, args.User);
    }

    private void OnBuy(Entity<ATMComponent> ent, ref ATMBuyMsg args)
    {
        if (args.Category < 0 || args.Entry < 0)
            return;

        var categories = BuildCategories(ent, args.Actor);
        if (args.Category >= categories.Count)
            return;

        var entries = categories[args.Category].Entries;
        if (args.Entry >= entries.Count)
            return;

        var account = EnsureComp<BankAccountComponent>(args.Actor);
        var order = entries[args.Entry];

        if (account.Balance < order.Cost)
        {
            _popup.PopupEntity("Недостатньо коштів.", args.Actor, args.Actor);
            return;
        }

        account.Balance -= order.Cost;
        _audio.PlayPvs(ent.Comp.PurchaseSound, ent.Owner);

        var crate = Spawn(order.Case, MapCoordinates.Nullspace);

        var coords = _transform.GetMapCoordinates(args.Actor);
        const float skyFall = 5f;
        const float drop = 5f;
        _supplyDrop.LaunchSupplyDrop(crate, coords, skyFall, drop, TimeSpan.FromSeconds(skyFall + drop));
        _popup.PopupEntity("Замовлення прийнято. Дивіться догори.", args.Actor, args.Actor);

        SendState(ent, args.Actor);
    }

    private void OnWithdraw(Entity<ATMComponent> ent, ref ATMWithdrawMsg args)
    {
        var account = EnsureComp<BankAccountComponent>(args.Actor);

        var amount = Math.Min(args.Amount, account.Balance);
        if (amount <= 0)
        {
            _popup.PopupEntity("Недостатньо коштів.", args.Actor, args.Actor);
            return;
        }

        account.Balance -= amount;

        var cash = Spawn("RMCSpaceCash1", _transform.GetMapCoordinates(args.Actor));
        if (TryComp(cash, out StackComponent? stack))
            _stack.SetCount(cash, amount, stack);

        _hands.PickupOrDrop(args.Actor, cash);
        _popup.PopupEntity($"Знято {amount}$.", args.Actor, args.Actor);

        SendState(ent, args.Actor);
    }

    private void SendState(Entity<ATMComponent> ent, EntityUid actor)
    {
        var account = EnsureComp<BankAccountComponent>(actor);
        _ui.SetUiState(ent.Owner, ATMUIKey.Key, BuildState(ent, actor, account));
    }

    private ATMBuiState BuildState(Entity<ATMComponent> ent, EntityUid actor, BankAccountComponent account)
    {
        var categories = new List<ATMBuiCategory>();

        foreach (var category in BuildCategories(ent, actor))
        {
            var entries = new List<ATMBuiEntry>();
            foreach (var entry in category.Entries)
                entries.Add(new ATMBuiEntry(entry.Name, entry.Cost, entry.Preview ?? entry.Case));

            categories.Add(new ATMBuiCategory(category.Name, entries));
        }

        var mapId = _transform.GetMapId(ent.Owner);
        var mapName = "НЕВІДОМО";
        if (mapId != MapId.Nullspace)
        {
            var mapUid = _map.GetMapEntityId(mapId);
            var name = mapUid.IsValid() ? Name(mapUid) : string.Empty;
            if (!string.IsNullOrEmpty(name))
                mapName = name.ToUpperInvariant();
        }

        return new ATMBuiState(account.Balance, Name(account.Owner), mapName, ent.Comp.TerminalNumber, ent.Comp.LinkCode, categories);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        _cachedCategories = null;
    }

    private List<ATMShopCategory> BuildCategories(Entity<ATMComponent> ent, EntityUid user)
    {
        var baseCategories = _cachedCategories ??= BuildContactCategories();

        var allEntries = new List<ATMShopEntry>();
        foreach (var category in baseCategories)
            allEntries.AddRange(category.Entries);

        var result = new List<ATMShopCategory>(baseCategories.Count + 1)
        {
            BuildForYouCategory(user, allEntries),
        };
        result.AddRange(baseCategories);

        return result;
    }

    private List<ATMShopCategory> BuildContactCategories()
    {
        var soldProtos = new HashSet<string>();

        var entriesByCategory = new Dictionary<string, List<ATMShopEntry>>();

        foreach (var entry in _proto.EnumeratePrototypes<ATMStoreEntryPrototype>())
        {
            if (!_proto.TryIndex(entry.Proto, out _))
                continue;

            if (!soldProtos.Add(entry.Proto.Id))
                continue;

            var name = entry.Name is { } loc && !string.IsNullOrEmpty(loc.Id)
                ? Loc.GetString(loc)
                : ProtoName(entry.Proto);

            var atmEntry = new ATMShopEntry
            {
                Name = name,
                Cost = ScalePrice(entry.Price),
                Case = entry.Proto,
                Preview = entry.Proto,
            };

            if (!entriesByCategory.TryGetValue(entry.Category.Id, out var list))
                entriesByCategory[entry.Category.Id] = list = new List<ATMShopEntry>();

            list.Add(atmEntry);
        }

        var ordered = _proto.EnumeratePrototypes<ATMStoreCategoryPrototype>().OrderBy(c => c.Priority).ToList();

        var categories = new List<ATMShopCategory>();
        var weapons = new List<ATMShopEntry>();
        var weaponsPriority = int.MaxValue;

        foreach (var category in ordered)
        {
            if (!entriesByCategory.TryGetValue(category.ID, out var list) || list.Count == 0)
                continue;

            if (WeaponCategoryIds.Contains(category.ID))
            {
                weapons.AddRange(list);
                weaponsPriority = Math.Min(weaponsPriority, category.Priority);
                continue;
            }

            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            categories.Add(new ATMShopCategory { Name = Loc.GetString(category.Name), Entries = list });
        }

        if (weapons.Count > 0)
        {
            weapons.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

            var insertAt = 0;
            foreach (var category in ordered)
            {
                if (category.Priority >= weaponsPriority)
                    break;

                if (WeaponCategoryIds.Contains(category.ID))
                    continue;

                if (entriesByCategory.TryGetValue(category.ID, out var l) && l.Count > 0)
                    insertAt++;
            }

            insertAt = Math.Min(insertAt, categories.Count);
            categories.Insert(insertAt, new ATMShopCategory { Name = WeaponsCategoryName, Entries = weapons });
        }

        return categories;
    }

    private static int ScalePrice(int price)
    {
        return Math.Max(MinPrice, (int)Math.Round(price * (double)PriceScale));
    }

    private string ProtoName(EntProtoId proto)
    {
        return _proto.TryIndex(proto, out var p) ? p.Name : proto.Id;
    }

    private ATMShopCategory BuildForYouCategory(EntityUid user, List<ATMShopEntry> allEntries)
    {
        var entries = new List<ATMShopEntry>();
        var added = new HashSet<string>();

        foreach (var kitId in RecommendedMedicalKits(user))
        {
            var entry = FindEntry(allEntries, kitId);
            if (entry != null && added.Add(kitId))
                entries.Add(entry);
        }

        if (allEntries.Count > 0)
        {
            var whitelists = new List<EntityWhitelist>();
            var bulletTypes = new HashSet<string>();

            foreach (var item in ContactStoreHelpers.EnumerateCarried(EntityManager, user))
            {
                if (TryComp(item, out RefillableByBulletBoxComponent? refill) && refill.BulletType is { } carriedType)
                    bulletTypes.Add(carriedType.Id);

                if (!HasComp<GunComponent>(item))
                    continue;

                if (TryComp(item, out ItemSlotsComponent? slots) &&
                    _itemSlots.TryGetSlot(item, MagazineSlot, out var magSlot, slots))
                {
                    if (magSlot.Whitelist != null)
                        whitelists.Add(magSlot.Whitelist);

                    if (magSlot.Item is { } loaded &&
                        TryComp(loaded, out RefillableByBulletBoxComponent? loadedRefill) &&
                        loadedRefill.BulletType is { } loadedType)
                    {
                        bulletTypes.Add(loadedType.Id);
                    }
                }

                if (TryComp(item, out BallisticAmmoProviderComponent? ballistic) && ballistic.Whitelist != null)
                    whitelists.Add(ballistic.Whitelist);

                if (TryComp(item, out AttachableHolderComponent? holder))
                {
                    foreach (var slot in holder.Slots.Values)
                    {
                        if (!slot.Locked && slot.Whitelist != null)
                            whitelists.Add(slot.Whitelist);
                    }
                }
            }

            if (whitelists.Count > 0 || bulletTypes.Count > 0)
            {
                foreach (var entry in allEntries)
                {
                    if (_proto.TryIndex(entry.Case, out var proto) &&
                        whitelists.Any(w => MatchesProto(w, proto)) &&
                        proto.TryGetComponent(out RefillableByBulletBoxComponent? refill, _compFactory) &&
                        refill.BulletType is { } type)
                    {
                        bulletTypes.Add(type.Id);
                    }
                }

                foreach (var entry in allEntries)
                {
                    if (!_proto.TryIndex(entry.Case, out var proto))
                        continue;

                    if (!IsAmmoProto(proto))
                        continue;

                    if (!IsCompatible(proto, whitelists, bulletTypes))
                        continue;

                    if (added.Add(entry.Case.Id))
                        entries.Add(entry);
                }
            }
        }

        return new ATMShopCategory { Name = ForYouCategoryName, Entries = entries };
    }

    private static ATMShopEntry? FindEntry(List<ATMShopEntry> entries, string protoId)
    {
        foreach (var entry in entries)
        {
            if (entry.Case.Id == protoId)
                return entry;
        }

        return null;
    }

    private List<string> RecommendedMedicalKits(EntityUid user)
    {
        var kits = new List<string>();
        if (!TryComp(user, out DamageableComponent? damageable))
            return kits;

        var brute = GetDamageGroup(damageable, "Brute");
        var burn = GetDamageGroup(damageable, "Burn");
        var total = GetTotalDamage(damageable);

        if (total <= 0f)
            return kits;

        kits.Add(FirstAidKit);

        if (brute > 0f)
            kits.Add(TraumaKit);

        if (burn > 0f)
            kits.Add(BurnKit);

        return kits;
    }

    private static float GetDamageGroup(DamageableComponent damageable, string groupId)
    {
        return damageable.DamagePerGroup.TryGetValue(groupId, out var value) ? value.Float() : 0f;
    }

    private static float GetTotalDamage(DamageableComponent damageable)
    {
        var total = 0f;
        foreach (var (_, value) in damageable.Damage.DamageDict)
        {
            if (value > 0)
                total += value.Float();
        }

        return total;
    }

    private bool IsCompatible(EntityPrototype proto, List<EntityWhitelist> whitelists, HashSet<string> bulletTypes, int depth = 0)
    {
        if (whitelists.Any(w => MatchesProto(w, proto)))
            return true;

        if (proto.TryGetComponent(out BulletBoxComponent? box, _compFactory) && bulletTypes.Contains(box.BulletType.Id))
            return true;

        if (depth >= 2 || !proto.TryGetComponent(out StorageFillComponent? fill, _compFactory))
            return false;

        foreach (var content in fill.Contents)
        {
            if (content.PrototypeId is { } id &&
                _proto.TryIndex(id, out var inner) &&
                IsCompatible(inner, whitelists, bulletTypes, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsAmmoProto(EntityPrototype proto, int depth = 0)
    {
        if (proto.TryGetComponent(out GunComponent? _, _compFactory))
            return false;

        if (proto.TryGetComponent(out BallisticAmmoProviderComponent? _, _compFactory))
            return true;

        if (proto.TryGetComponent(out BulletBoxComponent? _, _compFactory))
            return true;

        if (depth >= 2 || !proto.TryGetComponent(out StorageFillComponent? fill, _compFactory))
            return false;

        foreach (var content in fill.Contents)
        {
            if (content.PrototypeId is { } id &&
                _proto.TryIndex(id, out var inner) &&
                IsAmmoProto(inner, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesProto(EntityWhitelist whitelist, EntityPrototype proto)
    {
        var checks = new List<bool>();

        if (whitelist.Tags is { Count: > 0 } tags)
        {
            var protoTags = proto.TryGetComponent(out TagComponent? tagComp, _compFactory)
                ? tagComp.Tags
                : new HashSet<ProtoId<TagPrototype>>();

            checks.Add(whitelist.RequireAll ? tags.All(protoTags.Contains) : tags.Any(protoTags.Contains));
        }

        if (whitelist.Components is { Length: > 0 } comps)
        {
            checks.Add(whitelist.RequireAll
                ? comps.All(proto.Components.ContainsKey)
                : comps.Any(proto.Components.ContainsKey));
        }

        return whitelist.RequireAll
            ? checks.Count > 0 && checks.All(c => c)
            : checks.Any(c => c);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var time = _timing.CurTime;

        var query = EntityQueryEnumerator<BankAccountComponent>();
        while (query.MoveNext(out var uid, out var account))
        {
            if (account.NextGain == default)
                account.NextGain = time + account.GainEvery;

            if (time < account.NextGain)
                continue;

            account.NextGain = time + account.GainEvery;
            account.Balance += account.GainAmount;
        }

        if (time < _nextShopUpdate)
            return;

        _nextShopUpdate = time + ShopUpdateEvery;

        var shopQuery = EntityQueryEnumerator<ATMComponent>();
        while (shopQuery.MoveNext(out var uid, out var atm))
        {
            foreach (var actor in _ui.GetActors(uid, ATMUIKey.Key).ToList())
                SendState((uid, atm), actor);
        }
    }
}
