using Engine.Mathematics;

namespace Engine.Rendering;

public enum ParticleCurveMode
{
    Constant,
    Curve,
    TwoConstants,
    TwoCurves,
}

public enum ParticleCurveWrap
{
    Clamp,
    Loop,
    PingPong,
}

public sealed record ParticleCurveKey
{
    public float Time { get; set; }
    public float Value { get; set; }
}

public sealed record ParticleCurve
{
    public ParticleCurveMode Mode { get; set; } = ParticleCurveMode.Constant;
    public float Constant { get; set; }
    public float ConstantMax { get; set; }
    public ParticleCurveWrap Wrap { get; set; } = ParticleCurveWrap.Clamp;
    public float WrapCount { get; set; } = 1f;
    public List<ParticleCurveKey> Keys { get; set; } = [new() { Time = 0f, Value = 1f }, new() { Time = 1f, Value = 1f }];
    public List<ParticleCurveKey> MaxKeys { get; set; } = [new() { Time = 0f, Value = 1f }, new() { Time = 1f, Value = 1f }];

    public static ParticleCurve ConstantValue(float value, float max = 0f) => new()
    {
        Mode = max > value ? ParticleCurveMode.TwoConstants : ParticleCurveMode.Constant,
        Constant = value,
        ConstantMax = max,
    };

    public static ParticleCurve FromCurve(params (float Time, float Value)[] points)
    {
        ParticleCurve curve = new() { Mode = ParticleCurveMode.Curve, Keys = [] };
        foreach ((float time, float value) in points)
            curve.Keys.Add(new ParticleCurveKey { Time = time, Value = value });
        return curve;
    }

    public float Evaluate(float time, float random)
    {
        float value = Mode switch
        {
            ParticleCurveMode.Constant => Constant,
            ParticleCurveMode.TwoConstants => MathUtil.Lerp(Constant, ConstantMax, Math.Clamp(random, 0f, 1f)),
            ParticleCurveMode.Curve => EvaluateKeys(Keys, WrapTime(time)),
            ParticleCurveMode.TwoCurves => MathUtil.Lerp(EvaluateKeys(Keys, WrapTime(time)), EvaluateKeys(MaxKeys, WrapTime(time)), Math.Clamp(random, 0f, 1f)),
            _ => Constant,
        };
        return value;
    }

    public float EvaluateBoundsMin(float time) => Mode switch
    {
        ParticleCurveMode.TwoConstants => MathF.Min(Constant, ConstantMax),
        ParticleCurveMode.TwoCurves => MathF.Min(EvaluateKeys(Keys, WrapTime(time)), EvaluateKeys(MaxKeys, WrapTime(time))),
        _ => Evaluate(time, 0f),
    };

    public float EvaluateBoundsMax(float time) => Mode switch
    {
        ParticleCurveMode.TwoConstants => MathF.Max(Constant, ConstantMax),
        ParticleCurveMode.TwoCurves => MathF.Max(EvaluateKeys(Keys, WrapTime(time)), EvaluateKeys(MaxKeys, WrapTime(time))),
        _ => Evaluate(time, 1f),
    };

    private float WrapTime(float time)
    {
        float count = MathF.Max(WrapCount, 1f);
        float scaled = time * count;
        return Wrap switch
        {
            ParticleCurveWrap.Loop => scaled - MathF.Floor(scaled),
            ParticleCurveWrap.PingPong => PingPong(scaled),
            _ => Math.Clamp(time, 0f, 1f),
        };
    }

    private static float PingPong(float value)
    {
        float wrapped = value - MathF.Floor(value * 0.5f) * 2f;
        return wrapped > 1f ? 2f - wrapped : wrapped;
    }

    private static float EvaluateKeys(List<ParticleCurveKey>? keys, float time)
    {
        if (keys is null || keys.Count == 0)
            return 0f;
        if (keys.Count == 1)
            return keys[0].Value;
        float clamped = Math.Clamp(time, 0f, 1f);
        if (clamped <= keys[0].Time)
            return keys[0].Value;
        if (clamped >= keys[^1].Time)
            return keys[^1].Value;
        int index = 0;
        while (index < keys.Count - 1 && keys[index + 1].Time < clamped)
            index++;
        ParticleCurveKey left = keys[index];
        ParticleCurveKey right = keys[index + 1];
        float span = right.Time - left.Time;
        if (span <= MathUtil.Epsilon)
            return right.Value;
        float t = (clamped - left.Time) / span;
        float previousSlope = index > 0 ? Slope(keys[index - 1], left, left, right) : Slope(left, left, left, right);
        float nextSlope = index + 2 < keys.Count ? Slope(left, right, right, keys[index + 2]) : Slope(left, right, right, right);
        return Hermite(left.Value, right.Value, previousSlope * span, nextSlope * span, t);
    }

    private static float Slope(ParticleCurveKey previous, ParticleCurveKey current, ParticleCurveKey next, ParticleCurveKey following)
    {
        float span = following.Time - previous.Time;
        if (span <= MathUtil.Epsilon)
            return 0f;
        return (following.Value - previous.Value) / span;
    }

    private static float Hermite(float from, float to, float outTangent, float inTangent, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return (2f * t3 - 3f * t2 + 1f) * from
            + (t3 - 2f * t2 + t) * outTangent
            + (-2f * t3 + 3f * t2) * to
            + (t3 - t2) * inTangent;
    }
}