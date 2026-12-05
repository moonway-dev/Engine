using Engine.Mathematics;

namespace Engine.Animation;

public static class AnimationSampler
{
    public static float WrapTime(float time, float duration, bool loop)
    {
        if (duration <= 0f || !float.IsFinite(time))
            return 0f;
        if (!loop)
            return Math.Clamp(time, 0f, duration);
        float wrapped = time % duration;
        return wrapped < 0f ? wrapped + duration : wrapped;
    }

    public static void FindSegment(float[] times, float time, out int index, out float alpha)
    {
        index = 0;
        alpha = 0f;
        if (times.Length == 0)
            return;
        if (times.Length == 1)
        {
            alpha = time >= times[0] ? 1f : 0f;
            return;
        }
        if (time <= times[0])
            return;
        if (time >= times[^1])
        {
            index = times.Length - 2;
            alpha = 1f;
            return;
        }
        int low = 0;
        int high = times.Length - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (times[middle] <= time)
                low = middle;
            else
                high = middle;
        }
        index = low;
        float span = times[high] - times[low];
        alpha = span > 0f ? Math.Clamp((time - times[low]) / span, 0f, 1f) : 0f;
    }

    public static void Sample(AnimationClip clip, float time, AnimationPose destination, bool? loop = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(destination);
        if (clip.JointCount > destination.JointCount)
            throw new ArgumentException("Animation clip has more joints than the pose.", nameof(clip));
        destination.SetToRestPose();
        if (clip.Times.Length == 0 || clip.Tracks.Length == 0)
            return;
        float wrapped = WrapTime(time, clip.Duration, loop ?? clip.Loops);
        FindSegment(clip.Times, wrapped, out int index, out float alpha);
        for (int joint = 0; joint < clip.Tracks.Length; joint++)
        {
            JointTrack? track = clip.Tracks[joint];
            if (track is null)
                continue;
            int key = Math.Min(index, track.KeyCount - 1);
            track.Sample(key, alpha, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            destination.SetLocalTRS(joint, translation, rotation, scale);
        }
    }

    public static void SampleDelta(AnimationClip clip, float time, AnimationPose reference, AnimationPose destination, bool? loop = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        Sample(clip, time, destination, loop);
        destination.EnsureCompatible(reference);
        for (int joint = 0; joint < destination.JointCount; joint++)
        {
            if (clip.Tracks.Length > joint && clip.Tracks[joint] is null)
                continue;
            Vector3 baseTranslation = reference.Translations[joint];
            Quaternion baseRotation = reference.Rotations[joint];
            Vector3 baseScale = reference.Scales[joint];
            Quaternion rotation = baseRotation.Inverse * destination.Rotations[joint];
            destination.SetLocalTRS(
                joint,
                destination.Translations[joint] - baseTranslation,
                rotation,
                destination.Scales[joint] - baseScale);
        }
    }
}
