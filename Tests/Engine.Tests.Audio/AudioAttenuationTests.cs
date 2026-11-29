using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class AudioAttenuationTests
{
    [Fact]
    public void DistanceInsideMinimumIsFullVolume()
    {
        Assert.Equal(1f, AudioAttenuation.Evaluate(0.5f, 1f, 50f, AudioRolloffMode.Inverse, 1f));
    }

    [Fact]
    public void DistanceBeyondMaximumIsSilent()
    {
        Assert.Equal(0f, AudioAttenuation.Evaluate(60f, 1f, 50f, AudioRolloffMode.Inverse, 1f));
    }

    [Fact]
    public void InverseCurveAttenuatesWithDistance()
    {
        float near = AudioAttenuation.Evaluate(2f, 1f, 50f, AudioRolloffMode.Inverse, 1f);
        float far = AudioAttenuation.Evaluate(10f, 1f, 50f, AudioRolloffMode.Inverse, 1f);
        Assert.InRange(near, 0f, 1f);
        Assert.True(near > far);
        Assert.Equal(1f / 2f, near, 3);
    }

    [Fact]
    public void LinearCurveReachesSilenceAtMaximum()
    {
        Assert.Equal(0.5f, AudioAttenuation.Evaluate(25.5f, 1f, 50f, AudioRolloffMode.Linear, 1f), 2);
    }

    [Fact]
    public void ExponentialCurveAttenuatesWithDistance()
    {
        float near = AudioAttenuation.Evaluate(2f, 1f, 50f, AudioRolloffMode.Exponential, 2f);
        float far = AudioAttenuation.Evaluate(10f, 1f, 50f, AudioRolloffMode.Exponential, 2f);
        Assert.True(near > far);
    }

    [Theory]
    [InlineData(AudioRolloffMode.Inverse, 1f)]
    [InlineData(AudioRolloffMode.Exponential, 1f)]
    [InlineData(AudioRolloffMode.Linear, 0.25f)]
    [InlineData(AudioRolloffMode.Inverse, 0f)]
    public void RolloffFadesSmoothlyEvenOverAShortDistance(AudioRolloffMode mode, float factor)
    {
        float halfway = AudioAttenuation.Evaluate(1.09f, 1f, 1.1f, mode, factor);
        float nearLimit = AudioAttenuation.Evaluate(1.0999f, 1f, 1.1f, mode, factor);
        Assert.InRange(halfway, 0.38f, 0.51f);
        Assert.InRange(nearLimit, 0.00001f, 0.0001f);
        Assert.Equal(0f, AudioAttenuation.Evaluate(1.1f, 1f, 1.1f, mode, factor));
        Assert.Equal(0f, AudioAttenuation.Evaluate(1.11f, 1f, 1.1f, mode, factor));
    }

    [Fact]
    public void SpatialBlendMixesFlatAndAttenuatedGain()
    {
        Assert.Equal(1f, AudioAttenuation.Blend(0.25f, 0f));
        Assert.Equal(0.25f, AudioAttenuation.Blend(0.25f, 1f));
        Assert.Equal(0.625f, AudioAttenuation.Blend(0.25f, 0.5f));
    }
}
