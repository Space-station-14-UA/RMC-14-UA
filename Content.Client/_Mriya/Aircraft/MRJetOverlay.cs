using System.Linq;
using System.Numerics;
using Content.Client.Resources;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Arrows toward nearby jets around the player, and the flight HUD for the pilot.
/// From the ground: arrows only for jets you could hear (low / mid). From the air: every jet in range,
/// with its altitude, so pilots don't fly into each other.
/// </summary>
public sealed partial class MRJetOverlay : Overlay
{
    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IEyeManager _eye = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private const float GroundArrowRange = 40f;
    private const float AirArrowRange = 20f;

    private static readonly Color LowColor = Color.FromHex("#FF9A3C");
    private static readonly Color MidColor = Color.FromHex("#FFE14D");
    private static readonly Color HighColor = Color.FromHex("#5CD6FF");
    private static readonly Color HudColor = Color.FromHex("#0AFE60");
    private static readonly Color WarnColor = Color.FromHex("#FF4D4D");
    private static readonly Color CautionColor = Color.FromHex("#FFB347");
    private static readonly Color LandColor = Color.FromHex("#5CD6FF");
    private static readonly string[] ControlKeys =
    {
        "engine", "throttle", "pitch", "turn", "airbrake", "autolevel", "althold",
        "radar", "radar-mode", "radar-lock", "radar-unlock", "eject", "laser", "ccip", "tgp"
    };

    private const float PitchMax = 30f; // ladder degrees at full climb / dive rate
    private const float BankMax = 45f; // bank degrees shown at full turn rate
    private static readonly float[] BankTicks = { -45f, -30f, -20f, -10f, 0f, 10f, 20f, 30f, 45f };

    private readonly SharedTransformSystem _transform;
    private readonly MRJetVisualsSystem _visuals;
    private readonly Font _font;
    private readonly Font _fontSmall;
    private readonly Font _fontBig;
    private readonly Vector2[] _triangle = new Vector2[3];
    private readonly MRJetInputSystem _input;

