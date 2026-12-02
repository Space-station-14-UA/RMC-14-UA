using System.Numerics;
using Content.Client.Resources;
using Content.Shared._Mriya.Zombies;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.IoC;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Client._Mriya.Zombies;

public sealed class MriyaZombieOutbreakHudControl : Control
{
    private static readonly Color Mint = Color.FromHex("#6FBF93");
    private static readonly Color White = Color.FromHex("#FFFFFF");
    private static readonly Color Alert = Color.FromHex("#FF4040");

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

    private static readonly TimeSpan TimeWarning = TimeSpan.FromSeconds(10);

    private readonly MriyaZombieOutbreakHudSystem _hud;
    private readonly IGameTiming _timing;
    private readonly Font _font;
    private readonly Font _fontTimer;

    private bool _hovered;

    private bool _visible = true;

    private UIBox2 _interactRect;
    private UIBox2 _iconRect;

    public MriyaZombieOutbreakHudControl(MriyaZombieOutbreakHudSystem hud)
    {
        _hud = hud;
        _timing = IoCManager.Resolve<IGameTiming>();

        var cache = IoCManager.Resolve<IResourceCache>();
        _font = cache.GetFont(FontPath, PhaseFontSize);
        _fontTimer = cache.GetFont(FontPath, TimerFontSize);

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

        var phaseLine = $"ФАЗА {_hud.PhaseNumber} // {PhaseName(_hud.Phase)}";
        var timer = FormatTime(PhaseLeft(now));

        var phaseSize = handle.GetDimensions(_font, phaseLine, s);
        var timerSize = handle.GetDimensions(_fontTimer, timer, s);
        var iconSize = handle.GetDimensions(_font, Icon, s * IconScale);

        var textW = Math.Max(phaseSize.X, timerSize.X);
        var totalW = textW + IconGap * s + iconSize.X;
        var left = Math.Max(0f, (width - totalW) / 2f);

        var alpha = _visible ? 1f : 0f;
        var phaseY = 0f;
        var timerY = LineHeightPhase * s;

        handle.DrawString(_font, new Vector2(left, phaseY), phaseLine, s, Mint.WithAlpha(alpha));

        var timerColor = (PhaseLeft(now) > TimeWarning ? White : (now.TotalSeconds % 1 < 0.5 ? Alert : White)).WithAlpha(alpha);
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
        MriyaZombieOutbreakPhase.AssaultSecond => "ШТУРМ",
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
