using Engine.Animation;
using Engine.Mathematics;

namespace Engine.Tools.AnimationPipeline;

internal static class LocomotionBake
{
    private readonly record struct Cycle(float First, float Last, float MinimumPeriod, float MaximumPeriod, Vector3 Forward, float Duration = 1f);

    public static AnimationClip Prepare(AnimationClip clip, Skeleton skeleton, string name, out float begin, out float end)
    {
        begin = 0f;
        end = clip.Duration;
        if (clip.Times.Length < 2 || skeleton.IndexOf("pelvis") < 0 || skeleton.IndexOf("foot_l") < 0 || skeleton.IndexOf("foot_r") < 0)
            return clip;
        int pelvis = skeleton.IndexOf("pelvis");
        int left = skeleton.IndexOf("foot_l");
        int right = skeleton.IndexOf("foot_r");
        AnimationPose bind = new(skeleton);
        bind.LocalToModel();
        float ankleHeight = (Position(bind, left).Y + Position(bind, right).Y) * 0.5f;
        Vector3[] leftFeet = new Vector3[clip.Times.Length];
        Vector3[] rightFeet = new Vector3[clip.Times.Length];
        ReadFeet(clip, skeleton, left, right, leftFeet, rightFeet);
        Cycle? cycle = name switch
        {
            "walk_forward" => new Cycle(0f, 1.2f, 1.1f, 1.28f, Vector3.UnitZ),
            "run_jog" => new Cycle(3.6f, 4.4f, 0.73f, 0.95f, Vector3.UnitZ),
            "run_sprint" => new Cycle(2f, 3f, 0.52f, 0.66f, Vector3.UnitZ),
            "run_backward" => new Cycle(2f, 4.2f, 0.70f, 1.02f, -Vector3.UnitZ),
            "run_strafe_left" => new Cycle(2.55f, 4.3f, 0.56f, 0.93f, Vector3.UnitX),
            "run_strafe_right" => new Cycle(2f, 4.1f, 0.58f, 0.94f, -Vector3.UnitX),
            "walk_backward" => new Cycle(1.15f, 3.6f, 1.14f, 1.38f, -Vector3.UnitZ),
            "walk_strafe_left" => new Cycle(1.30f, 3f, 1.45f, 1.85f, Vector3.UnitX),
            "walk_strafe_right" => new Cycle(1.15f, 3.2f, 1.30f, 1.65f, -Vector3.UnitX),
            _ => null,
        };
        float duration;
        bool loop;
        (begin, end, duration, loop) = name switch
        {
            "idle_neutral" => (0f, 1f, 1f, true),
            "jump_standing" => (1.46f, 2.01f, 0.63f, false),
            "jump_running" => (2.27f, 3.09f, 0.69f, false),
            "land_soft" => (1.78f, 2.22f, 0.34f, false),
            "stop_from_run" => (1.55f, 2.43f, 0.40f, false),
            _ => (0f, clip.Duration, clip.Duration, true),
        };
        if (cycle is { } period)
        {
            (begin, end) = FindCycle(clip.Times, leftFeet, rightFeet, period);
            duration = period.Duration;
        }
        end = MathF.Min(end, clip.Duration);
        if (end <= begin)
            return clip;

        AnimationClip baked = Slice(clip, name, begin, end, duration, loop, cycle is not null || name is "idle_neutral");
        if (name is "idle_neutral" or "idle_alert")
            CenterIdleTorso(baked, skeleton, bind, pelvis);
        JointTrack? hips = baked.Tracks[pelvis];
        int parent = skeleton.ParentIndices[pelvis];
        if (hips is null || parent < 0)
            return baked;
        Vector3 vertical = Vector3.TransformDirection(Vector3.UnitY, bind.GetModelMatrix(parent).Invert());
        if (name is "jump_standing" or "jump_running")
        {
            Vector3 rest = skeleton.RestPose[pelvis].Translation;
            for (int key = 0; key < hips.KeyCount; key++)
            {
                float phase = baked.Times[key] / baked.Duration;
                hips.Translations[key] = rest + vertical * (-0.045f * (1f - phase) * (1f - phase));
            }
            return baked;
        }
        if (cycle is null && name is not ("idle_neutral" or "idle_alert" or "land_soft" or "stop_from_run"))
            return baked;

        float[] low = new float[baked.Times.Length];
        leftFeet = new Vector3[low.Length];
        rightFeet = new Vector3[low.Length];
        ReadFeet(baked, skeleton, left, right, leftFeet, rightFeet);
        for (int key = 0; key < low.Length; key++)
            low[key] = MathF.Min(leftFeet[key].Y, rightFeet[key].Y);
        if (name == "land_soft")
        {
            for (int key = 0; key < low.Length; key++)
                hips.Translations[key] += vertical * Math.Clamp(ankleHeight - low[key], -0.5f, 0.5f);
            return baked;
        }
        Array.Sort(low);
        float height = ankleHeight - low[low.Length / 4];
        for (int key = 0; key < low.Length; key++)
            hips.Translations[key] += vertical * height;
        return baked;
    }

