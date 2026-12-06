namespace Engine.Scripting;

public static class Mathf
{
    public const float Pi = MathF.PI;
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    public static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);
    public static float Lerp(float start, float end, float t) => start + (end - start) * Clamp01(t);
    public static float InverseLerp(float start, float end, float value) =>
        start == end ? 0f : Clamp01((value - start) / (end - start));

    public static float SmoothStep(float start, float end, float t)
    {
        t = Clamp01(t);
        return start + (end - start) * (t * t * (3f - 2f * t));
    }

    public static float MoveTowards(float current, float target, float maxDelta)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDelta);
        return current + Math.Clamp(target - current, -maxDelta, maxDelta);
    }

    public static float Repeat(float value, float length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return value - MathF.Floor(value / length) * length;
    }

    public static float DeltaAngle(float current, float target)
    {
        float difference = Repeat(target - current, 360f);
        return difference > 180f ? difference - 360f : difference;
    }
}
