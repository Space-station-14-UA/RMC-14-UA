using System.Numerics;
using Content.Client.Resources;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Arrows toward nearby jets around the player, and the flight HUD for the pilot.
/// From the ground: arrows only for jets you could hear (low / mid). From the air: every jet in range,
/// with its altitude, so pilots don't fly into each other.
/// </summary>
public sealed class MRJetOverlay : Overlay
{
    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IEyeManager _eye = default!;

    private const float GroundArrowRange = 40f;
    private const float AirArrowRange = 80f;

    private static readonly Color LowColor = Color.FromHex("#FF9A3C");
    private static readonly Color MidColor = Color.FromHex("#FFE14D");
    private static readonly Color HighColor = Color.FromHex("#5CD6FF");
    private static readonly Color HudColor = Color.FromHex("#0AFE60");
    private static readonly Color WarnColor = Color.FromHex("#FF4D4D");

    private readonly SharedTransformSystem _transform;
    private readonly MRJetVisualsSystem _visuals;
    private readonly Font _font;
    private readonly Font _fontSmall;
    private readonly Vector2[] _triangle = new Vector2[3];

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public MRJetOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<SharedTransformSystem>();
        _visuals = _entities.System<MRJetVisualsSystem>();
        var cache = IoCManager.Resolve<IResourceCache>();
        _font = cache.GetFont("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf", 13);
        _fontSmall = cache.GetFont("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf", 10);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (_player.LocalEntity is not { } local ||
            !_entities.TryGetComponent(local, out TransformComponent? localXform))
        {
            return;
        }

        var (ownJet, viewerBand, _) = _visuals.GetViewer();
        var handle = args.ScreenHandle;
        var bounds = args.ViewportBounds;
        var center = new Vector2(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f);

        DrawArrows(handle, local, localXform, ownJet, viewerBand, center, MathF.Min(bounds.Width, bounds.Height) * 0.38f);

        if (ownJet is { } jetUid && _entities.TryGetComponent(jetUid, out MRJetComponent? jet))
            DrawHud(handle, jet, new Vector2(bounds.Left + 16, bounds.Top + 96));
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

    private void DrawHud(DrawingHandleScreen handle, MRJetComponent jet, Vector2 at)
    {
        var band = MRJetHelpers.GetBand(jet);
        var bandName = Loc.GetString($"mriya-jet-band-{band.ToString().ToLowerInvariant()}");
        var lineHeight = _font.GetLineHeight(1f) + 2;

        handle.DrawString(_font, at, Loc.GetString("mriya-jet-hud-line",
            ("throttle", (int) MathF.Round(jet.Throttle * 100)),
            ("speed", jet.Speed.ToString("0.0")),
            ("altitude", (int) jet.Altitude),
            ("band", bandName),
            ("vs", jet.VerticalSpeed.ToString("+0;-0;0"))), HudColor);
        at.Y += lineHeight;

        if (jet.State == MRJetState.Grounded)
        {
            handle.DrawString(_font, at, Loc.GetString("mriya-jet-hud-taxi", ("speed", jet.TakeoffSpeed.ToString("0.0"))), HudColor);
            at.Y += lineHeight;
        }

        foreach (var warning in Warnings(jet))
        {
            handle.DrawString(_font, at, Loc.GetString(warning), WarnColor);
            at.Y += lineHeight;
        }

        handle.DrawString(_fontSmall, at, Loc.GetString("mriya-jet-hud-controls"), HudColor.WithAlpha(0.6f));
    }

    private static IEnumerable<string> Warnings(MRJetComponent jet)
    {
        if (jet.EngineFailed)
            yield return "mriya-jet-warn-engine";

        if (jet.FuselageBroken)
            yield return "mriya-jet-warn-fuselage";

        if (jet.State != MRJetState.Airborne)
            yield break;

        if (jet.Speed < jet.StallSpeed)
            yield return "mriya-jet-warn-stall";

        // under ~5 s to the ground
        if (jet.VerticalSpeed < 0 && jet.Altitude / -jet.VerticalSpeed < 5f)
            yield return "mriya-jet-warn-pull-up";
    }
}
