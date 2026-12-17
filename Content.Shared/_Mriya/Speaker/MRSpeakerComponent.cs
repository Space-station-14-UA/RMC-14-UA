using Content.Shared._Mriya.Zombies;
using Robust.Shared.Audio;

namespace Content.Shared._Mriya.Speaker;

[RegisterComponent]
public sealed partial class MRSpeakerComponent : Component
{
    [DataField(required: true)]
    public SoundSpecifier Sound = default!;

    [DataField]
    public TimeSpan WarningDuration = TimeSpan.FromSeconds(5);

    public MriyaZombieOutbreakPhase LastAnnouncedPhase;
    public TimeSpan LastAnnouncedPhaseEndsAt;
}
