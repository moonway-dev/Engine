using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Player;

internal sealed class SplashScreenModule(
    Engine.UI.UiModule? ui,
    PlayerRuntimeModule player,
    PlayerOptions options) : IUpdatableModule
{
    private const string SplashResource = "Engine.UI.Splash.Splash.xaml";
    private const string SplashBaseUri = "avares://Engine.UI/Splash/Splash.xaml";

    private const float ArcDuration = 0.9f;
    private const float CoreDuration = 0.35f;
    private const float FadeDuration = 0.25f;
    private const float ArcSweep = 270f;

    private const int CenterX = 20;
    private const int CenterY = 24;
    private const int RingRadius = 15;
    private const int LogoWidth = 40;
    private const int LogoHeight = 48;
    private const float LogoFraction = 0.28f;

    private Engine.UI.UiOverlayDocument? _overlay;
    private IWindow? _window;
    private ILogger? _log;
    private float _elapsed;
    private float _fade;
    private float _layoutSize = -1f;
    private bool _finished;

    public string Name => "Splash";

    public void Initialize(IEngineContext context)
    {
        _log = context.Logging.CreateLogger(Name);

        if (!options.SplashEnabled || ui is null)
            return;

        if (!context.Services.Resolve<IRHI>().Device.Features.SupportsPresentation)
            return;

        _window = context.Services.Resolve<IWindow>();
        _overlay = ui.ShowOverlay(SplashResource, SplashBaseUri);

        if (_overlay is null)
            return;

        _log.Information("Splash presented");
    }

    public void Update(in FrameTime frameTime)
    {
        if (_finished || _overlay is null)
            return;

        float delta = MathF.Max(frameTime.UnscaledDeltaTime, 0f);
        _elapsed += delta;

        LayoutLogo();

        bool animationDone = _elapsed >= ArcDuration + CoreDuration;
        if (animationDone && player.SceneReady)
        {
            _fade += delta / FadeDuration;
            if (_fade >= 1f)
            {
                Finish();
                return;
            }
        }

        ApplyAnimation();
    }

    public void Shutdown() => Finish();

    private void ApplyAnimation()
    {
        if (_overlay is null)
            return;

        UIDocument document = _overlay.Document;

        float arcProgress = Math.Clamp(_elapsed / ArcDuration, 0f, 1f);
        float easedArcProgress = EaseInOutCubic(arcProgress);
        document.SetPathData("LogoRing", RingPath(easedArcProgress * ArcSweep));

        float coreProgress = Math.Clamp((_elapsed - ArcDuration) / CoreDuration, 0f, 1f);
        float coreScale = coreProgress <= 0f ? 0f : EaseOutBack(coreProgress);
        document.SetScale("LogoCore", coreScale, coreScale);

        if (_fade > 0f)
            document.SetOpacity("SplashRoot", Math.Clamp(1f - _fade, 0f, 1f));

        document.RequestSmoothFrames(0.5f);
    }

    private void LayoutLogo()
    {
        if (_overlay is null || _window is not { } window)
            return;

        Size2D extents = window.ClientSize;
        if (extents.Width <= 0 || extents.Height <= 0)
            return;

        float size = LogoFraction * MathF.Min(extents.Width, extents.Height);
        if (MathF.Abs(size - _layoutSize) < 0.5f)
            return;

        _layoutSize = size;
        _overlay.Document.SetSize(
            "LogoScale",
            size * LogoWidth / LogoHeight,
            size);
    }

    private void Finish()
    {
        if (_finished)
            return;

        _finished = true;
        if (_overlay is null)
            return;

        _overlay.Dispose();
        _overlay = null;
        _log?.Information("Splash finished");
    }

    private static string RingPath(float sweepDegrees)
    {
        float sweep = Math.Clamp(sweepDegrees, 0f, ArcSweep);
        if (sweep <= 0f)
            return $"M {CenterX},{CenterY - RingRadius}";

        float angle = (-90f - sweep) * (MathF.PI / 180f);
        float endX = CenterX + RingRadius * MathF.Cos(angle);
        float endY = CenterY + RingRadius * MathF.Sin(angle);
        int largeArc = sweep > 180f ? 1 : 0;

        return FormattableString.Invariant(
            $"M {CenterX},{CenterY - RingRadius} A {RingRadius},{RingRadius} 0 {largeArc} 0 {endX:0.###},{endY:0.###}");
    }

    private static float EaseInOutCubic(float value) =>
        value < 0.5f
            ? 4f * value * value * value
            : 1f - MathF.Pow(-2f * value + 2f, 3f) / 2f;

    private static float EaseOutBack(float value)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        float shifted = value - 1f;
        return 1f + c3 * shifted * shifted * shifted + c1 * shifted * shifted;
    }
}