    // turn rate is not networked, estimated from heading change between frames
    private EntityUid? _hudJet;
    private float _lastHeading;
    private TimeSpan _lastTime;
    private float _turnRate;

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public MRJetOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<SharedTransformSystem>();
        _visuals = _entities.System<MRJetVisualsSystem>();
        var cache = IoCManager.Resolve<IResourceCache>();
        _font = cache.GetFont("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf", 13);
        _fontSmall = cache.GetFont("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf", 10);
        _fontBig = cache.GetFont("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf", 15);
        _input = _entities.System<MRJetInputSystem>();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye != _eye.CurrentEye)
            return;
        if (_player.LocalEntity is not { } local ||
            !_entities.TryGetComponent(local, out TransformComponent? localXform))
        {
            return;
        }

        var (ownJet, viewerBand, _) = _visuals.GetViewer();
        var handle = args.ScreenHandle;
        var bounds = args.ViewportBounds;
        var center = new Vector2(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f);
        
        DrawTracers(handle, localXform.MapID, viewerBand == MRAltitudeBand.Ground);

        DrawArrows(handle, local, localXform, ownJet, viewerBand, center, MathF.Min(bounds.Width, bounds.Height) * 0.38f);

        if (ownJet is { } jetUid && _entities.TryGetComponent(jetUid, out MRJetComponent? jet))
        {
            DrawHud(handle, jetUid, jet, center, MathF.Min(bounds.Width, bounds.Height), bounds.Top, bounds.Bottom);
            DrawRadar(handle, jetUid, jet, new UIBox2(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
        }
    }

    private void DrawArrows(DrawingHandleScreen handle, EntityUid local, TransformComponent localXform, EntityUid? ownJet,
        MRAltitudeBand viewerBand, Vector2 center, float radius)
    {
        var viewerAirborne = viewerBand != MRAltitudeBand.Ground;
        var range = viewerAirborne ? AirArrowRange : GroundArrowRange;
        var origin = _transform.GetMapCoordinates(local, localXform);
        var eyeRotation = _eye.CurrentEye.Rotation;

        var query = _entities.EntityQueryEnumerator<MRJetComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var jet, out var xform))
        {
            var band = MRJetHelpers.GetBand(jet);
            if (uid == ownJet || band == MRAltitudeBand.Ground)
                continue;

            // from the ground only what you could hear
            if (!viewerAirborne && band == MRAltitudeBand.High)
                continue;

            var pos = _transform.GetMapCoordinates(uid, xform);
            if (pos.MapId != origin.MapId)
                continue;

            var delta = pos.Position - origin.Position;
            var distance = delta.Length();
            if (distance > range || distance < 0.01f)
                continue;

            // world -> screen: undo the eye rotation, screen y points down
            var rotated = (-eyeRotation).RotateVec(delta / distance);
            var dir = new Vector2(rotated.X, -rotated.Y);
            var side = new Vector2(-dir.Y, dir.X);

            var color = band switch
            {
                MRAltitudeBand.Low => LowColor,
                MRAltitudeBand.Mid => MidColor,
                _ => HighColor,
            };
            color = color.WithAlpha(MathHelper.Lerp(1f, 0.35f, distance / range));

            var at = center + dir * radius;
            _triangle[0] = at + dir * 14f;
            _triangle[1] = at - dir * 6f + side * 8f;
            _triangle[2] = at - dir * 6f - side * 8f;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, color);

            if (viewerAirborne)
                handle.DrawString(_fontSmall, at + side * 12f, $"{jet.Altitude:0}m", color);
        }
    }

    private void DrawHud(DrawingHandleScreen handle, EntityUid uid, MRJetComponent jet, Vector2 c, float unit,
        float viewTop, float viewBottom)
    {
        var heading = GetHeading(uid);
        UpdateTurnRate(uid, heading);

        var airborne = jet.State == MRJetState.Airborne;
        var tapeHalf = unit * 0.22f;
        var tapeX = unit * 0.30f;

        var pitch = airborne ? Math.Clamp(jet.VerticalSpeed / jet.ClimbRate, -1f, 1f) * PitchMax : 0f;
        var bank = airborne ? Math.Clamp(_turnRate / jet.TurnRate, -1f, 1f) * BankMax : 0f;

        DrawLadder(handle, c, unit, tapeHalf, pitch, bank);
        DrawFlightPathMarker(handle, c);
        DrawBankScale(handle, c, tapeHalf, bank);
        DrawSpeedTape(handle, jet, new Vector2(c.X - tapeX, c.Y), tapeHalf, airborne);
        DrawAltitudeTape(handle, jet, new Vector2(c.X + tapeX, c.Y), tapeHalf, airborne);

        var headingY = c.Y + tapeHalf + 48f;
        DrawHeadingTape(handle, new Vector2(c.X, headingY), tapeX * 0.75f, heading);

        // top row: mode left, warnings centre (flashing)
        var topY = MathF.Max(viewTop + 24f, c.Y - tapeHalf - 64f);
        var mode = Loc.GetString(airborne ? "mriya-jet-hud-mode-flight" : "mriya-jet-hud-mode-taxi");
        Text(handle, _font, mode, new Vector2(c.X - tapeX, topY), HudColor, 0.5f, 0.5f);

        if (MRJetHelpers.LandingPitchFactor(jet) < 1f)
        {
            Text(handle, _font, Loc.GetString("mriya-jet-hud-landing-pitch"),
                new Vector2(c.X + tapeX, topY), LandColor, 0.5f, 0.5f);
        }

        var ap = jet.AltitudeHold
            ? Loc.GetString("mriya-jet-hud-ap-alt", ("altitude", (int) jet.TargetAltitude))
            : jet.AutoLevel ? Loc.GetString("mriya-jet-hud-ap-level") : null;
        if (ap != null)
            Text(handle, _font, ap, new Vector2(c.X + tapeX, topY + 18f), LandColor, 0.5f, 0.5f);

        DrawWeapons(handle, uid, jet, new Vector2(c.X + tapeX + 16f, c.Y + tapeHalf + 30f));

        if (jet.AirbrakeOpen)
        {
            Text(handle, _font, Loc.GetString("mriya-jet-hud-airbrake"),
                new Vector2(c.X - tapeX, topY + 18f), CautionColor, 0.5f, 0.5f);
        }

        var warnings = Warnings(jet).Select(w => Loc.GetString(w)).ToList();
        if (warnings.Count > 0 && (int) (_timing.RealTime.TotalSeconds * 3) % 2 == 0)
            Text(handle, _fontBig, string.Join("   ", warnings), new Vector2(c.X, topY), WarnColor, 0.5f, 0.5f);

        if (jet.EngineState != MRJetEngineState.Running && !jet.EngineFailed)
        {
            var engineText = jet.EngineState == MRJetEngineState.Starting
                ? Loc.GetString("mriya-jet-hud-engine-starting",
                    ("seconds", Math.Max(0, (int) Math.Ceiling((jet.EngineReadyAt - _timing.CurTime).TotalSeconds))))
                : Loc.GetString("mriya-jet-hud-engine-off");
            Text(handle, _font, engineText, new Vector2(c.X, topY + 22f), CautionColor, 0.5f, 0.5f);
        }

        // under the heading tape: taxi hint or landing cue
        var cueAt = new Vector2(c.X, headingY + 30f);
        if (!airborne)
        {
            Text(handle, _font, Loc.GetString("mriya-jet-hud-taxi", ("speed", jet.TakeoffSpeed.ToString("0.0"))),
                cueAt, HudColor, 0.5f, 0f);
        }
        else if (LandingCue(jet) is { } cue)
        {
            Text(handle, _font, Loc.GetString(cue.Key), cueAt, cue.Color, 0.5f, 0f);
        }

        if (_input.ShowControls)
            DrawControls(handle, new Vector2(c.X - tapeX - 260f, c.Y - tapeHalf));
        else
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-controls-hint"), new Vector2(c.X, viewBottom - 60f),
                HudColor.WithAlpha(0.6f), 0.5f, 0.5f);
    }

    private void DrawControls(DrawingHandleScreen handle, Vector2 at)
    {
        const float width = 230f;
        const float line = 14f;
        var box = new UIBox2(at.X - 6f, at.Y - 6f, at.X + width, at.Y + ControlKeys.Length * line + 4f);
        handle.DrawRect(box, Color.Black.WithAlpha(0.45f));
        handle.DrawRect(box, HudColor.WithAlpha(0.5f), false);

        foreach (var key in ControlKeys)
        {
            Text(handle, _fontSmall, Loc.GetString($"mriya-jet-control-{key}"), at, HudColor, 0f, 0f);
            at.Y += line;
        }
    }

    private void DrawLadder(DrawingHandleScreen handle, Vector2 c, float unit, float tapeHalf, float pitch, float bank)
    {
        var ppd = tapeHalf / 20f;
        // horizon rolls the opposite way to the turn
        var theta = bank * MathF.PI / 180f;
        var cos = MathF.Cos(theta);
        var sin = MathF.Sin(theta);
        Vector2 R(Vector2 p) => c + new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);

        var color = HudColor.WithAlpha(0.8f);
        var gap = unit * 0.05f;

        for (var a = -30; a <= 30; a += 5)
        {
            var y = (pitch - a) * ppd;
            if (MathF.Abs(y) > tapeHalf)
                continue;

            if (a == 0)
            {
                var hw = unit * 0.24f;
                handle.DrawLine(R(new Vector2(-hw, y)), R(new Vector2(-gap, y)), color);
                handle.DrawLine(R(new Vector2(gap, y)), R(new Vector2(hw, y)), color);
                continue;
            }

            var outer = gap + unit * 0.08f;
            var tick = a > 0 ? 6f : -6f; // rung ends point toward the horizon
            for (var s = -1; s <= 1; s += 2)
            {
                var from = new Vector2(s * gap, y);
                var to = new Vector2(s * outer, y);
                if (a > 0)
                    handle.DrawLine(R(from), R(to), color);
                else
                    Dashed(handle, R(from), R(to), color);

                handle.DrawLine(R(to), R(to + new Vector2(0, tick)), color);
                Text(handle, _fontSmall, a.ToString(), R(new Vector2(s * (outer + 14f), y)), color, 0.5f, 0.5f);
            }
        }
    }

    private static void DrawFlightPathMarker(DrawingHandleScreen handle, Vector2 c)
    {
        handle.DrawCircle(c, 7f, HudColor, false);
        handle.DrawLine(c + new Vector2(-19f, 0), c + new Vector2(-7f, 0), HudColor);
        handle.DrawLine(c + new Vector2(7f, 0), c + new Vector2(19f, 0), HudColor);
        handle.DrawLine(c + new Vector2(0, -7f), c + new Vector2(0, -13f), HudColor);
    }

    private void DrawBankScale(DrawingHandleScreen handle, Vector2 c, float tapeHalf, float bank)
    {
        var r = tapeHalf + 14f;
        foreach (var t in BankTicks)
        {
            var dir = ArcDir(t);
            var len = t == 0f || MathF.Abs(t) >= 30f ? 10f : 6f;
            handle.DrawLine(c + dir * r, c + dir * (r + len), HudColor);
        }

        var pd = ArcDir(bank);
        var side = new Vector2(-pd.Y, pd.X);
        _triangle[0] = c + pd * (r - 1f);
        _triangle[1] = c + pd * (r - 9f) + side * 5f;
        _triangle[2] = c + pd * (r - 9f) - side * 5f;
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, HudColor);
    }

    private void DrawSpeedTape(DrawingHandleScreen handle, MRJetComponent jet, Vector2 o, float tapeHalf, bool airborne)
    {
        const float visible = 5f; // speed units above and below the box
        var speed = jet.Speed;
        var pps = tapeHalf / visible;

        handle.DrawLine(new Vector2(o.X, o.Y - tapeHalf), new Vector2(o.X, o.Y + tapeHalf), HudColor);

        float Y(float v) => o.Y - (v - speed) * pps;

        void Segment(float from, float to, Color color)
        {
            var y1 = Math.Clamp(Y(to), o.Y - tapeHalf, o.Y + tapeHalf);
            var y2 = Math.Clamp(Y(from), o.Y - tapeHalf, o.Y + tapeHalf);
            if (y2 - y1 > 0.5f)
                handle.DrawRect(new UIBox2(o.X + 2f, y1, o.X + 6f, y2), color);
        }

        if (airborne)
        {
            Segment(0f, jet.StallSpeed, WarnColor);
            Segment(jet.StallSpeed, jet.LandingMaxSpeed, LandColor);
        }
        else if (MathF.Abs(jet.TakeoffSpeed - speed) <= visible)
        {
            var y = Y(jet.TakeoffSpeed);
            handle.DrawLine(new Vector2(o.X, y), new Vector2(o.X + 8f, y), LandColor);
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-takeoff-mark"), new Vector2(o.X + 10f, y), LandColor, 0f, 0.5f);
        }

        var first = (int) MathF.Ceiling((speed - visible) * 2f);
        var last = (int) MathF.Floor((speed + visible) * 2f);
        for (var i = Math.Max(first, 0); i <= last; i++)
        {
            var y = Y(i / 2f);
            var major = i % 2 == 0;
            handle.DrawLine(new Vector2(o.X, y), new Vector2(o.X - (major ? 10f : 5f), y), HudColor);
            if (i % 4 == 0)
                Text(handle, _fontSmall, (i / 2).ToString(), new Vector2(o.X - 14f, y), HudColor, 1f, 0.5f);
        }

        var box = new UIBox2(o.X - 76f, o.Y - 12f, o.X - 16f, o.Y + 12f);
        ValueBox(handle, box, speed.ToString("0.0"), HudColor);
        Pointer(handle, new Vector2(box.Right, o.Y), 1f, HudColor);

        Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-spd"), new Vector2(o.X - 10f, o.Y - tapeHalf - 6f), HudColor, 1f, 1f);

        // throttle bar
        var thrY = o.Y + tapeHalf + 8f;
        var thrColor = jet.EngineFailed ? WarnColor : HudColor;
        Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-thr", ("value", (int) MathF.Round(jet.Throttle * 100))),
            new Vector2(o.X - 76f, thrY), thrColor, 0f, 0f);
        var bar = new UIBox2(o.X - 76f, thrY + 16f, o.X - 16f, thrY + 22f);
        handle.DrawRect(bar, thrColor, false);
        handle.DrawRect(new UIBox2(bar.Left, bar.Top, bar.Left + bar.Width * Math.Clamp(jet.Throttle, 0f, 1f), bar.Bottom), thrColor);

        var fuelColor = jet.FuelFraction < 0.1f ? WarnColor : jet.FuelFraction < 0.25f ? CautionColor : HudColor;
        Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-fuel", ("value", (int) MathF.Round(jet.FuelFraction * 100))),
            new Vector2(o.X - 76f, thrY + 28f), fuelColor, 0f, 0f);

        DrawParts(handle, jet, new Vector2(o.X - 76f, thrY + 46f));
    }

    private void DrawAltitudeTape(DrawingHandleScreen handle, MRJetComponent jet, Vector2 o, float tapeHalf, bool airborne)
    {
        var alt = jet.Altitude;
        // auto-scaling: fine near the ground, coarse up high
        var span = Math.Clamp(alt * 0.6f, 60f, 1500f);
        var step = NiceStep(span / 2f);
        var minor = step / 2f;
        var ppa = tapeHalf / span;

        handle.DrawLine(new Vector2(o.X, o.Y - tapeHalf), new Vector2(o.X, o.Y + tapeHalf), HudColor);

        float Y(float a) => o.Y - (a - alt) * ppa;

        var first = (int) MathF.Ceiling((alt - span) / minor);
        var last = (int) MathF.Floor((alt + span) / minor);
        for (var i = Math.Max(first, 0); i <= last; i++)
        {
            var y = Y(i * minor);
            var major = i % 2 == 0;
            handle.DrawLine(new Vector2(o.X, y), new Vector2(o.X + (major ? 10f : 5f), y), HudColor);
            if (major)
                Text(handle, _fontSmall, (i * minor).ToString("0"), new Vector2(o.X + 14f, y), HudColor, 0f, 0.5f);
        }

        // ground
        if (alt <= span)
        {
            var gy = Y(0f);
            handle.DrawRect(new UIBox2(o.X - 12f, gy, o.X + 40f, MathF.Min(gy + 4f, o.Y + tapeHalf)), WarnColor);
        }

        // band boundaries, label is the band above the line
        BandMark(jet.LowMax, MidColor, "mriya-jet-band-mid");
        BandMark(jet.MidMax, HighColor, "mriya-jet-band-high");

        void BandMark(float at, Color color, string loc)
        {
            if (MathF.Abs(at - alt) > span)
                return;

            var y = Y(at);
            Dashed(handle, new Vector2(o.X - 12f, y), new Vector2(o.X + 40f, y), color);
            Text(handle, _fontSmall, Loc.GetString(loc), new Vector2(o.X - 14f, y), color, 1f, 0.5f);
        }

        if (jet.AltitudeHold)
        {
            var ty = Math.Clamp(Y(jet.TargetAltitude), o.Y - tapeHalf, o.Y + tapeHalf);
            handle.DrawRect(new UIBox2(o.X - 10f, ty - 5f, o.X - 2f, ty + 5f), LandColor, false);
            handle.DrawLine(new Vector2(o.X - 10f, ty), new Vector2(o.X, ty), LandColor);
        }

        var box = new UIBox2(o.X + 16f, o.Y - 12f, o.X + 84f, o.Y + 12f);
        ValueBox(handle, box, alt.ToString("0"), HudColor);
        Pointer(handle, new Vector2(box.Left, o.Y), -1f, HudColor);

        var band = MRJetHelpers.GetBand(jet);
        var bandColor = band switch
        {
            MRAltitudeBand.Low => LowColor,
            MRAltitudeBand.Mid => MidColor,
            MRAltitudeBand.High => HighColor,
            _ => HudColor,
        };
        Text(handle, _fontSmall, Loc.GetString($"mriya-jet-band-{band.ToString().ToLowerInvariant()}"),
            new Vector2(o.X + 10f, o.Y - tapeHalf - 6f), bandColor, 0f, 1f);

        var vs = jet.VerticalSpeed;
        var vsColor = airborne && alt < jet.LowMax && vs < -jet.LandingMaxSink ? WarnColor : HudColor;
        Text(handle, _font, Loc.GetString("mriya-jet-hud-vs", ("value", vs.ToString("+0;-0;0"))),
            new Vector2(o.X + 16f, o.Y + tapeHalf + 8f), vsColor, 0f, 0f);
    }

    private void DrawHeadingTape(DrawingHandleScreen handle, Vector2 o, float hw, float heading)
    {
        const float visible = 30f;
        var ppd = hw / visible;
        var dim = HudColor.WithAlpha(0.8f);

        handle.DrawLine(new Vector2(o.X - hw, o.Y), new Vector2(o.X + hw, o.Y), dim);

        var first = (int) MathF.Ceiling((heading - visible) / 5f);
        var last = (int) MathF.Floor((heading + visible) / 5f);
        for (var i = first; i <= last; i++)
        {
            var d = i * 5;
            var x = o.X + (d - heading) * ppd;
            var major = i % 2 == 0;
            handle.DrawLine(new Vector2(x, o.Y), new Vector2(x, o.Y + (major ? 8f : 4f)), dim);
            if (!major)
                continue;

            var norm = ((d % 360) + 360) % 360;
            var label = norm switch
            {
                0 => "N",
                90 => "E",
                180 => "S",
                270 => "W",
                _ => (norm / 10).ToString("00"),
            };
            Text(handle, _fontSmall, label, new Vector2(x, o.Y + 10f), dim, 0.5f, 0f);
        }

        _triangle[0] = new Vector2(o.X, o.Y - 1f);
        _triangle[1] = new Vector2(o.X - 5f, o.Y - 8f);
        _triangle[2] = new Vector2(o.X + 5f, o.Y - 8f);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, HudColor);

        var hdg = ((int) MathF.Round(heading) % 360 + 360) % 360;
        ValueBox(handle, new UIBox2(o.X - 30f, o.Y - 32f, o.X + 30f, o.Y - 10f), hdg.ToString("000"), HudColor);
    }

    private float GetHeading(EntityUid uid)
    {
        // rotation 0 = facing south; compass 0 = north, clockwise
        var fwd = _transform.GetWorldRotation(uid).ToWorldVec();
        var deg = MathF.Atan2(fwd.X, fwd.Y) * 180f / MathF.PI;
        return (deg + 360f) % 360f;
    }

    private void UpdateTurnRate(EntityUid uid, float heading)
    {
        var now = _timing.RealTime;
        var dt = (float) (now - _lastTime).TotalSeconds;
        if (_hudJet != uid || dt > 0.5f)
        {
            _hudJet = uid;
            _turnRate = 0f;
        }
        else if (dt > 0f)
        {
            var delta = (heading - _lastHeading + 540f) % 360f - 180f;
            var k = 1f - MathF.Exp(-dt * 4f);
            _turnRate += (delta / dt - _turnRate) * k;
        }

        _lastHeading = heading;
        _lastTime = now;
    }

    private static (string Key, Color Color)? LandingCue(MRJetComponent jet)
    {
        if (jet.Altitude >= jet.LowMax || jet.VerticalSpeed >= 0 || jet.Speed < jet.StallSpeed)
            return null;

        if (jet.Speed > jet.LandingMaxSpeed)
            return ("mriya-jet-hud-land-fast", CautionColor);

        if (-jet.VerticalSpeed > jet.LandingMaxSink)
            return ("mriya-jet-hud-land-sink", CautionColor);

        return ("mriya-jet-hud-land-ok", LandColor);
    }

    private void ValueBox(DrawingHandleScreen handle, UIBox2 box, string text, Color color)
    {
        handle.DrawRect(box, Color.Black.WithAlpha(0.45f));
        handle.DrawRect(box, color, false);
        Text(handle, _fontBig, text, box.Center, color, 0.5f, 0.5f);
    }

    /// <summary>Small chevron from a value box toward its tape. dir 1 = points right, -1 = left.</summary>
    private void Pointer(DrawingHandleScreen handle, Vector2 at, float dir, Color color)
    {
        _triangle[0] = at + new Vector2(dir * 8f, 0f);
        _triangle[1] = at + new Vector2(0f, -6f);
        _triangle[2] = at + new Vector2(0f, 6f);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, color);
    }

    private static void Text(DrawingHandleScreen handle, Font font, string text, Vector2 pos, Color color,
        float alignX, float alignY)
    {
        var size = handle.GetDimensions(font, text, 1f);
        handle.DrawString(font, pos - new Vector2(size.X * alignX, size.Y * alignY), text, color);
    }

    private static void Dashed(DrawingHandleScreen handle, Vector2 from, Vector2 to, Color color,
        float dash = 6f, float gap = 4f)
    {
        var length = (to - from).Length();
        if (length < 0.01f)
            return;

        var dir = (to - from) / length;
        for (var d = 0f; d < length; d += dash + gap)
        {
            handle.DrawLine(from + dir * d, from + dir * MathF.Min(d + dash, length), color);
        }
    }

    private static Vector2 ArcDir(float degrees)
    {
        var rad = degrees * MathF.PI / 180f;
        return new Vector2(MathF.Sin(rad), -MathF.Cos(rad));
    }

    private static float NiceStep(float raw)
    {
        var pow = MathF.Pow(10f, MathF.Floor(MathF.Log10(raw)));
        var n = raw / pow;
        return (n < 1.5f ? 1f : n < 3.5f ? 2f : n < 7.5f ? 5f : 10f) * pow;
    }

    private static IEnumerable<string> Warnings(MRJetComponent jet)
    {
        if (jet.EngineFailed)
            yield return "mriya-jet-warn-engine";

        if (jet.FuselageBroken)
            yield return "mriya-jet-warn-fuselage";

        if (jet.State != MRJetState.Airborne)
            yield break;

        if (MRJetHelpers.PartRatio(jet, MRJetPart.FuelTank) < 1f)
            yield return "mriya-jet-warn-fuel-leak";

        if (jet.FuelFraction < 0.1f)
            yield return "mriya-jet-warn-low-fuel";

        if (jet.Speed < jet.StallSpeed)
            yield return "mriya-jet-warn-stall";

        // under ~5 s to the ground
        if (jet.VerticalSpeed < 0 && jet.Altitude / -jet.VerticalSpeed < 5f)
            yield return "mriya-jet-warn-pull-up";
    }

    private static readonly MRJetPart[] Parts = Enum.GetValues<MRJetPart>();

    private void DrawParts(DrawingHandleScreen handle, MRJetComponent jet, Vector2 at)
    {
        foreach (var part in Parts)
        {
            if (!jet.PartMaxHealth.ContainsKey(part))
                continue;

            var ratio = MRJetHelpers.PartRatio(jet, part);
            var color = ratio <= 0f ? WarnColor : ratio < 0.5f ? CautionColor : HudColor;
            var name = Loc.GetString($"mriya-jet-part-{part.ToString().ToLowerInvariant()}-short");
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-hud-part", ("part", name), ("percent", (int) MathF.Ceiling(ratio * 100))),
                at, color, 0f, 0f);
            at.Y += 12f;
        }
    }
}