    private static void CenterIdleTorso(AnimationClip clip, Skeleton skeleton, AnimationPose bind, int pelvis)
    {
        int chest = skeleton.IndexOf("spine_03");
        int left = skeleton.IndexOf("thigh_l");
        int right = skeleton.IndexOf("thigh_r");
        int parent = skeleton.ParentIndices[pelvis];
        if (chest < 0 || left < 0 || right < 0 || parent < 0 || clip.Tracks[pelvis] is not { } hips
            || clip.Tracks[left] is not { } thighLeft || clip.Tracks[right] is not { } thighRight)
            return;
        AnimationPose pose = new(skeleton);
        for (int joint = 0; joint < clip.Tracks.Length; joint++)
        {
            if (clip.Tracks[joint] is { } track)
                pose.SetLocalTRS(joint, track.Translations[0], track.Rotations[0], track.Scales[0]);
        }
        pose.LocalToModel();
        Vector3 rest = Position(bind, chest) - Position(bind, pelvis);
        Vector3 animated = Position(pose, chest) - Position(pose, pelvis);
        float pitch = Math.Clamp(MathF.Atan2(rest.Z, rest.Y) - MathF.Atan2(animated.Z, animated.Y), -0.12f, 0.12f);
        Vector3 axis = pose.GetModelMatrix(parent).DecomposeRotation().Inverse.Rotate(Vector3.UnitX);
        Quaternion correction = Quaternion.FromAxisAngle(axis, pitch);
        for (int key = 0; key < hips.KeyCount; key++)
        {
            Quaternion previous = hips.Rotations[key];
            hips.Rotations[key] = (correction * previous).Normalized;
            Quaternion compensate = hips.Rotations[key].Inverse * previous;
            thighLeft.Rotations[key] = (compensate * thighLeft.Rotations[key]).Normalized;
            thighRight.Rotations[key] = (compensate * thighRight.Rotations[key]).Normalized;
        }
    }

    private static (float Begin, float End) FindCycle(float[] times, Vector3[] left, Vector3[] right, Cycle cycle)
    {
        float best = float.PositiveInfinity;
        int first = 0;
        int last = times.Length - 1;
        for (int a = 1; a < times.Length - 2; a++)
        {
            if (times[a] < cycle.First || times[a] > cycle.Last)
                continue;
            float lead = Vector3.Dot(left[a] - right[a], cycle.Forward);
            float descending = MathF.Max(0f, left[a + 1].Y - left[a - 1].Y);
            float strike = descending + 0.4f * MathF.Max(0f, left[a].Y - right[a].Y) - 0.09f * lead;
            for (int b = a + 2; b < times.Length - 1; b++)
            {
                float period = times[b] - times[a];
                if (period < cycle.MinimumPeriod)
                    continue;
                if (period > cycle.MaximumPeriod)
                    break;
                float seam = Vector3.DistanceSquared(left[a], left[b]) + Vector3.DistanceSquared(right[a], right[b]);
                seam += Vector3.DistanceSquared(left[a + 1] - left[a - 1], left[b + 1] - left[b - 1]);
                seam += Vector3.DistanceSquared(right[a + 1] - right[a - 1], right[b + 1] - right[b - 1]);
                float score = seam + strike;
                if (score >= best)
                    continue;
                best = score;
                first = a;
                last = b;
            }
        }
        return (times[first], times[last]);
    }

