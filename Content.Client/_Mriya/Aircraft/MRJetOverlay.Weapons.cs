using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Content.Shared._RMC14.Rangefinder;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Selected weapon + cue + countermeasures (under the altitude tape), CCIP pipper, laser spots, gun tracers.
/// </summary>
public sealed partial class MRJetOverlay
{
    [Dependency] private readonly IPrototypeManager _prototype = default!;
    [Dependency] private readonly IComponentFactory _compFactory = default!;

    private static readonly Color TracerColor = Color.FromHex("#FFE14D");
    private static readonly Color LaserColor = Color.FromHex("#FF3B3B");
    private static readonly Color GroundLaserColor = Color.FromHex("#FF9A3C");

    private MRJetTracerSystem? _tracers;

    private void DrawWeapons(DrawingHandleScreen handle, EntityUid uid, MRJetComponent jet, Vector2 at)
    {
        if (!_entities.TryGetComponent(uid, out MRJetWeaponsComponent? weapons))
            return;

        var line = _font.GetLineHeight(1f) + 2f;
        string? cue = null;
        var cueColor = HudColor;

        if (weapons.GunSelected)
        {
            var color = weapons.GunAmmo == 0 ? CautionColor : HudColor;
            Text(handle, _font, Loc.GetString("mriya-jet-weapon-gun", ("ammo", weapons.GunAmmo)), at, color, 0f, 0f);
            if (!_input.ShowCcip)
                cue = "mriya-jet-weapon-ccip-hint";
        }
        else if (SelectedOrdnance(weapons, out var name, out var missile, out var bomb))
        {
            Text(handle, _font, Loc.GetString("mriya-jet-weapon-selected", ("name", name), ("count", weapons.SelectedCount)),
                at, HudColor, 0f, 0f);

            if (missile != null)
            {
                cue = weapons.Ready
                    ? missile.Seeker == MRMissileSeeker.Infrared ? "mriya-jet-weapon-tone" : "mriya-jet-weapon-shoot"
                    : missile.Seeker switch
                    {
                        MRMissileSeeker.Infrared => "mriya-jet-weapon-no-tone",
                        MRMissileSeeker.SemiActive => "mriya-jet-weapon-no-lock",
                        _ => "mriya-jet-weapon-maddog",
                    };
                cueColor = weapons.Ready ? HudColor : CautionColor;
            }
            else if (bomb is { LaserGuided: true })
            {
                cue = weapons.Ready ? "mriya-jet-weapon-laser" : "mriya-jet-weapon-no-laser";
                cueColor = weapons.Ready ? HudColor : CautionColor;
            }
            else if (!_input.ShowCcip)
            {
                cue = "mriya-jet-weapon-ccip-hint";
            }
        }
        else
        {
            Text(handle, _font, Loc.GetString("mriya-jet-weapon-none"), at, CautionColor, 0f, 0f);
        }

        if (cue != null)
        {
            at.Y += line;
            var blink = weapons.Ready && (int) (_timing.RealTime.TotalSeconds * 3) % 2 == 0;
            if (cueColor != HudColor || !weapons.Ready || blink)
                Text(handle, _font, Loc.GetString(cue), at, cueColor, 0f, 0f);
        }

        at.Y += line;
        var cmColor = weapons.Flares == 0 || weapons.Chaff == 0 ? CautionColor : HudColor;
        Text(handle, _fontSmall, Loc.GetString("mriya-jet-weapon-countermeasures",
            ("flares", weapons.Flares), ("chaff", weapons.Chaff)), at, cmColor, 0f, 0f);

        if (weapons.LaserOn)
        {
            at.Y += line;
            Text(handle, _fontSmall,
                Loc.GetString(weapons.LaserMasked ? "mriya-jet-weapon-laser-masked" : "mriya-jet-weapon-laser-on"),
                at, weapons.LaserMasked ? CautionColor : LaserColor, 0f, 0f);
        }

        DrawLasers(handle, uid, weapons);
        DrawCcip(handle, uid, jet, weapons);
    }

    private bool SelectedOrdnance(MRJetWeaponsComponent weapons, out string name, out MRMissileComponent? missile, out MRBombComponent? bomb)
    {
        name = string.Empty;
        missile = null;
        bomb = null;
        if (weapons.Selected is not { } selected ||
            weapons.SelectedCount == 0 ||
            !_prototype.TryIndex(selected, out var itemProto) ||
            !itemProto.TryGetComponent(out MRMissileItemComponent? item, _compFactory) ||
            !_prototype.TryIndex(item.Missile, out var ordnance))
        {
            return false;
        }

        name = Loc.GetString(item.HudName);
        ordnance.TryGetComponent(out missile, _compFactory);
        ordnance.TryGetComponent(out bomb, _compFactory);
        return missile != null || bomb != null;
    }

