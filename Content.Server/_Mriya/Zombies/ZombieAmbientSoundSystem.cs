using Content.Shared._Mriya.Zombies;
using Content.Shared.Ghost;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Zombies;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Zombies;

public sealed partial class ZombieAmbientSoundSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    private static readonly ProtoId<SoundCollectionPrototype> ZombieSounds = "ZombieScreams";
    private static readonly SoundSpecifier ZombieGroanSound = new SoundCollectionSpecifier(ZombieSounds,
        AudioParams.Default.WithVolume(-8f).WithMaxDistance(12f).WithVariation(0.125f));

    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(80);
    private const float PlayerRange = 16f;

    private readonly HashSet<EntityUid> _candidates = new();
    private readonly HashSet<EntityUid> _nearby = new();
    private TimeSpan _nextGroan;

    public override void Initialize()
    {
        base.Initialize();
        _nextGroan = MinInterval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        if (now < _nextGroan)
            return;

        _nextGroan = now + TimeSpan.FromSeconds(_random.NextFloat((float) MinInterval.TotalSeconds, (float) MaxInterval.TotalSeconds));

        _candidates.Clear();

        var query = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (query.MoveNext(out var player, out _, out var mobState))
        {
            if (TerminatingOrDeleted(player) || HasComp<GhostComponent>(player) || !_mobState.IsAlive(player, mobState))
                continue;

            _nearby.Clear();
            _lookup.GetEntitiesInRange(player, PlayerRange, _nearby);

            foreach (var other in _nearby)
            {
                if (TerminatingOrDeleted(other) || !IsZombie(other))
                    continue;

                if (!TryComp<MobStateComponent>(other, out var zombieState) || !_mobState.IsAlive(other, zombieState))
                    continue;

                _candidates.Add(other);
            }
        }

        if (_candidates.Count == 0)
            return;

        _audio.PlayPvs(ZombieGroanSound, _random.Pick(_candidates));
    }

    private bool IsZombie(EntityUid uid)
    {
        return HasComp<ZombieComponent>(uid) || HasComp<MriyaZombieNPCComponent>(uid);
    }
}
