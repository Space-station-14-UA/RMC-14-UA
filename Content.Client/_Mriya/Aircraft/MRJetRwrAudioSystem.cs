using Content.Shared._Mriya.Aircraft;
using Robust.Client.Player;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Pilot-only RWR tones: a ping when a new radar starts painting you, a fast beep while someone is locked on.
/// </summary>
public sealed class MRJetRwrAudioSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;

    private readonly HashSet<NetEntity> _known = new();
    private readonly HashSet<NetEntity> _current = new();
    private TimeSpan _nextLockBeep;

    public override void FrameUpdate(float frameTime)
    {
        if (_player.LocalEntity is not { } local ||
            !TryComp(local, out MRJetPilotComponent? pilot) ||
            !TryComp(pilot.Jet, out MRJetRadarComponent? radar))
        {
            _known.Clear();
            return;
        }

        _current.Clear();
        var locked = false;
        var fresh = false;
        foreach (var contact in radar.Rwr)
        {
            _current.Add(contact.Source);
            // lock, optical missile warning or a missile's own radar
            if (contact.Level >= MRRwrLevel.Launch)
                locked = true;

            if (_known.Add(contact.Source))
                fresh = true;
        }

        _known.IntersectWith(_current);

        if (fresh)
            _audio.PlayGlobal(radar.RwrSearchSound, local);

        if (locked && _timing.RealTime >= _nextLockBeep)
        {
            _audio.PlayGlobal(radar.RwrLockSound, local);
            _nextLockBeep = _timing.RealTime + radar.RwrLockInterval;
        }
    }
}