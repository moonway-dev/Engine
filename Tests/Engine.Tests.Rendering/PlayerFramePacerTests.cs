using System.Diagnostics;
using Engine.Mathematics;
using Engine.Player;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class PlayerFramePacerTests
{
    [Fact]
    public void FailedAttemptDoesNotSpendAnEligibleBackgroundSlot()
    {
        var pacer = new PlayerFramePacer();
        Assert.True(pacer.ShouldAttempt(At(0), visible: true, focused: false));
        pacer.OnPresented();
        Assert.False(pacer.ShouldAttempt(At(33), visible: true, focused: false));
        Assert.True(pacer.ShouldAttempt(At(34), visible: true, focused: false));
        Assert.True(pacer.ShouldAttempt(At(35), visible: true, focused: false));
        pacer.OnPresented();
        Assert.False(pacer.ShouldAttempt(At(68), visible: true, focused: false));
        Assert.True(pacer.ShouldAttempt(At(69), visible: true, focused: false));
    }

    [Fact]
    public void FocusedWindowDoesNotHaveAFrameRateCap()
    {
        var pacer = new PlayerFramePacer();
        for (int frame = 0; frame < 120; frame++)
        {
            Assert.True(pacer.ShouldAttempt(At(frame * 5), visible: true, focused: true));
            pacer.OnPresented();
        }
    }

    [Fact]
    public void FocusOrVisibilityChangeResetsPacing()
    {
        var pacer = new PlayerFramePacer();
        Assert.True(pacer.ShouldAttempt(At(0), visible: true, focused: true));
        pacer.OnPresented();
        Assert.True(pacer.ShouldAttempt(At(1), visible: true, focused: false));
        pacer.OnPresented();
        Assert.False(pacer.ShouldAttempt(At(2), visible: true, focused: false));
        Assert.True(pacer.ShouldAttempt(At(3), visible: true, focused: true));
        pacer.OnPresented();
        Assert.True(pacer.ShouldAttempt(At(4), visible: true, focused: false));
        pacer.OnPresented();
        Assert.False(pacer.ShouldAttempt(At(5), visible: false, focused: false));
        Assert.True(pacer.ShouldAttempt(At(6), visible: true, focused: false));
    }

    [Theory]
    [InlineData(FrameGenerationMode.Dlss, FrameGenerationMode.Dlss4X, TemporalFeature.DlssFrameGeneration)]
    [InlineData(FrameGenerationMode.Fsr, FrameGenerationMode.Fsr, TemporalFeature.FsrFrameGeneration)]
    public void SdkPacingRequiresAnAttachedProviderThatSupportsTheRequestedMode(FrameGenerationMode startupMode,
        FrameGenerationMode mode, TemporalFeature feature)
    {
        var temporal = new TemporalSupport(feature, mode);
        FrameGenerationMode otherProvider = mode == FrameGenerationMode.Fsr ? FrameGenerationMode.Dlss : FrameGenerationMode.Fsr;
        Assert.True(PlayerFramePacer.UsesSdkPacing(temporal, startupMode, mode));
        Assert.False(PlayerFramePacer.UsesSdkPacing(new TemporalSupport(feature, FrameGenerationMode.Off), startupMode, mode));
        Assert.False(PlayerFramePacer.UsesSdkPacing(new TemporalSupport(feature, FrameGenerationMode.Off), startupMode, FrameGenerationMode.Off));
        Assert.False(PlayerFramePacer.UsesSdkPacing(temporal, FrameGenerationMode.Off, mode));
        Assert.False(PlayerFramePacer.UsesSdkPacing(temporal, otherProvider, mode));
        Assert.False(PlayerFramePacer.UsesSdkPacing(null, startupMode, mode));
    }

    private static long At(int milliseconds) => (long)(milliseconds * (double)Stopwatch.Frequency / 1000);

    private sealed class TemporalSupport(TemporalFeature supportedFeature, FrameGenerationMode supportedMode) : ITemporalGraphics
    {
        public TemporalFeatureSupport GetSupport(TemporalFeature feature, FrameGenerationMode mode) => new(
            feature == supportedFeature && mode == supportedMode, string.Empty);

        public int PresentedFrames => throw new NotSupportedException();
        public Size2D GetRenderSize(TemporalFeature feature, TemporalQuality quality, Size2D output) => throw new NotSupportedException();
        public bool Evaluate(ICommandBuffer commandBuffer, in TemporalFrame frame) => throw new NotSupportedException();
        public bool PrepareFrameGeneration(ICommandBuffer commandBuffer, in TemporalPresentationFrame frame) => throw new NotSupportedException();
        public void SetFrameGeneration(FrameGenerationMode mode) => throw new NotSupportedException();
        public void Invalidate(uint viewId) => throw new NotSupportedException();
    }
}
