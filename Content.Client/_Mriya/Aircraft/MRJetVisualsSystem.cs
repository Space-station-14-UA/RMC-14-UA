using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Audio.Systems;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// What each jet looks like to the local player, by altitude band:
/// from the ground, low jets are translucent and mid / high ones invisible; from the air every jet is seen
/// (faint when far above or below). Airborne jets draw above everything.
/// A pilot's camera zooms out with altitude; airborne jets are scaled up by the same amount, so only the
/// ground shrinks. The canopy copies its jet; the pilot (sitting in it) isn't drawn.
/// Also the pilot's cockpit loop and the HUD / arrow overlay.
/// </summary>
public sealed class MRJetVisualsSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IOverlayManager _overlays = default!;
    [Dependency] private readonly SpriteSystem _sprite = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;

    private readonly Dictionary<EntityUid, bool> _airbrakeShown = new();

    private const float GroundLowAlpha = 0.45f;
    private const float AirNearAlpha = 0.9f;
    private const float AirFarAlpha = 0.4f;

    /// <summary>Meters of altitude difference still drawn as "near" for pilots.</summary>
    private const float NearAltitude = 300f;

    private readonly Dictionary<EntityUid, (int Depth, Vector2 Scale)> _base = new();
    private EntityUid? _cockpitStream;

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(new MRJetOverlay());
        SubscribeLocalEvent<MRJetComponent, ComponentShutdown>(OnJetShutdown);
        SubscribeLocalEvent<MRJetCanopyComponent, ComponentShutdown>(OnCanopyShutdown);
        SubscribeLocalEvent<MRJetPilotComponent, ComponentShutdown>(OnPilotShutdown);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay<MRJetOverlay>();
        _cockpitStream = _audio.Stop(_cockpitStream);
    }

    private void OnJetShutdown(Entity<MRJetComponent> ent, ref ComponentShutdown args)
    {
        _base.Remove(ent);
    }

    private void OnCanopyShutdown(Entity<MRJetCanopyComponent> ent, ref ComponentShutdown args)
    {
        _base.Remove(ent);
    }

    /// <summary>
    /// Out of the cockpit: draw them again.
    /// </summary>
    private void OnPilotShutdown(Entity<MRJetPilotComponent> ent, ref ComponentShutdown args)
    {
        if (TryComp(ent, out SpriteComponent? sprite))
            _sprite.SetVisible((ent, sprite), true);
    }

    /// <summary>
    /// The local player's jet (if piloting) and the band they see from.
    /// </summary>
    public (EntityUid? Jet, MRAltitudeBand Band, float Altitude) GetViewer()
    {
        if (_player.LocalEntity is { } local &&
            TryComp(local, out MRJetPilotComponent? pilot) &&
            TryComp(pilot.Jet, out MRJetComponent? jet))
        {
            return (pilot.Jet, MRJetHelpers.GetBand(jet), jet.Altitude);
        }

        return (null, MRAltitudeBand.Ground, 0f);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var (ownJet, viewerBand, viewerAltitude) = GetViewer();
        var viewerAirborne = viewerBand != MRAltitudeBand.Ground;
        var zoomScale = GetZoomScale(ownJet);

        var query = EntityQueryEnumerator<MRJetComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out var jet, out var sprite))
        {
            var (baseDepth, baseScale) = GetBase(uid, sprite);
            var band = MRJetHelpers.GetBand(jet);
            var visible = true;
            var alpha = 1f;

            if (band != MRAltitudeBand.Ground && uid != ownJet)
            {
                if (!viewerAirborne)
                {
                    visible = band == MRAltitudeBand.Low;
                    alpha = GroundLowAlpha;
                }
                else
                {
                    alpha = MathF.Abs(jet.Altitude - viewerAltitude) <= NearAltitude ? AirNearAlpha : AirFarAlpha;
                }
            }

            // flying jets keep their on-screen size while a pilot's camera zooms out
            var scale = band != MRAltitudeBand.Ground ? baseScale * zoomScale : baseScale;

            _sprite.SetVisible((uid, sprite), visible);
            _sprite.SetColor((uid, sprite), Color.White.WithAlpha(alpha));
            _sprite.SetDrawDepth((uid, sprite), band == MRAltitudeBand.Ground ? baseDepth : (int) DrawDepth.Overlays);
            _sprite.SetScale((uid, sprite), scale);
            UpdateAirbrake(uid, jet, sprite);
        }

        // canopy: same as its jet, drawn just above it
        var canopies = EntityQueryEnumerator<MRJetCanopyComponent, SpriteComponent>();
        while (canopies.MoveNext(out var uid, out var canopy, out var sprite))
        {
            if (!TryComp(canopy.Jet, out SpriteComponent? jetSprite) || !_base.TryGetValue(canopy.Jet, out var jetBase))
                continue;

            var (_, baseScale) = GetBase(uid, sprite);
            _sprite.SetVisible((uid, sprite), jetSprite.Visible);
            _sprite.SetColor((uid, sprite), jetSprite.Color);
            _sprite.SetDrawDepth((uid, sprite), jetSprite.DrawDepth + 1);
            _sprite.SetScale((uid, sprite), baseScale * (jetSprite.Scale / jetBase.Scale));
        }

        // pilots sit inside: not drawn on the ground under a flying jet
        var pilots = EntityQueryEnumerator<MRJetPilotComponent, SpriteComponent>();
        while (pilots.MoveNext(out var uid, out _, out var sprite))
        {
            _sprite.SetVisible((uid, sprite), false);
        }

        UpdateCockpit(ownJet);
    }

    private void UpdateAirbrake(EntityUid uid, MRJetComponent jet, SpriteComponent sprite)
    {
        if (_airbrakeShown.TryGetValue(uid, out var shown) && shown == jet.AirbrakeOpen)
            return;

        if (!_sprite.LayerMapTryGet((uid, sprite), "airbrake", out var layer, false))
            return;

        _sprite.LayerSetRsiState((uid, sprite), layer, jet.AirbrakeOpen ? jet.AirbrakeOpenState : jet.AirbrakeClosedState);
        _airbrakeShown[uid] = jet.AirbrakeOpen;
    }

    private (int Depth, Vector2 Scale) GetBase(EntityUid uid, SpriteComponent sprite)
    {
        if (!_base.TryGetValue(uid, out var value))
        {
            value = (sprite.DrawDepth, sprite.Scale);
            _base[uid] = value;
        }

        return value;
    }

    /// <summary>
    /// How far the local pilot's camera is zoomed out past the base pilot zoom (1 for everyone else).
    /// Uses the eye's current, smoothly changing zoom.
    /// </summary>
    private float GetZoomScale(EntityUid? ownJet)
    {
        if (ownJet is not { } jetUid ||
            !TryComp(jetUid, out MRJetComponent? jet) ||
            _player.LocalEntity is not { } local ||
            !TryComp(local, out EyeComponent? eye) ||
            jet.PilotZoom.X <= 0)
        {
            return 1f;
        }

        return MathF.Max(1f, eye.Zoom.X / jet.PilotZoom.X);
    }

    /// <summary>
    /// Only the pilot hears it, at any altitude (the outside engine sound is off up high).
    /// </summary>
    private void UpdateCockpit(EntityUid? ownJet)
    {
        var running = ownJet is { } jetUid &&
                      TryComp(jetUid, out MRJetComponent? jet) &&
                      !jet.EngineFailed &&
                      jet.Throttle > 0.02f &&
                      jet.CockpitSound != null;

        if (!running)
        {
            if (_cockpitStream != null)
                _cockpitStream = _audio.Stop(_cockpitStream);

            return;
        }

        if (_cockpitStream != null && Exists(_cockpitStream) || _player.LocalEntity is not { } local)
            return;

        var sound = Comp<MRJetComponent>(ownJet!.Value).CockpitSound;
        var audioParams = sound!.Params.WithVolume(-6f).WithLoop(true);
        _cockpitStream = _audio.PlayGlobal(sound, local, audioParams)?.Entity;
    }
}