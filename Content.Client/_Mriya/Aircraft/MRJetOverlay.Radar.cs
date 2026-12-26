using System.Numerics;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Radar scope (bottom right, nose up, own jet at the bottom of the wedge),
/// RWR (bottom left, own jet in the middle) and the lock box on the HUD.
/// </summary>
public sealed partial class MRJetOverlay
{
    private const float ScopeSize = 170f;
    private const float RwrRadius = 70f;

    /// <summary>Sweep speed across the wedge, radians per second (120°/s).</summary>
    private const float SweepRate = 120f * MathF.PI / 180f;

    private static readonly Color FriendColor = Color.FromHex("#4DA6FF");

    private void DrawRadar(DrawingHandleScreen handle, EntityUid uid, MRJetComponent jet, UIBox2 view)
    {
        if (!_entities.TryGetComponent(uid, out MRJetRadarComponent? radar) ||
            !_entities.TryGetComponent(uid, out TransformComponent? xform))
        {
            return;
        }

        var (pos, heading) = _transform.GetWorldPositionRotation(xform);
        var forward = heading.ToWorldVec();
        var right = new Vector2(forward.Y, -forward.X);

        DrawScope(handle, jet, radar, pos, forward, right,
            new Vector2(view.Right - 24f - ScopeSize, view.Bottom - 140f));

        DrawRwr(handle, radar, pos, forward, right,
            new Vector2(view.Left + 24f + RwrRadius, view.Bottom - 140f - RwrRadius));

        DrawLockBox(handle, radar, xform.MapID, pos);

        var unit = MathF.Min(view.Width, view.Height);
        DrawFriendArrows(handle, radar, pos, view.Center, unit * 0.38f, jet.Altitude);
    }

    /// <summary>World offset -> scope offset: x = right of the nose, y = ahead (screen up).</summary>
    private static Vector2 ToLocal(Vector2 delta, Vector2 forward, Vector2 right)
    {
        return new Vector2(Vector2.Dot(delta, right), -Vector2.Dot(delta, forward));
    }

    private void DrawScope(DrawingHandleScreen handle, MRJetComponent jet, MRJetRadarComponent radar,
        Vector2 pos, Vector2 forward, Vector2 right, Vector2 corner)
    {
        // corner = top-left; origin = own jet, bottom middle
        var origin = corner + new Vector2(ScopeSize / 2f, ScopeSize);
        var dim = HudColor.WithAlpha(0.5f);

        handle.DrawRect(new UIBox2(corner, corner + new Vector2(ScopeSize, ScopeSize)), Color.Black.WithAlpha(0.35f));
        handle.DrawRect(new UIBox2(corner, corner + new Vector2(ScopeSize, ScopeSize)), dim, false);

        var working = MRRadarModes.Working(jet, radar);
        var modeName = Loc.GetString($"mriya-jet-radar-mode-{radar.Mode.ToString().ToLowerInvariant()}");
        string status;
        if (!radar.On)
            status = Loc.GetString("mriya-jet-radar-off");
        else if (!working)
            status = Loc.GetString("mriya-jet-radar-fail");
        else
            status = modeName;

        var info = MRRadarModes.Get(radar.Mode);
        var range = MRRadarModes.Range(jet, radar, info);
        Text(handle, _fontSmall, status, corner + new Vector2(4f, 3f), working ? HudColor : CautionColor, 0f, 0f);
        if (working)
            Text(handle, _fontSmall, $"{range:0}", corner + new Vector2(ScopeSize - 4f, 3f), dim, 1f, 0f);

        if (!working)
        {
            // radar off: the IFF datalink still shows friendlies on the scope
            DrawContacts(handle, radar, pos, forward, right, origin, ScopeSize - 16f,
                MRRadarModes.Get(MRRadarMode.RWS).Range * radar.RangeScale, jet.Altitude);
            return;
        }

        // wedge
        var r = ScopeSize - 16f;
        var half = info.HalfAngle * MathF.PI / 180f;
        var left = origin + new Vector2(-MathF.Sin(half), -MathF.Cos(half)) * r;
        var rightEdge = origin + new Vector2(MathF.Sin(half), -MathF.Cos(half)) * r;
        handle.DrawLine(origin, left, dim);
        handle.DrawLine(origin, rightEdge, dim);
        DrawArc(handle, origin, r, half, dim);
        DrawArc(handle, origin, r / 2f, half, dim.WithAlpha(0.3f));

        if (radar.Mode == MRRadarMode.STT)
        {
            // beam parked on the lock
            if (radar.Contacts.Count > 0)
            {
                var local = ToLocal(radar.Contacts[0].Position - pos, forward, right);
                if (local.LengthSquared() > 0.0001f)
                    handle.DrawLine(origin, origin + Vector2.Normalize(local) * r, WarnColor.WithAlpha(0.6f));
            }
        }
        else
        {
            DrawSweep(handle, origin, r, half);
        }

        DrawContacts(handle, radar, pos, forward, right, origin, r, range, jet.Altitude);

        // locked target readout
        if (radar.Mode == MRRadarMode.STT && radar.Contacts.Count > 0 && !radar.Contacts[0].Friendly)
        {
            var target = radar.Contacts[0];
            var delta = target.Position - pos;
            var distance = delta.Length();
            var dirTo = distance > 0.01f ? delta / distance : forward;
            var closure = -Vector2.Dot(target.Heading.ToWorldVec() * target.Speed - forward * jet.Speed, dirTo);
            Text(handle, _fontSmall,
                Loc.GetString("mriya-jet-radar-lock-info",
                    ("range", distance.ToString("0")),
                    ("altitude", (int) target.Altitude),
                    ("closure", closure.ToString("+0;-0;0"))),
                corner + new Vector2(4f, ScopeSize + 4f), WarnColor, 0f, 0f);
        }
    }

