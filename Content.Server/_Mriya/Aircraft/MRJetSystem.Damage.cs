using Content.Shared._Mriya.Aircraft;
using Content.Shared._RMC14.Repairable;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Tools.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using System.Linq;

namespace Content.Server._Mriya.Aircraft;

/// <summary>
/// Per-part health. Warheads call <see cref="HitJet"/>, which rolls what got hit.
/// Damage taken on the ground (bullets, explosions) goes to the fuselage.
/// Welding on the ground repairs the most damaged part, one chunk per do-after, and keeps going.
/// </summary>
public sealed partial class MRJetSystem
{
    [Dependency] private readonly IPrototypeManager _prototype = default!;
    [Dependency] private readonly DamageableSystem _damageable = default!;
    [Dependency] private readonly SharedToolSystem _tool = default!;
    [Dependency] private readonly RMCRepairableSystem _repairable = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;

    /// <summary>Lets <see cref="HitPilot"/> through the "flying pilots can't be hurt" block.</summary>
    private bool _pilotDamageAllowed;

    private void InitializeDamage()
    {
        SubscribeLocalEvent<MRJetComponent, DamageChangedEvent>(OnJetDamageChanged);
        SubscribeLocalEvent<MRJetComponent, InteractUsingEvent>(OnJetInteractUsing);
        SubscribeLocalEvent<MRJetComponent, MRJetRepairDoAfterEvent>(OnRepairDoAfter);
    }

    private static void InitParts(MRJetComponent jet)
    {
        foreach (var (part, max) in jet.PartMaxHealth)
        {
            jet.PartHealth.TryAdd(part, max);
        }
    }

    #region Hits

    /// <summary>
    /// A warhead went off close enough to hurt. <paramref name="he"/> is its strength:
    /// it becomes the damage dealt to whatever the roll picks (±25%).
    /// </summary>
    public MRJetHit HitJet(Entity<MRJetComponent> jet, float he)
    {
        if (jet.Comp.Crashed)
            return MRJetHit.Nothing;

        var hit = RollHit(jet.Comp);
        var damage = he * _random.NextFloat(0.75f, 1.25f);
        switch (hit)
        {
            case MRJetHit.Nothing:
                break;
            case MRJetHit.Pilot:
                HitPilot(jet, damage);
                break;
            case MRJetHit.Electronics:
                DamagePart(jet, _random.Prob(0.5f) ? MRJetPart.Radar : MRJetPart.Optics, damage);
                break;
            case MRJetHit.Fuselage:
                DamagePart(jet, MRJetPart.Fuselage, damage);
                break;
            case MRJetHit.Engine:
                DamagePart(jet, MRJetPart.Engine, damage);
                break;
            case MRJetHit.FuelTank:
                DamagePart(jet, MRJetPart.FuelTank, damage);
                break;
            case MRJetHit.Steering:
                DamagePart(jet, MRJetPart.Steering, damage);
                break;
        }

        return hit;
    }

    private MRJetHit RollHit(MRJetComponent jet)
    {
        var total = 0;
        foreach (var weight in jet.HitWeights.Values)
        {
            total += Math.Max(0, weight);
        }

        if (total <= 0)
            return MRJetHit.Fuselage;

        var roll = _random.Next(total);
        foreach (var (hit, weight) in jet.HitWeights)
        {
            roll -= Math.Max(0, weight);
            if (roll < 0)
                return hit;
        }

        return MRJetHit.Fuselage;
    }

    private void HitPilot(Entity<MRJetComponent> jet, float damage)
    {
        var crew = MRJetHelpers.Crew(jet.Comp).ToList();
        if (crew.Count == 0 || !_prototype.TryIndex(jet.Comp.PilotDamageType, out var type))
            return;

        var victim = _random.Pick(crew);
        var spec = new DamageSpecifier(type, damage * jet.Comp.PilotDamageScale);
        _pilotDamageAllowed = true;
        try
        {
            _damageable.TryChangeDamage(victim, spec);
        }
        finally
        {
            _pilotDamageAllowed = false;
        }

        _popup.PopupEntity(Loc.GetString("mriya-jet-hit-pilot"), victim, victim, PopupType.LargeCaution);
    }

