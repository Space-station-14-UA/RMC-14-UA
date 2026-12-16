using System.Numerics;
using Content.Client.Resources;
using Content.Shared._Mriya.Zombies;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Zombies;

public sealed class MriyaZombieOutbreakHudControl : Control
{
    private static readonly Color Mint = Color.FromHex("#6FBF93");
    private static readonly Color White = Color.FromHex("#FFFFFF");
    private static readonly Color Alert = Color.FromHex("#FF4040");
    private static readonly Color Yellow = Color.FromHex("#FFD84D");

    private const string FontPath = "/Fonts/RobotoMono/RobotoMono-Regular.ttf";

    private const int PhaseFontSize = 20;
    private const int TimerFontSize = 32;

    private const float LineHeightPhase = 30f;
    private const float LineHeightTimer = 40f;

    private const float TopMargin = 8f;

    private const string Icon = "[!]";
    private const float IconGap = 6f;
    private const float IconPadding = 4f;
    private const float IconScale = 0.75f;

    private const float EvacZoneSize = 6f;
    private const float EvacZoneHalf = EvacZoneSize / 2f;
    private const float ArrowSize = 10f;
    private const float ArrowGap = 18f;

    private static readonly TimeSpan TimeWarning = TimeSpan.FromSeconds(10);

    private readonly MriyaZombieOutbreakHudSystem _hud;
    private readonly IGameTiming _timing;
    private readonly Font _font;
    private readonly Font _fontTimer;
    private readonly IEntityManager _ents;
    private readonly IPlayerManager _player;
    private readonly IEyeManager _eye;
    private readonly SharedTransformSystem _transform;

    private bool _hovered;

    private bool _visible = true;

    private UIBox2 _interactRect;
    private UIBox2 _iconRect;

    private string? _cachedPhaseLine;
    private (int Number, int Phase, int Dist, bool ShowEvac) _phaseLineKey;
    private string? _cachedTimer;
    private int _cachedTimerSecond = -1;

    public MriyaZombieOutbreakHudControl(MriyaZombieOutbreakHudSystem hud)
    {
        _hud = hud;
        _timing = IoCManager.Resolve<IGameTiming>();

        var cache = IoCManager.Resolve<IResourceCache>();
        _font = cache.GetFont(FontPath, PhaseFontSize);
        _fontTimer = cache.GetFont(FontPath, TimerFontSize);

        _ents = IoCManager.Resolve<IEntityManager>();
        _player = IoCManager.Resolve<IPlayerManager>();
        _eye = IoCManager.Resolve<IEyeManager>();
        _transform = _ents.System<SharedTransformSystem>();

        MouseFilter = MouseFilterMode.Stop;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        var parentWidth = Parent?.Size.X ?? Size.X;
        SetSize = new Vector2(parentWidth, LineHeightPhase + LineHeightTimer);

        LayoutContainer.SetPosition(this, new Vector2(0f, TopMargin));
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);

        var s = UIScale;
        var width = PixelSizeBox.Width;
        var now = _timing.CurTime;

        Vector2? evacArrow = null;
        var inEvacZone = false;
        var showEvac = TryGetEvacInfo(out var evacDist, out evacArrow, out inEvacZone);

        var phaseKey = (_hud.PhaseNumber, (int) _hud.Phase, evacDist, showEvac);
        if (_cachedPhaseLine is null || !phaseKey.Equals(_phaseLineKey))
        {
            _phaseLineKey = phaseKey;
            var line = $"ФАЗА {_hud.PhaseNumber} // {PhaseName(_hud.Phase)}";
            if (showEvac)
                line += $" // {evacDist}";
            _cachedPhaseLine = line;
        }

        var phaseLine = _cachedPhaseLine;
        var timeLeft = PhaseLeft(now);
        var second = (int) timeLeft.TotalSeconds;
        if (_cachedTimer is null || second != _cachedTimerSecond)
        {
            _cachedTimerSecond = second;
            _cachedTimer = FormatTime(timeLeft);
        }

        var timer = _cachedTimer;

        var phaseSize = handle.GetDimensions(_font, phaseLine, s);
        var timerSize = handle.GetDimensions(_fontTimer, timer, s);
        var iconSize = handle.GetDimensions(_font, Icon, s * IconScale);

        var textW = Math.Max(phaseSize.X, timerSize.X);
        var totalW = textW + IconGap * s + iconSize.X;
        var left = Math.Max(0f, (width - totalW) / 2f);

