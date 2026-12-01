using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public class ParticleCurveTests
{
    [Fact]
    public void ConstantMode_ReturnsConstant()
    {
        ParticleCurve curve = ParticleCurve.ConstantValue(3.5f);
        Assert.Equal(3.5f, curve.Evaluate(0f, 0f), 3);
        Assert.Equal(3.5f, curve.Evaluate(1f, 1f), 3);
    }

    [Fact]
    public void TwoConstants_InterpolatesByRandom()
    {
        ParticleCurve curve = ParticleCurve.ConstantValue(2f, 6f);
        Assert.Equal(ParticleCurveMode.TwoConstants, curve.Mode);
        Assert.Equal(2f, curve.Evaluate(0f, 0f), 3);
        Assert.Equal(4f, curve.Evaluate(0f, 0.5f), 3);
        Assert.Equal(6f, curve.Evaluate(0f, 1f), 3);
    }

    [Fact]
    public void CurveMode_InterpolatesBetweenKeys()
    {
        ParticleCurve curve = ParticleCurve.FromCurve((0f, 0f), (0.5f, 1f), (1f, 0f));
        Assert.Equal(0f, curve.Evaluate(0f, 0f), 3);
        Assert.Equal(1f, curve.Evaluate(0.5f, 0f), 3);
        Assert.Equal(0f, curve.Evaluate(1f, 0f), 3);
        Assert.InRange(curve.Evaluate(0.25f, 0f), 0.35f, 0.75f);
    }

    [Fact]
    public void WrapModes_RepeatCurve()
    {
        ParticleCurve loop = ParticleCurve.FromCurve((0f, 0f), (1f, 1f)) with { Mode = ParticleCurveMode.Curve, Wrap = ParticleCurveWrap.Loop, WrapCount = 2f };
        Assert.Equal(loop.Evaluate(0.25f, 0f), loop.Evaluate(0.75f, 0f), 3);
        ParticleCurve pingPong = loop with { Wrap = ParticleCurveWrap.PingPong };
        Assert.Equal(pingPong.Evaluate(0.25f, 0f), pingPong.Evaluate(0.75f, 0f), 3);
    }

    [Fact]
    public void TwoCurves_BlendByRandom()
    {
        ParticleCurve curve = new()
        {
            Mode = ParticleCurveMode.TwoCurves,
            Keys = [new() { Time = 0f, Value = 0f }, new() { Time = 1f, Value = 2f }],
            MaxKeys = [new() { Time = 0f, Value = 4f }, new() { Time = 1f, Value = 4f }],
        };
        Assert.Equal(1f, curve.Evaluate(0.5f, 0f), 2);
        Assert.Equal(4f, curve.Evaluate(0.5f, 1f), 2);
        Assert.Equal(2.5f, curve.Evaluate(0.5f, 0.5f), 2);
    }

    [Fact]
    public void Bounds_ReturnExtremes()
    {
        ParticleCurve curve = ParticleCurve.ConstantValue(2f, 7f);
        Assert.Equal(2f, curve.EvaluateBoundsMin(0f), 3);
        Assert.Equal(7f, curve.EvaluateBoundsMax(0f), 3);
    }
}

public class ParticleGradientTests
{
    [Fact]
    public void ColorMode_ReturnsSingleColor()
    {
        ParticleGradient gradient = new() { Mode = ParticleGradientMode.Color, Color = new Color(1f, 0f, 0f, 0.5f) };
        Color color = gradient.Evaluate(0.5f, 0.5f);
        Assert.Equal(1f, color.R, 3);
        Assert.Equal(0f, color.G, 3);
        Assert.Equal(0.5f, color.A, 3);
    }

    [Fact]
    public void TwoColors_InterpolateByRandom()
    {
        ParticleGradient gradient = new()
        {
            Mode = ParticleGradientMode.TwoColors,
            Color = new Color(0f, 0f, 0f),
            ColorMax = new Color(1f, 1f, 1f),
        };
        Assert.Equal(0f, gradient.Evaluate(0f, 0f).R, 3);
        Assert.Equal(1f, gradient.Evaluate(0f, 1f).R, 3);
        Assert.Equal(0.5f, gradient.Evaluate(0f, 0.5f).R, 3);
    }

    [Fact]
    public void GradientMode_InterpolatesColorAndAlphaKeys()
    {
        ParticleGradient gradient = ParticleGradient.FromKeys(new Color(1f, 0f, 0f), new Color(0f, 0f, 1f), 1f, 0f);
        Color start = gradient.Evaluate(0f, 0f);
        Color end = gradient.Evaluate(1f, 0f);
        Color middle = gradient.Evaluate(0.5f, 0f);
        Assert.Equal(1f, start.R, 3);
        Assert.Equal(1f, start.A, 3);
        Assert.Equal(1f, end.B, 3);
        Assert.Equal(0f, end.A, 3);
        Assert.InRange(middle.R, 0.4f, 0.6f);
        Assert.InRange(middle.A, 0.4f, 0.6f);
    }

    [Fact]
    public void RandomColor_PicksFromKeys()
    {
        ParticleGradient gradient = new()
        {
            Mode = ParticleGradientMode.RandomColor,
            Keys =
            [
                new() { Time = 0f, Color = new Color(1f, 0f, 0f) },
                new() { Time = 1f, Color = new Color(0f, 1f, 0f) },
            ],
        };
        Assert.Equal(1f, gradient.Evaluate(0f, 0.1f).R, 3);
        Assert.Equal(1f, gradient.Evaluate(0f, 0.9f).G, 3);
    }

    [Fact]
    public void TwoGradients_BlendByRandom()
    {
        ParticleGradient gradient = new()
        {
            Mode = ParticleGradientMode.TwoGradients,
            Keys = [new() { Time = 0f, Color = new Color(0f, 0f, 0f) }],
            MaxKeys = [new() { Time = 0f, Color = new Color(1f, 1f, 1f) }],
        };
        Assert.Equal(0f, gradient.Evaluate(0f, 0f).R, 3);
        Assert.Equal(1f, gradient.Evaluate(0f, 1f).R, 3);
    }
}