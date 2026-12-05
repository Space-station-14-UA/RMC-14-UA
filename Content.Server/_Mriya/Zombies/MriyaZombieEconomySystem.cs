using Content.Server._Mriya.Rules.Contact;
using Content.Server._Mriya.Rules.Zombies;
using Content.Server.Gravity;
using Content.Server.Repairable;
using Content.Shared._Mriya.ATM;
using Content.Shared._Mriya.RoundEnd;
using Content.Shared._RMC14.Power;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Prototypes;

namespace Content.Server._Mriya.Zombies;

public sealed class MriyaZombieEconomySystem : EntitySystem
{
    [Dependency] private readonly SharedMindSystem _mind = default!;
    [Dependency] private readonly SharedJobSystem _job = default!;
    [Dependency] private readonly ContactEconomySystem _contactEconomy = default!;

    private const int ZombieKillReward = 15;
    private const int GeneratorRepairReward = 25;
    private const int HealReward = 30;
    private const int CprReward = 5;
    private const int BarricadeRepairReward = 5;

    private const int DoctorMedicHealBonus = 15;
    private const int DoctorMedicCprBonus = 10;
    private const int EngineerGeneratorBonus = 25;
    private const int EngineerBarricadeBonus = 15;
    private const int SpecialAgentKillBonus = 5;

    private static readonly ProtoId<JobPrototype>[] MedicJobs =
    {
        "MMCZombieMedic",
        "MMCZombieDoctor",
    };

    private static readonly ProtoId<JobPrototype>[] EngineerJobs =
    {
        "MMCZombieEngineer",
    };

    private static readonly ProtoId<JobPrototype>[] SpecialAgentJobs =
    {
        "MMCZombieSpecialAgent",
    };

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerHealedOtherEvent>(OnHealedOther);

        SubscribeLocalEvent<PlayerPerformedCprEvent>(OnPerformedCpr);

        SubscribeLocalEvent<PlayerRepairedGeneratorEvent>(OnGeneratorRepaired);

        SubscribeLocalEvent<RepairableComponent, RepairedEvent>(OnRepairableRepaired);

        SubscribeLocalEvent<PlayerRepairedBarricadeEvent>(OnBarricadeRepaired);
    }

    public void OnZombieKilled(EntityUid zombie, EntityUid? origin)
    {
        if (origin is not { } killer || killer == zombie)
            return;

        if (!_mind.TryGetMind(killer, out _, out _))
            return;

        GiveReward(killer, ZombieKillReward);

        if (HasJob(killer, SpecialAgentJobs))
            GiveReward(killer, SpecialAgentKillBonus);
    }

    private void OnHealedOther(PlayerHealedOtherEvent args)
    {
        if (args.Amount <= 0f)
            return;

        if (args.Healer == args.Target)
            return;

        if (!_mind.TryGetMind(args.Healer, out _, out _))
            return;

        GiveReward(args.Healer, HealReward);

        if (HasJob(args.Healer, MedicJobs))
            GiveReward(args.Healer, DoctorMedicHealBonus);
    }

    private void OnPerformedCpr(PlayerPerformedCprEvent args)
    {
        if (args.Healer == args.Target)
            return;

        if (!_mind.TryGetMind(args.Healer, out _, out _))
            return;

        GiveReward(args.Healer, CprReward);

        if (HasJob(args.Healer, MedicJobs))
            GiveReward(args.Healer, DoctorMedicCprBonus);
    }

    private void OnGeneratorRepaired(PlayerRepairedGeneratorEvent args)
    {
        GiveGeneratorReward(args.User);
    }

    private void OnRepairableRepaired(Entity<RepairableComponent> ent, ref RepairedEvent args)
    {
        if (!IsGenerator(ent.Owner))
            return;

        GiveGeneratorReward(args.User);
    }

    private void OnBarricadeRepaired(PlayerRepairedBarricadeEvent args)
    {
        if (!_mind.TryGetMind(args.User, out _, out _))
            return;

        GiveReward(args.User, BarricadeRepairReward);

        if (HasJob(args.User, EngineerJobs))
            GiveReward(args.User, EngineerBarricadeBonus);
    }

    private void GiveGeneratorReward(EntityUid user)
    {
        if (!_mind.TryGetMind(user, out _, out _))
            return;

        GiveReward(user, GeneratorRepairReward);

        if (HasJob(user, EngineerJobs))
            GiveReward(user, EngineerGeneratorBonus);
    }

    private bool IsGenerator(EntityUid uid)
    {
        return HasComp<GravityGeneratorComponent>(uid) || HasComp<RMCFusionReactorComponent>(uid);
    }

    private bool HasJob(EntityUid player, ProtoId<JobPrototype>[] jobs)
    {
        if (!_mind.TryGetMind(player, out var mindId, out _))
            return false;

        if (!_job.MindTryGetJobId(mindId, out var job) || job is null)
            return false;

        foreach (var id in jobs)
        {
            if (job.Value.Id == id.Id)
                return true;
        }

        return false;
    }

    private bool IsOutbreakActive()
    {
        var query = EntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
        return query.MoveNext(out _, out _);
    }

    private void GiveReward(EntityUid player, int amount)
    {
        if (amount == 0 || !IsOutbreakActive())
            return;

        var account = EnsureComp<BankAccountComponent>(player);
        account.Balance += amount;
        Dirty(player, account);

        if (_contactEconomy.TryGetUser(player, out var user))
            _contactEconomy.RecordEarned(user, amount);
    }
}