    private void DrawContacts(DrawingHandleScreen handle, MRJetRadarComponent radar, Vector2 pos, Vector2 forward,
        Vector2 right, Vector2 origin, float r, float range, float ownAltitude)
    {
        var scale = range > 0f ? r / range : 0f;
        foreach (var contact in radar.Contacts)
        {
            var local = ToLocal(contact.Position - pos, forward, right) * scale;
            if (local.Length() > r + 4f || local.Y > 0f)
                continue;

            var at = origin + local;
            if (contact.Friendly)
            {
                handle.DrawCircle(at, 4f, FriendColor, false);
                DrawAltitudeMarker(handle, at, 2f, ownAltitude, contact.Altitude, FriendColor);
                var friendDir = ToLocal(contact.Heading.ToWorldVec(), forward, right);
                handle.DrawLine(at, at + friendDir * 10f, FriendColor);
                Text(handle, _fontSmall, $"{contact.Altitude / 100f:0}", at + new Vector2(6f, 2f), FriendColor, 0f, 0f);
                continue;
            }

            var locked = _entities.GetEntity(contact.Id) == radar.Lock;
            var color = locked ? WarnColor : HudColor;

            if (locked)
            {
                // diamond
                handle.DrawLine(at + new Vector2(0, -6), at + new Vector2(6, 0), color);
                handle.DrawLine(at + new Vector2(6, 0), at + new Vector2(0, 6), color);
                handle.DrawLine(at + new Vector2(0, 6), at + new Vector2(-6, 0), color);
                handle.DrawLine(at + new Vector2(-6, 0), at + new Vector2(0, -6), color);
            }

            if (contact.Tracked || locked)
            {
                DrawAltitudeMarker(handle, at, 4f, ownAltitude, contact.Altitude, color, filled: false);
                var dir = ToLocal(contact.Heading.ToWorldVec(), forward, right);
                handle.DrawLine(at, at + dir * 10f, color);
            }
            else
            {
                DrawAltitudeMarker(handle, at, 3f, ownAltitude, contact.Altitude, color);
            }

            // altitude in hundreds of meters
            Text(handle, _fontSmall, $"{contact.Altitude / 100f:0}", at + new Vector2(6f, 2f), color, 0f, 0f);
        }
    }

    /// <summary>Back-and-forth scan line with a fading trail behind it.</summary>
    private void DrawSweep(DrawingHandleScreen handle, Vector2 origin, float r, float half)
    {
        if (half <= 0f)
            return;

        var duration = MathF.Max(0.4f, 2f * half / SweepRate);
        var phase = (float) (_timing.RealTime.TotalSeconds / duration % 2.0);
        var goingRight = phase < 1f;
        var angle = -half + 2f * half * (goingRight ? phase : 2f - phase);
        var behind = goingRight ? -1f : 1f;

        for (var i = 4; i >= 0; i--)
        {
            var a = Math.Clamp(angle + behind * i * 0.04f, -half, half);
            var alpha = 0.8f * (1f - i / 5f);
            handle.DrawLine(origin, origin + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * r, HudColor.WithAlpha(alpha));
        }
    }

