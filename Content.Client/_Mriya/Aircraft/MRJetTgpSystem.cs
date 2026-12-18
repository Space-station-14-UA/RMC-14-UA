using System.Numerics;
using Content.Client.Viewport;
using Content.Shared._Mriya.Aircraft;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Aircraft;

/// <summary>
/// Targeting pod window (O): a camera on the ground far ahead of the jet.
/// Arrow keys / right click slew it, the buttons zoom, left click lases.
/// </summary>
public sealed class MRJetTgpSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IInputManager _input = default!;
    [Dependency] private readonly IUserInterfaceManager _ui = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    /// <summary>Tiles per second at zoom 1 while an arrow key is held.</summary>
    private const float SlewSpeed = 25f;

    private static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(0.1);

    private MRJetTgpWindow? _window;
    private EntityUid? _jet;
    private Vector2? _look;
    private float _zoom = 1f;
    private TimeSpan _nextSend;
    private bool _dirty;

    public void Toggle(EntityUid jet)
    {
        if (_window != null)
        {
            Close();
            return;
        }

        _jet = jet;
        _look = null;
        _zoom = 1f;
        _window = new MRJetTgpWindow();
        _window.OnClose += OnWindowClosed;
        _window.ZoomIn.OnPressed += _ => SetZoom(_zoom - 0.2f);
        _window.ZoomOut.OnPressed += _ => SetZoom(_zoom + 0.2f);
        _window.LaserOff.OnPressed += _ => RaiseNetworkEvent(new MRJetDesignateEvent(GetNetEntity(jet), null));
        _window.Viewport.OnKeyBindDown += OnViewportClick;
        _window.OpenCentered();

        RaiseNetworkEvent(new MRJetTgpEvent(GetNetEntity(jet), true, null, _zoom));
    }

    private void OnWindowClosed()
    {
        if (_jet is { } jet && Exists(jet))
            RaiseNetworkEvent(new MRJetTgpEvent(GetNetEntity(jet), false, null, _zoom));

        _window = null;
        _jet = null;
    }

    private void Close()
    {
        _window?.Close();
    }

    private void SetZoom(float zoom)
    {
        _zoom = Math.Clamp(zoom, 0.4f, 1.5f);
        _dirty = true;
    }

    private void OnViewportClick(GUIBoundKeyEventArgs args)
    {
        if (_jet is not { } jet || _window == null)
            return;

        var map = _window.Viewport.ScreenToMap(args.PointerLocation.Position);
        if (map.MapId == MapId.Nullspace)
            return;

        if (args.Function == EngineKeyFunctions.UIClick)
        {
            // lase and keep the pod centered on the spot
            RaiseNetworkEvent(new MRJetDesignateEvent(GetNetEntity(jet), map.Position));
            _look = map.Position;
            _dirty = true;
            args.Handle();
        }
        else if (args.Function == EngineKeyFunctions.UIRightClick)
        {
            _look = map.Position;
            _dirty = true;
            args.Handle();
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_window == null || _jet is not { } jet)
            return;

        // left the jet: close the pod
        if (_player.LocalEntity is not { } local ||
            !TryComp(local, out MRJetPilotComponent? pilot) ||
            pilot.Jet != jet ||
            !TryComp(jet, out MRJetWeaponsComponent? weapons))
        {
            Close();
            return;
        }

        if (weapons.TgpCamera is { } camera && TryComp(camera, out EyeComponent? eye))
        {
            _window.Viewport.Eye = eye.Eye;
            _look ??= _transform.GetWorldPosition(camera);
        }

        // arrow keys slew (screen directions; the pod camera isn't rotated)
        if (_ui.KeyboardFocused == null && _look is { } look)
        {
            var dir = Vector2.Zero;
            if (_input.IsKeyDown(Keyboard.Key.Up))
                dir.Y += 1;
            if (_input.IsKeyDown(Keyboard.Key.Down))
                dir.Y -= 1;
            if (_input.IsKeyDown(Keyboard.Key.Left))
                dir.X -= 1;
            if (_input.IsKeyDown(Keyboard.Key.Right))
                dir.X += 1;

            if (dir != Vector2.Zero)
            {
                _look = look + Vector2.Normalize(dir) * SlewSpeed * _zoom * frameTime;
                _dirty = true;
            }
        }

        UpdateStatus(jet, weapons);

        var now = _timing.RealTime;
        if (!_dirty || now < _nextSend)
            return;

        _dirty = false;
        _nextSend = now + SendInterval;
        RaiseNetworkEvent(new MRJetTgpEvent(GetNetEntity(jet), true, _look, _zoom));
    }

    private void UpdateStatus(EntityUid jet, MRJetWeaponsComponent weapons)
    {
        if (_window == null)
            return;

        var jetPos = _transform.GetWorldPosition(jet);
        var range = _look is { } look ? (look - jetPos).Length() : 0f;
        var laser = !weapons.LaserOn
            ? Loc.GetString("mriya-jet-tgp-laser-off")
            : weapons.LaserMasked
                ? Loc.GetString("mriya-jet-tgp-laser-masked")
                : Loc.GetString("mriya-jet-tgp-laser-on", ("range", (weapons.LaserPosition - jetPos).Length().ToString("0")));

        _window.Status.Text = Loc.GetString("mriya-jet-tgp-status",
            ("range", range.ToString("0")),
            ("max", weapons.TgpRange.ToString("0")),
            ("zoom", _zoom.ToString("0.0")),
            ("laser", laser));

        _window.Crosshair.LaserMap = weapons.LaserOn && !weapons.LaserMasked ? weapons.LaserPosition : null;
    }
}

