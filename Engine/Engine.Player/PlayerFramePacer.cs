using System.Diagnostics;
using Engine.RHI;

namespace Engine.Player;

internal sealed class PlayerFramePacer
{
    private long? _lastPresentedStart;
    private long _attemptStart;
    private bool _focused;

    public static bool UsesSdkPacing(ITemporalGraphics? temporal, FrameGenerationMode startupMode, FrameGenerationMode mode)
    {
        if (temporal is null || startupMode == FrameGenerationMode.Off || mode == FrameGenerationMode.Off ||
            (startupMode == FrameGenerationMode.Fsr) != (mode == FrameGenerationMode.Fsr))
            return false;
        TemporalFeature feature = mode == FrameGenerationMode.Fsr
            ? TemporalFeature.FsrFrameGeneration : TemporalFeature.DlssFrameGeneration;
        return temporal.GetSupport(feature, mode).Supported;
    }

    public bool ShouldAttempt(long now, bool visible, bool focused)
    {
        if (!visible || _focused != focused)
            _lastPresentedStart = null;
        _focused = focused;
        if (!visible)
            return false;

        if (!focused && _lastPresentedStart is long previous
            && Stopwatch.GetElapsedTime(previous, now).TotalSeconds < 1.0 / 30)
            return false;

        _attemptStart = now;
        return true;
    }

    public void OnPresented() => _lastPresentedStart = _attemptStart;
}
