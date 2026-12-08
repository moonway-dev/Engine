using System.Diagnostics;
using Engine.Player;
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

    private static long At(int milliseconds) => (long)(milliseconds * (double)Stopwatch.Frequency / 1000);
}