    /// <summary>
    /// IFF: arrows to friendly jets around the screen edge, beyond eyeball range (closer ones get normal arrows).
    /// </summary>
    private void DrawFriendArrows(DrawingHandleScreen handle, MRJetRadarComponent radar, Vector2 pos, Vector2 center,
        float radius, float ownAltitude)
    {
        var eyeRotation = _eye.CurrentEye.Rotation;
        foreach (var contact in radar.Contacts)
        {
            if (!contact.Friendly)
                continue;

            var delta = contact.Position - pos;
            var distance = delta.Length();
            if (distance <= AirArrowRange)
                continue;

            var rotated = (-eyeRotation).RotateVec(delta / distance);
            var dir = new Vector2(rotated.X, -rotated.Y);
            var side = new Vector2(-dir.Y, dir.X);
            var at = center + dir * radius;

            _triangle[0] = at + dir * 12f;
            _triangle[1] = at - dir * 5f + side * 7f;
            _triangle[2] = at - dir * 5f - side * 7f;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, FriendColor);
            DrawAltitudeMarker(handle, at + side * 12f + new Vector2(-8f, 0f), 4f, ownAltitude, contact.Altitude, FriendColor);
            Text(handle, _fontSmall, Loc.GetString("mriya-jet-iff-friend", ("altitude", (int) contact.Altitude)),
                at + side * 12f, FriendColor, 0f, 0.5f);
        }
    }

    private static void DrawArc(DrawingHandleScreen handle, Vector2 origin, float r, float half, Color color)
    {
        const int segments = 16;
        var prev = origin + new Vector2(-MathF.Sin(half), -MathF.Cos(half)) * r;
        for (var i = 1; i <= segments; i++)
        {
            var a = -half + 2f * half * i / segments;
            var next = origin + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * r;
            handle.DrawLine(prev, next, color);
            prev = next;
        }
    }

    private void DrawRwr(DrawingHandleScreen handle, MRJetRadarComponent radar, Vector2 pos, Vector2 forward,
        Vector2 right, Vector2 center)
    {
        var dim = HudColor.WithAlpha(0.5f);
        handle.DrawCircle(center, RwrRadius, Color.Black.WithAlpha(0.35f));
        handle.DrawCircle(center, RwrRadius, dim, false);
        handle.DrawCircle(center, RwrRadius * 0.5f, dim.WithAlpha(0.25f), false);
        Text(handle, _fontSmall, Loc.GetString("mriya-jet-rwr"), center + new Vector2(-RwrRadius, -RwrRadius), dim, 0f, 1f);

        // own jet
        handle.DrawLine(center + new Vector2(0, -6), center + new Vector2(0, 6), dim);
        handle.DrawLine(center + new Vector2(-5, 0), center + new Vector2(5, 0), dim);

        var blink = (int) (_timing.RealTime.TotalSeconds * 4) % 2 == 0;
        foreach (var contact in radar.Rwr)
        {
            var local = ToLocal(contact.Position - pos, forward, right);
            if (local.LengthSquared() < 0.0001f)
                continue;

            var at = center + Vector2.Normalize(local) * RwrRadius * 0.72f;
            var (symbol, color) = contact.Level switch
            {
                MRRwrLevel.Missile => ("M", WarnColor),
                MRRwrLevel.Lock => ("L", WarnColor),
                MRRwrLevel.Launch => ("!", WarnColor),
                MRRwrLevel.Track => ("T", CautionColor),
                _ => ("S", CautionColor),
            };

            if (contact.Level is MRRwrLevel.Lock or MRRwrLevel.Missile)
            {
                handle.DrawLine(center, at, WarnColor.WithAlpha(0.6f));
                if (!blink)
                    continue;
            }

            Text(handle, _font, symbol, at, color, 0.5f, 0.5f);
        }
    }

    private void DrawLockBox(DrawingHandleScreen handle, MRJetRadarComponent radar, MapId map, Vector2 pos)
    {
        if (radar.Mode != MRRadarMode.STT || radar.Contacts.Count == 0 || radar.Contacts[0].Friendly)
            return;

        var target = radar.Contacts[0];
        var screen = _eye.MapToScreen(new MapCoordinates(target.Position, map)).Position;
        handle.DrawRect(new UIBox2(screen - new Vector2(14f, 14f), screen + new Vector2(14f, 14f)), WarnColor, false);
        Text(handle, _fontSmall, $"{(target.Position - pos).Length():0}", screen + new Vector2(16f, -14f), WarnColor, 0f, 0f);
    }

    /// <summary>Within this many meters a contact counts as "same height" (square).</summary>
    private const float SameAltitude = 100f;

    /// <summary>▲ higher than us, ▼ lower, ■ about the same. Filled = plain contact, outline = tracked.</summary>
    private void DrawAltitudeMarker(DrawingHandleScreen handle, Vector2 at, float size, float ownAltitude,
        float altitude, Color color, bool filled = true)
    {
        var diff = altitude - ownAltitude;
        if (MathF.Abs(diff) <= SameAltitude)
        {
            var box = new UIBox2(at - new Vector2(size, size), at + new Vector2(size, size));
            handle.DrawRect(box, color, filled);
            return;
        }

        // screen y points down: "higher" points up
        var up = diff > 0f ? -1f : 1f;
        var tip = at + new Vector2(0f, up * size * 1.2f);
        var left = at + new Vector2(-size, -up * size * 0.8f);
        var right = at + new Vector2(size, -up * size * 0.8f);

        if (filled)
        {
            _triangle[0] = tip;
            _triangle[1] = left;
            _triangle[2] = right;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, color);
        }
        else
        {
            handle.DrawLine(tip, left, color);
            handle.DrawLine(left, right, color);
            handle.DrawLine(right, tip, color);
        }
    }
}