    private static AnimationClip Slice(AnimationClip clip, string name, float begin, float end, float duration, bool loop, bool closeSeam)
    {
        if (begin == 0f && end == clip.Duration && duration == clip.Duration && loop && !closeSeam)
            return new AnimationClip(name, clip.Times, clip.Tracks, clip.FrameRate) { Loops = true, Events = clip.Events };
        int count = Math.Max(2, (int)MathF.Round((end - begin) * 60f) + 1);
        float[] times = new float[count];
        JointTrack?[] tracks = new JointTrack?[clip.JointCount];
        for (int index = 0; index < count; index++)
            times[index] = duration * index / (count - 1);
        times[^1] = duration;
        for (int joint = 0; joint < tracks.Length; joint++)
        {
            if (clip.Tracks[joint] is not { } source)
                continue;
            JointTrack target = new(new Vector3[count], new Quaternion[count], new Vector3[count]);
            tracks[joint] = target;
            for (int frame = 0; frame < count; frame++)
            {
                float fraction = (float)frame / (count - 1);
                float time = begin + fraction * (end - begin);
                Sample(clip.Times, source, time, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
                if (closeSeam && fraction > 0.85f)
                {
                    float blend = (fraction - 0.85f) / 0.15f;
                    blend *= blend * (3f - 2f * blend);
                    Sample(clip.Times, source, MathF.Max(clip.Times[0], begin + time - end),
                        out Vector3 first, out Quaternion firstRotation, out Vector3 firstScale);
                    translation = Vector3.Lerp(translation, first, blend);
                    rotation = Quaternion.Slerp(rotation, firstRotation, blend);
                    scale = Vector3.Lerp(scale, firstScale, blend);
                }
                target.Translations[frame] = translation;
                target.Rotations[frame] = rotation;
                target.Scales[frame] = scale;
            }
        }
        AnimationEvent[] events = [.. clip.Events.Where(value => value.Time >= begin && value.Time <= end)
            .Select(value => value with { Time = (value.Time - begin) * duration / (end - begin) })];
        return new AnimationClip(name, times, tracks, 60f) { Loops = loop, Events = events };
    }

    private static void Sample(float[] times, JointTrack track, float time, out Vector3 translation, out Quaternion rotation, out Vector3 scale)
    {
        int index = Array.BinarySearch(times, time);
        if (index >= 0)
        {
            track.Sample(index, 0f, out translation, out rotation, out scale);
            return;
        }
        int next = Math.Clamp(~index, 1, times.Length - 1);
        float alpha = Math.Clamp((time - times[next - 1]) / (times[next] - times[next - 1]), 0f, 1f);
        track.Sample(next - 1, alpha, out translation, out rotation, out scale);
    }

    private static void ReadFeet(AnimationClip clip, Skeleton skeleton, int left, int right, Vector3[] leftFeet, Vector3[] rightFeet)
    {
        AnimationPose pose = new(skeleton);
        for (int key = 0; key < clip.Times.Length; key++)
        {
            for (int joint = 0; joint < clip.Tracks.Length; joint++)
            {
                if (clip.Tracks[joint] is { } track)
                    pose.SetLocalTRS(joint, track.Translations[key], track.Rotations[key], track.Scales[key]);
            }
            pose.LocalToModel();
            leftFeet[key] = Position(pose, left);
            rightFeet[key] = Position(pose, right);
        }
    }

    private static Vector3 Position(AnimationPose pose, int joint) => pose.GetModelMatrix(joint).Translation;
}