        var alpha = _visible ? 1f : 0f;
        var phaseY = 0f;
        var timerY = LineHeightPhase * s;

        var phaseColor = (showEvac && inEvacZone ? Yellow : Mint).WithAlpha(alpha);

        handle.DrawString(_font, new Vector2(left, phaseY), phaseLine, s, phaseColor);

        if (evacArrow is { } arrow)
        {
            var arrowX = left + phaseSize.X + ArrowGap * s;
            DrawArrow(handle, new Vector2(arrowX, phaseY + phaseSize.Y / 2f), arrow, ArrowSize * s, phaseColor);
        }

        var timerColor = (timeLeft > TimeWarning ? White : (now.TotalSeconds % 1 < 0.5 ? Alert : White)).WithAlpha(alpha);
        handle.DrawString(_fontTimer, new Vector2(left + (textW - timerSize.X) / 2f, timerY), timer, s, timerColor);

        var totalH = LineHeightPhase * s + LineHeightTimer * s;
        var iconX = left + textW + IconGap * s;
        var iconY = phaseY + (LineHeightPhase * s - iconSize.Y) / 2f;

        _iconRect = UIBox2.FromDimensions(
            iconX - IconPadding * s,
            iconY - IconPadding * s,
            iconSize.X + IconPadding * s * 2f,
            iconSize.Y + IconPadding * s * 2f);

        _interactRect = UIBox2.FromDimensions(
            left - IconPadding * s,
            phaseY - IconPadding * s,
            totalW + IconPadding * s * 2f,
            totalH + IconPadding * s * 2f);

        if (_hovered)
            handle.DrawString(_font, new Vector2(iconX, iconY), Icon, s * IconScale, Mint);
    }

    private TimeSpan PhaseLeft(TimeSpan now)
    {
        var left = _hud.PhaseEndsAt - now;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    private bool TryGetEvacInfo(out int distTiles, out Vector2? arrow, out bool inZone)
    {
        distTiles = 0;
        arrow = null;
        inZone = false;

        if (_hud.Phase != MriyaZombieOutbreakPhase.Evacuation ||
            _hud.EvacuationTarget is not { } net ||
            _player.LocalEntity is not { } local)
            return false;

        if (!_ents.TryGetEntity(net, out var target) ||
            !_ents.TryGetComponent<TransformComponent>(local, out var localXform) ||
            !_ents.TryGetComponent<TransformComponent>(target.Value, out var targetXform) ||
            localXform.MapID != targetXform.MapID)
            return false;

        var localPos = _transform.GetWorldPosition(localXform);
        var targetPos = _transform.GetWorldPosition(targetXform);
        var delta = targetPos - localPos;
        var len = delta.Length();

        distTiles = (int) MathF.Round(len);

        inZone = MathF.Abs(delta.X) <= EvacZoneHalf && MathF.Abs(delta.Y) <= EvacZoneHalf;

        if (len > 0.5f && !inZone)
        {
            var rotated = _eye.CurrentEye.Rotation.RotateVec(delta);
            arrow = Vector2.Normalize(new Vector2(rotated.X, -rotated.Y));
        }

        return true;
    }

    private static void DrawArrow(DrawingHandleScreen handle, Vector2 center, Vector2 dir, float size, Color color)
    {
        var perp = new Vector2(-dir.Y, dir.X);
        var verts = new[]
        {
            center + dir * size,
            center - dir * size * 0.6f + perp * size * 0.6f,
            center - dir * size * 0.6f - perp * size * 0.6f,
        };

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, verts, color);
    }

    protected override bool HasPoint(Vector2 point) => _interactRect.Contains(point);

    protected override void MouseEntered()
    {
        base.MouseEntered();
        _hovered = true;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = false;
    }


    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);

        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        if (!_iconRect.Contains(args.RelativePosition))
            return;

        _visible = !_visible;
        args.Handle();
    }

    private static string PhaseName(MriyaZombieOutbreakPhase phase) => phase switch
    {
        MriyaZombieOutbreakPhase.Preparation => "ПІДГОТОВКА",
        MriyaZombieOutbreakPhase.Assault => "ШТУРМ",
        MriyaZombieOutbreakPhase.Evacuation => "ЕВАКУАЦІЯ",
        _ => string.Empty,
    };

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;

        return $"{(int) time.TotalMinutes:00}:{time.Seconds:00}";
    }
}
