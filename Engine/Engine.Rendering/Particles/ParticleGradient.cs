using Engine.Mathematics;

namespace Engine.Rendering;

public enum ParticleGradientMode
{
    Color,
    Gradient,
    TwoColors,
    TwoGradients,
    RandomColor,
}

public sealed record ParticleGradientKey
{
    public float Time { get; set; }
    public Color Color { get; set; } = Color.White;
}

public sealed record ParticleGradientAlphaKey
{
    public float Time { get; set; }
    public float Alpha { get; set; } = 1f;
}

public sealed record ParticleGradient
{
    public ParticleGradientMode Mode { get; set; } = ParticleGradientMode.Color;
    public Color Color { get; set; } = Color.White;
    public Color ColorMax { get; set; } = Color.White;
    public List<ParticleGradientKey> Keys { get; set; } =
    [
        new() { Time = 0f, Color = Color.White },
        new() { Time = 1f, Color = Color.White },
    ];
    public List<ParticleGradientKey> MaxKeys { get; set; } =
    [
        new() { Time = 0f, Color = Color.White },
        new() { Time = 1f, Color = Color.White },
    ];
    public List<ParticleGradientAlphaKey> AlphaKeys { get; set; } =
    [
        new() { Time = 0f, Alpha = 1f },
        new() { Time = 1f, Alpha = 1f },
    ];
    public List<ParticleGradientAlphaKey> MaxAlphaKeys { get; set; } =
    [
        new() { Time = 0f, Alpha = 1f },
        new() { Time = 1f, Alpha = 1f },
    ];

    public static ParticleGradient FromKeys(Color start, Color end, float startAlpha = 1f, float endAlpha = 0f) => new()
    {
        Mode = ParticleGradientMode.Gradient,
        Keys = [new() { Time = 0f, Color = start }, new() { Time = 1f, Color = end }],
        AlphaKeys = [new() { Time = 0f, Alpha = startAlpha }, new() { Time = 1f, Alpha = endAlpha }],
    };

    public Color Evaluate(float time, float random)
    {
        float t = Math.Clamp(time, 0f, 1f);
        Color color;
        switch (Mode)
        {
            case ParticleGradientMode.Color:
                color = Color;
                break;
            case ParticleGradientMode.TwoColors:
                color = Lerp(Color, ColorMax, Math.Clamp(random, 0f, 1f));
                break;
            case ParticleGradientMode.Gradient:
                color = EvaluateGradient(Keys, AlphaKeys, t);
                break;
            case ParticleGradientMode.TwoGradients:
                color = Lerp(
                    EvaluateGradient(Keys, AlphaKeys, t),
                    EvaluateGradient(MaxKeys, MaxAlphaKeys, t),
                    Math.Clamp(random, 0f, 1f));
                break;
            case ParticleGradientMode.RandomColor:
                color = EvaluateRandom(Keys, random);
                break;
            default:
                color = Color;
                break;
        }
        return color;
    }

    private static Color EvaluateRandom(List<ParticleGradientKey> keys, float random)
    {
        if (keys is null || keys.Count == 0)
            return Color.White;
        int index = Math.Clamp((int)(Math.Clamp(random, 0f, 0.999999f) * keys.Count), 0, keys.Count - 1);
        return keys[index].Color;
    }

    private static Color EvaluateGradient(List<ParticleGradientKey> keys, List<ParticleGradientAlphaKey> alphaKeys, float time)
    {
        Color color = EvaluateColorKeys(keys, time);
        color.A = EvaluateAlphaKeys(alphaKeys, time);
        return color;
    }

    private static Color EvaluateColorKeys(List<ParticleGradientKey>? keys, float time)
    {
        if (keys is null || keys.Count == 0)
            return Color.White;
        if (keys.Count == 1)
            return keys[0].Color;
        if (time <= keys[0].Time)
            return keys[0].Color;
        if (time >= keys[^1].Time)
            return keys[^1].Color;
        int index = 0;
        while (index < keys.Count - 1 && keys[index + 1].Time < time)
            index++;
        ParticleGradientKey left = keys[index];
        ParticleGradientKey right = keys[index + 1];
        float span = right.Time - left.Time;
        float t = span <= MathUtil.Epsilon ? 1f : (time - left.Time) / span;
        return Lerp(left.Color, right.Color, t);
    }

    private static float EvaluateAlphaKeys(List<ParticleGradientAlphaKey>? keys, float time)
    {
        if (keys is null || keys.Count == 0)
            return 1f;
        if (keys.Count == 1)
            return keys[0].Alpha;
        if (time <= keys[0].Time)
            return keys[0].Alpha;
        if (time >= keys[^1].Time)
            return keys[^1].Alpha;
        int index = 0;
        while (index < keys.Count - 1 && keys[index + 1].Time < time)
            index++;
        ParticleGradientAlphaKey left = keys[index];
        ParticleGradientAlphaKey right = keys[index + 1];
        float span = right.Time - left.Time;
        float t = span <= MathUtil.Epsilon ? 1f : (time - left.Time) / span;
        return MathUtil.Lerp(left.Alpha, right.Alpha, t);
    }

    private static Color Lerp(Color a, Color b, float t) => new(
        MathUtil.Lerp(a.R, b.R, t),
        MathUtil.Lerp(a.G, b.G, t),
        MathUtil.Lerp(a.B, b.B, t),
        MathUtil.Lerp(a.A, b.A, t));
}