    /// <summary>
    /// Takes health off one part. At 0 the part is destroyed (engine stops, fuselage starts spinning...).
    /// A fuselage at 0 on the ground, or overkilled past <see cref="MRJetComponent.FuselageOverkill"/> in the air, blows up.
    /// </summary>
    public void DamagePart(Entity<MRJetComponent> jet, MRJetPart part, float amount)
    {
        var c = jet.Comp;
        if (c.Crashed || amount <= 0f || !c.PartMaxHealth.TryGetValue(part, out var max))
            return;

        var before = c.PartHealth.GetValueOrDefault(part, max);
        var after = MathF.Max(before - amount, -max);
        c.PartHealth[part] = after;
        Dirty(jet);

        if (part == MRJetPart.Fuselage &&
            (after <= -max * c.FuselageOverkill || after <= 0f && c.State == MRJetState.Grounded))
        {
            var band = MRJetHelpers.GetBand(c);
            Crash(jet, groundExplosion: band is MRAltitudeBand.Ground or MRAltitudeBand.Low);
            return;
        }

        if (before <= 0f || after > 0f)
            return;

        if (c.Pilot is { } pilot)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-part-destroyed", ("part", PartName(part))),
                pilot, pilot, PopupType.LargeCaution);
        }

        switch (part)
        {
            case MRJetPart.Fuselage:
                c.FuselageBroken = true;
                Dirty(jet);
                break;
            case MRJetPart.Engine:
                c.EngineFailed = true;
                StopEngine(jet);
                break;
        }
    }

    /// <summary>
    /// Damage on the jet's damageable pool is converted and the pool zeroed again.
    /// On the ground it lands on the fuselage; flying low it rolls like a warhead hit.
    /// </summary>
    private void OnJetDamageChanged(Entity<MRJetComponent> ent, ref DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.DamageDelta is not { } delta || ent.Comp.Crashed)
            return;

        var total = (float) delta.GetTotal() * ent.Comp.GroundDamageScale;
        _damageable.SetAllDamage(ent, args.Damageable, 0);

        if (total <= 0f)
            return;

        if (ent.Comp.State == MRJetState.Airborne)
            HitJet(ent, total);
        else
            DamagePart(ent, MRJetPart.Fuselage, total);
    }

    private string PartName(MRJetPart part)
    {
        return Loc.GetString($"mriya-jet-part-{part.ToString().ToLowerInvariant()}");
    }

    #endregion

    #region Repair

    private void OnJetInteractUsing(Entity<MRJetComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_tool.HasQuality(args.Used, ent.Comp.RepairQuality))
            return;

        args.Handled = true;
        var user = args.User;

        if (ent.Comp.State != MRJetState.Grounded || ent.Comp.Speed > 0.5f)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-repair-moving"), ent, user, PopupType.SmallCaution);
            return;
        }

        if (MostDamagedPart(ent.Comp) == null)
        {
            _popup.PopupEntity(Loc.GetString("mriya-jet-repair-not-damaged", ("jet", ent)), ent, user, PopupType.SmallCaution);
            return;
        }

        if (!_repairable.UseFuel(args.Used, user, ent.Comp.RepairFuel, true))
            return;

        StartRepair(ent, user, args.Used);
    }

    private void StartRepair(Entity<MRJetComponent> ent, EntityUid user, EntityUid used)
    {
        var doAfter = new DoAfterArgs(EntityManager, user, ent.Comp.RepairDelay, new MRJetRepairDoAfterEvent(), ent, ent, used)
        {
            NeedHand = true,
            BreakOnMove = true,
            BlockDuplicate = true,
            DuplicateCondition = DuplicateConditions.SameEvent,
        };

        if (_doAfter.TryStartDoAfter(doAfter))
            _popup.PopupEntity(Loc.GetString("mriya-jet-repair-start", ("jet", ent)), ent, user);
    }

    private void OnRepairDoAfter(Entity<MRJetComponent> ent, ref MRJetRepairDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Used is not { } used)
            return;

        args.Handled = true;
        var c = ent.Comp;
        if (c.State != MRJetState.Grounded ||
            MostDamagedPart(c) is not { } part ||
            !_repairable.UseFuel(used, args.User, c.RepairFuel))
        {
            return;
        }

        var max = c.PartMaxHealth[part];
        var health = MathF.Min(max, c.PartHealth.GetValueOrDefault(part, max) + c.RepairAmount);
        c.PartHealth[part] = health;

        if (health > 0f)
        {
            if (part == MRJetPart.Engine)
                c.EngineFailed = false;
            else if (part == MRJetPart.Fuselage)
                c.FuselageBroken = false;
        }

        Dirty(ent);
        _audio.PlayPvs(c.RepairSound, ent);
        _popup.PopupEntity(Loc.GetString("mriya-jet-repair-part",
                ("part", PartName(part)),
                ("percent", (int) MathF.Round(MRJetHelpers.PartRatio(c, part) * 100))),
            ent, args.User);

        if (MostDamagedPart(c) != null)
            StartRepair(ent, args.User, used);
    }

    /// <summary>Lowest health fraction first, so a destroyed part gets fixed before scratches.</summary>
    private static MRJetPart? MostDamagedPart(MRJetComponent jet)
    {
        MRJetPart? worst = null;
        var worstRatio = 1f;
        foreach (var part in jet.PartMaxHealth.Keys)
        {
            var ratio = MRJetHelpers.PartRatio(jet, part, clamp: false);
            if (ratio >= worstRatio)
                continue;

            worst = part;
            worstRatio = ratio;
        }

        return worst;
    }

    #endregion
}