using Engine.Mathematics;

namespace Engine.Animation;

public enum KeyInterpolation : byte
{
    Linear = 0,
    Step = 1,
    Cubic = 2,
}

public sealed class JointTrack
{
    public JointTrack(Vector3[] translations, Quaternion[] rotations, Vector3[] scales, byte[]? interpolation = null,
        Vector3[]? tangentIn = null, Vector3[]? tangentOut = null)
    {
        ArgumentNullException.ThrowIfNull(translations);
        ArgumentNullException.ThrowIfNull(rotations);
        ArgumentNullException.ThrowIfNull(scales);
        if (translations.Length != rotations.Length || translations.Length != scales.Length)
            throw new ArgumentException("Joint track key arrays must have the same length.");
        if (translations.Length == 0)
            throw new ArgumentException("A joint track needs at least one key.", nameof(translations));
        if (interpolation is not null && interpolation.Length != translations.Length)
            throw new ArgumentException("Interpolation array must match the key count.", nameof(interpolation));
        if (tangentIn is not null && tangentIn.Length != translations.Length)
            throw new ArgumentException("Tangent arrays must match the key count.", nameof(tangentIn));
        if (tangentOut is not null && tangentOut.Length != translations.Length)
            throw new ArgumentException("Tangent arrays must match the key count.", nameof(tangentOut));
        Translations = translations;
        Rotations = rotations;
        Scales = scales;
        Interpolation = interpolation ?? [];
        TangentIn = tangentIn;
        TangentOut = tangentOut;
    }

    public Vector3[] Translations { get; }

    public Quaternion[] Rotations { get; }

    public Vector3[] Scales { get; }

    public byte[] Interpolation { get; }

    public Vector3[]? TangentIn { get; }

    public Vector3[]? TangentOut { get; }

    public bool HasTangents => TangentIn is not null && TangentOut is not null;

    public int KeyCount => Translations.Length;

    public KeyInterpolation InterpolationAt(int index) =>
        Interpolation.Length == 0 || Interpolation[index] == (byte)KeyInterpolation.Linear
            ? KeyInterpolation.Linear
            : (KeyInterpolation)Interpolation[index];

    public void Sample(int index, float alpha, out Vector3 translation, out Quaternion rotation, out Vector3 scale)
    {
        int next = Math.Min(index + 1, KeyCount - 1);
        if (index == next)
        {
            translation = Translations[index];
            rotation = Rotations[index];
            scale = Scales[index];
            return;
        }
        switch (InterpolationAt(index))
        {
            case KeyInterpolation.Step:
                translation = Translations[index];
                rotation = Rotations[index];
                scale = Scales[index];
                return;
            case KeyInterpolation.Cubic:
                translation = Cubic(Translations, index, next, alpha);
                rotation = Quaternion.Slerp(Rotations[index], Rotations[next], alpha);
                scale = Cubic(Scales, index, next, alpha);
                return;
            default:
                translation = Vector3.Lerp(Translations[index], Translations[next], alpha);
                rotation = Quaternion.Slerp(Rotations[index], Rotations[next], alpha);
                scale = Vector3.Lerp(Scales[index], Scales[next], alpha);
                return;
        }
    }

    private Vector3 Cubic(Vector3[] values, int index, int next, float alpha)
    {
        if (HasTangents && index < values.Length && next < values.Length)
        {
            Vector3 start = values[index];
            Vector3 end = values[next];
            Vector3 startSlope = TangentOut![index];
            Vector3 endSlope = TangentIn![next];
            float alpha2 = alpha * alpha;
            float alpha3 = alpha2 * alpha;
            return ((2f * alpha3) - (3f * alpha2) + 1f) * start
                + (alpha3 - (2f * alpha2) + alpha) * startSlope
                + ((-2f * alpha3) + (3f * alpha2)) * end
                + (alpha3 - alpha2) * endSlope;
        }
        Vector3 previous = values[Math.Max(index - 1, 0)];
        Vector3 following = values[Math.Min(next + 1, values.Length - 1)];
        float squared = alpha * alpha;
        float cubed = squared * alpha;
        return 0.5f * ((2f * values[index])
            + ((-previous + values[next]) * alpha)
            + (((2f * previous) - (5f * values[index]) + (4f * values[next]) - following) * squared)
            + ((-previous + (3f * values[index]) - (3f * values[next]) + following) * cubed));
    }

    public static Vector3[] AutoTangents(Vector3[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Vector3[] tangents = new Vector3[values.Length];
        for (int index = 0; index < values.Length; index++)
        {
            Vector3 previous = values[Math.Max(index - 1, 0)];
            Vector3 following = values[Math.Min(index + 1, values.Length - 1)];
            tangents[index] = 0.5f * (following - previous);
        }
        return tangents;
    }
}

public sealed record AnimationEvent(string Name, float Time, float Value = 0f);

public sealed record AnimationCurveTrack(string Name, float[] Times, float[] Values);

public sealed class AnimationClip
{
    public AnimationClip(string name, float[] times, JointTrack?[] tracks, float frameRate = 30f)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(tracks);
        for (int index = 1; index < times.Length; index++)
        {
            if (!(times[index] > times[index - 1]))
                throw new ArgumentException("Animation clip key times must increase strictly.", nameof(times));
        }
        Name = name ?? string.Empty;
        Times = times;
        Tracks = tracks;
        FrameRate = frameRate > 0f ? frameRate : 30f;
    }

    public string Name { get; }

    public float[] Times { get; }

    public JointTrack?[] Tracks { get; }

    public float FrameRate { get; }

    public AnimationEvent[] Events { get; init; } = [];

    public AnimationCurveTrack[] Curves { get; init; } = [];

    public float Duration => Times.Length == 0 ? 0f : Times[^1];

    public int JointCount => Tracks.Length;

    public bool Loops { get; init; } = true;

    public int AnimatedJointCount
    {
        get
        {
            int count = 0;
            foreach (JointTrack? track in Tracks)
            {
                if (track is not null)
                    count++;
            }
            return count;
        }
    }

    public static AnimationClip Empty { get; } = new("Empty", [], []);
}
