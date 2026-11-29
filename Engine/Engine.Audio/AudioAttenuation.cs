namespace Engine.Audio;

public enum AudioRolloffMode
{
    Inverse,
    Linear,
    Exponential,
}

internal static class AudioAttenuation
{
    public static float Evaluate(float distance, float minDistance, float maxDistance, AudioRolloffMode mode, float rolloffFactor)
    {
        if (!float.IsFinite(distance) || distance <= minDistance)
            return 1f;
        if (!float.IsFinite(maxDistance) || maxDistance <= minDistance || distance >= maxDistance)
            return 0f;

        float factor = MathF.Max(rolloffFactor, 0f);
        float normalized = (distance - minDistance) / (maxDistance - minDistance);
        float value = mode switch
        {
            AudioRolloffMode.Linear => 1f - factor * normalized,
            AudioRolloffMode.Exponential => MathF.Pow(distance / minDistance, -factor),
            _ => minDistance / (minDistance + factor * (distance - minDistance)),
        };
        float fade = Math.Clamp((maxDistance - distance) / ((maxDistance - minDistance) * 0.2f), 0f, 1f);
        return Math.Clamp(value, 0f, 1f) * fade * fade * (3f - 2f * fade);
    }

    public static float Blend(float distanceGain, float spatialBlend) =>
        Math.Clamp(1f - spatialBlend + spatialBlend * distanceGain, 0f, 1f);
}