    /// <summary>
    /// Continuously computed impact point for the gun or the selected bomb / rocket, same ballistics as the server.
    /// Toggled with V.
    /// </summary>
    private void DrawCcip(DrawingHandleScreen handle, EntityUid uid, MRJetComponent jet, MRJetWeaponsComponent weapons)
    {
        if (!_input.ShowCcip || jet.State != MRJetState.Airborne ||
            !_entities.TryGetComponent(uid, out TransformComponent? xform))
        {
            return;
        }

        float launch;
        float gravity;
        float maxTime;
        bool followNose;
        if (weapons.GunSelected)
        {
            launch = weapons.GunMuzzleSpeed;
            gravity = weapons.GunGravity;
            maxTime = weapons.GunLifetime;
            followNose = true;
        }
        else if (SelectedOrdnance(weapons, out _, out _, out var bomb) && bomb != null)
        {
            launch = bomb.LaunchSpeed;
            gravity = bomb.Gravity;
            maxTime = (float) bomb.Lifetime.TotalSeconds;
            followNose = bomb.FollowNose;
        }
        else
        {
            return;
        }

        var (pos, rot) = _transform.GetWorldPositionRotation(xform);
        var speed = jet.Speed + launch;
        var vz = MRBallistics.LaunchVerticalSpeed(jet.Speed, jet.VerticalSpeed, speed, followNose);
        var screenJet = _eye.MapToScreen(new MapCoordinates(pos, xform.MapID)).Position;

        if (!MRBallistics.TimeToGround(jet.Altitude, vz, gravity, out var time) || time > maxTime)
        {
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-ccip-out"), screenJet + new Vector2(0f, 30f), CautionColor, 0.5f, 0f);
            return;
        }

        var impact = pos + rot.ToWorldVec() * speed * time;
        var pipper = _eye.MapToScreen(new MapCoordinates(impact, xform.MapID)).Position;

        // fall line from the jet to the pipper
        Dashed(handle, screenJet, pipper, HudColor.WithAlpha(0.35f), 4f, 6f);
        handle.DrawCircle(pipper, 7f, HudColor, false);
        handle.DrawLine(pipper + new Vector2(-14f, 0f), pipper + new Vector2(-8f, 0f), HudColor);
        handle.DrawLine(pipper + new Vector2(8f, 0f), pipper + new Vector2(14f, 0f), HudColor);
        handle.DrawLine(pipper + new Vector2(0f, -14f), pipper + new Vector2(0f, -8f), HudColor);
        handle.DrawLine(pipper + new Vector2(0f, 8f), pipper + new Vector2(0f, 14f), HudColor);
        Text(handle, _fontSmall, $"{time:0.0}s", pipper + new Vector2(16f, 4f), HudColor, 0f, 0f);
    }

    private void DrawLasers(DrawingHandleScreen handle, EntityUid uid, MRJetWeaponsComponent weapons)
    {
        if (!_entities.TryGetComponent(uid, out TransformComponent? xform))
            return;

        if (weapons.LaserOn)
        {
            var spot = _eye.MapToScreen(new MapCoordinates(weapons.LaserPosition, xform.MapID)).Position;
            Diamond(handle, spot, 9f, LaserColor);
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-laser-own"), spot + new Vector2(12f, -6f), LaserColor, 0f, 0f);
        }

        // ground lasers (and other jets') that we can see
        var lasers = _entities.EntityQueryEnumerator<LaserDesignatorTargetComponent, TransformComponent>();
        while (lasers.MoveNext(out _, out _, out var laserXform))
        {
            if (laserXform.MapID != xform.MapID)
                continue;

            var at = _eye.MapToScreen(new MapCoordinates(_transform.GetWorldPosition(laserXform), laserXform.MapID)).Position;
            Diamond(handle, at, 6f, GroundLaserColor);
        }

        var spots = _entities.EntityQueryEnumerator<MRJetLaserSpotComponent, TransformComponent>();
        while (spots.MoveNext(out _, out var other, out var spotXform))
        {
            if (other.Jet == uid || spotXform.MapID != xform.MapID)
                continue;

            var at = _eye.MapToScreen(new MapCoordinates(_transform.GetWorldPosition(spotXform), spotXform.MapID)).Position;
            Diamond(handle, at, 6f, GroundLaserColor);
        }
    }

    private static void Diamond(DrawingHandleScreen handle, Vector2 at, float r, Color color)
    {
        handle.DrawLine(at + new Vector2(0, -r), at + new Vector2(r, 0), color);
        handle.DrawLine(at + new Vector2(r, 0), at + new Vector2(0, r), color);
        handle.DrawLine(at + new Vector2(0, r), at + new Vector2(-r, 0), color);
        handle.DrawLine(at + new Vector2(-r, 0), at + new Vector2(0, -r), color);
    }

    /// <summary>Tracers for everyone: from the ground only the low ones.</summary>
    private void DrawTracers(DrawingHandleScreen handle, MapId map, bool fromGround)
    {
        _tracers ??= _entities.System<MRJetTracerSystem>();
        var now = _timing.RealTime;
        foreach (var tracer in _tracers.Tracers)
        {
            if (tracer.Map != map || !MRJetTracerSystem.TryGetState(tracer, now, out var pos, out var altitude))
                continue;

            if (fromGround && altitude >= 200f)
                continue;

            var head = _eye.MapToScreen(new MapCoordinates(pos, map)).Position;
            var tail = _eye.MapToScreen(new MapCoordinates(pos - tracer.Velocity * 0.04f, map)).Position;
            handle.DrawLine(tail, head, TracerColor);
        }
    }
}