public sealed class MRJetTgpWindow : DefaultWindow
{
    public readonly ScalingViewport Viewport;
    public readonly MRJetTgpCrosshair Crosshair;
    public readonly Label Status;
    public readonly Button ZoomIn;
    public readonly Button ZoomOut;
    public readonly Button LaserOff;

    public MRJetTgpWindow()
    {
        Title = Loc.GetString("mriya-jet-tgp-title");
        MinSize = new Vector2(460, 540);

        Viewport = new ScalingViewport
        {
            MinSize = new Vector2(440, 440),
            VerticalExpand = true,
            HorizontalExpand = true,
            MouseFilter = MouseFilterMode.Stop,
            ViewportSize = new Vector2i(440, 440),
            RenderScaleMode = ScalingViewportRenderScaleMode.CeilInt,
        };

        Crosshair = new MRJetTgpCrosshair(Viewport)
        {
            VerticalExpand = true,
            HorizontalExpand = true,
            MouseFilter = MouseFilterMode.Ignore,
        };

        var view = new LayoutContainer { VerticalExpand = true, HorizontalExpand = true };
        view.AddChild(Viewport);
        view.AddChild(Crosshair);
        LayoutContainer.SetAnchorPreset(Viewport, LayoutContainer.LayoutPreset.Wide);
        LayoutContainer.SetAnchorPreset(Crosshair, LayoutContainer.LayoutPreset.Wide);

        Status = new Label();
        ZoomIn = new Button { Text = Loc.GetString("mriya-jet-tgp-zoom-in") };
        ZoomOut = new Button { Text = Loc.GetString("mriya-jet-tgp-zoom-out") };
        LaserOff = new Button { Text = Loc.GetString("mriya-jet-tgp-laser-off-button") };

        var buttons = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        buttons.AddChild(ZoomIn);
        buttons.AddChild(ZoomOut);
        buttons.AddChild(LaserOff);

        var root = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
        root.AddChild(view);
        root.AddChild(Status);
        root.AddChild(buttons);
        root.AddChild(new Label { Text = Loc.GetString("mriya-jet-tgp-help"), FontColorOverride = Color.Gray });
        Contents.AddChild(root);
    }
}

/// <summary>Pod reticle in the middle, laser spot diamond where it is.</summary>
public sealed class MRJetTgpCrosshair : Control
{
    private static readonly Color Green = Color.FromHex("#0AFE60");
    private static readonly Color Red = Color.FromHex("#FF3B3B");

    private readonly ScalingViewport _viewport;
    private readonly Vector2[] _triangle = new Vector2[3];

    public Vector2? LaserMap;

    public MRJetTgpCrosshair(ScalingViewport viewport)
    {
        _viewport = viewport;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var c = PixelSize / 2;
        var center = new Vector2(c.X, c.Y);
        const float gap = 8f;
        const float len = 30f;
        handle.DrawLine(center + new Vector2(-len, 0), center + new Vector2(-gap, 0), Green);
        handle.DrawLine(center + new Vector2(gap, 0), center + new Vector2(len, 0), Green);
        handle.DrawLine(center + new Vector2(0, -len), center + new Vector2(0, -gap), Green);
        handle.DrawLine(center + new Vector2(0, gap), center + new Vector2(0, len), Green);
        handle.DrawRect(UIBox2.FromDimensions(center - new Vector2(gap, gap), new Vector2(gap * 2, gap * 2)), Green, false);

        if (LaserMap is not { } laser || _viewport.Eye == null)
            return;

        var at = _viewport.WorldToScreen(laser) - GlobalPixelPosition;
        const float margin = 14f;
        var inside = at.X >= margin && at.Y >= margin && at.X <= PixelSize.X - margin && at.Y <= PixelSize.Y - margin;
        if (inside)
        {
            const float r = 9f;
            handle.DrawLine(at + new Vector2(0, -r), at + new Vector2(r, 0), Red);
            handle.DrawLine(at + new Vector2(r, 0), at + new Vector2(0, r), Red);
            handle.DrawLine(at + new Vector2(0, r), at + new Vector2(-r, 0), Red);
            handle.DrawLine(at + new Vector2(-r, 0), at + new Vector2(0, -r), Red);
            return;
        }

        // off the view: arrow on the edge pointing at the spot
        var delta = at - center;
        if (delta.LengthSquared() < 0.01f)
            return;

        var dir = Vector2.Normalize(delta);
        var half = center - new Vector2(margin, margin);
        var scale = MathF.Min(
            MathF.Abs(dir.X) > 0.0001f ? half.X / MathF.Abs(dir.X) : float.MaxValue,
            MathF.Abs(dir.Y) > 0.0001f ? half.Y / MathF.Abs(dir.Y) : float.MaxValue);
        var tip = center + dir * scale;
        var side = new Vector2(-dir.Y, dir.X);
        _triangle[0] = tip;
        _triangle[1] = tip - dir * 16f + side * 8f;
        _triangle[2] = tip - dir * 16f - side * 8f;
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _triangle, Red);
    }
}