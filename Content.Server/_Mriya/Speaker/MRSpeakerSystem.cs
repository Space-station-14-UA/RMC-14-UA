using Content.Server._Mriya.Rules.Zombies;
using Content.Shared._Mriya.Speaker;
using Content.Shared._Mriya.Zombies;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Mriya.Speaker;

public sealed class MRSpeakerSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        MriyaZombieOutbreakRuleComponent? rule = null;
        var rules = EntityQueryEnumerator<MriyaZombieOutbreakRuleComponent>();
        while (rules.MoveNext(out _, out var component))
        {
            if (component.Phase == MriyaZombieOutbreakPhase.None ||
                component.PhaseEndsAt <= TimeSpan.Zero)
            {
                continue;
            }

            rule = component;
            break;
        }

        var now = _timing.CurTime;
        var speakers = EntityQueryEnumerator<MRSpeakerComponent>();
        while (speakers.MoveNext(out var uid, out var speaker))
        {
            if (rule == null)
            {
                speaker.LastAnnouncedPhase = MriyaZombieOutbreakPhase.None;
                speaker.LastAnnouncedPhaseEndsAt = TimeSpan.Zero;
                continue;
            }

            var remaining = rule.PhaseEndsAt - now;
            if (remaining <= TimeSpan.Zero || remaining > speaker.WarningDuration)
                continue;

            if (speaker.LastAnnouncedPhase == rule.Phase &&
                speaker.LastAnnouncedPhaseEndsAt == rule.PhaseEndsAt)
            {
                continue;
            }

            speaker.LastAnnouncedPhase = rule.Phase;
            speaker.LastAnnouncedPhaseEndsAt = rule.PhaseEndsAt;
            _audio.PlayPvs(speaker.Sound, uid);
        }
    }
}
