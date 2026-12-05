using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;

namespace Engine.Tools.AnimationPipeline;

internal static class MotionFeatures
{
    public static AnimationCurveAsset[] Bake(AnimationClip source, Skeleton sourceRig, AnimationClip clip,
        Skeleton rig, float begin, float end, float scale)
    {
        int root = sourceRig.IndexOf(SkeletonRetarget.FindHips(sourceRig));
        int pelvis = rig.IndexOf("pelvis");
        int left = rig.IndexOf("foot_l");
        int right = rig.IndexOf("foot_r");
        if (clip.Times.Length < 2 || root < 0 || pelvis < 0 || left < 0 || right < 0)
            return [];
        bool standing = clip.Name is "idle_neutral";
        bool airborne = clip.Name.StartsWith("jump_", StringComparison.Ordinal);
        int count = clip.Times.Length;
        Vector3[] roots = new Vector3[source.Times.Length];
        float[] headings = new float[roots.Length];
        AnimationPose raw = new(sourceRig);
        for (int key = 0; key < roots.Length; key++)
        {
            Evaluate(raw, source, key);
            Matrix4x4 matrix = raw.GetModelMatrix(root);
            roots[key] = matrix.Translation * scale;
            Vector3 forward = matrix.DecomposeRotation().Rotate(Vector3.UnitZ);
            float angle = MathF.Atan2(forward.X, forward.Z);
            headings[key] = key == 0 ? angle : headings[key - 1] + MathF.IEEERemainder(angle - headings[key - 1], MathF.Tau);
        }

        (Vector3 start, _) = Sample(begin);
        (Vector3 finish, _) = Sample(end);
        AnimationPose pose = new(rig);
        pose.LocalToModel();
        float soleLeft = pose.GetModelMatrix(left).Translation.Y;
        float soleRight = pose.GetModelMatrix(right).Translation.Y;
        Dictionary<string, float[]> values = new(StringComparer.Ordinal);
        Vector3[] leftFeet = new Vector3[count];
        Vector3[] rightFeet = new Vector3[count];
        float sourceRate = (end - begin) / clip.Duration;
        for (int key = 0; key < count; key++)
        {
            float time = MathF.Min(end, begin + clip.Times[key] * sourceRate);
            (Vector3 position, float yaw) = Sample(time);
            Evaluate(pose, clip, key);
            leftFeet[key] = pose.GetModelMatrix(left).Translation;
            rightFeet[key] = pose.GetModelMatrix(right).Translation;
            Quaternion frame = Quaternion.FromAxisAngle(Vector3.UnitY, -yaw);
            WriteFuture("Near", 0.16f);
            WriteFuture("Far", 0.34f);

            void WriteFuture(string prefix, float horizon)
            {
                float future = time + horizon * sourceRate;
                (Vector3 next, float nextYaw) = future > end && clip.Loops
                    ? Sample(begin + future - end) : Sample(MathF.Min(future, end));
                if (future > end && clip.Loops)
                {
                    next += finish - start;
                }
                Vector3 move = frame.Rotate(next - position);
                Write(prefix + "X", key, standing ? 0f : -move.X);
                Write(prefix + "Y", key, standing ? 0f : move.Z);
                Write(prefix + "Yaw", key, standing ? 0f : nextYaw - yaw);
            }
        }

        for (int key = 0; key < count; key++)
        {
            WriteFoot("L", leftFeet, soleLeft);
            WriteFoot("R", rightFeet, soleRight);
            void WriteFoot(string side, Vector3[] feet, float sole)
            {
                int first = Math.Max(key - 1, 0);
                int last = Math.Min(key + 1, count - 1);
                Vector3 velocity = (feet[last] - feet[first]) / MathF.Max(0.001f, clip.Times[last] - clip.Times[first]);
                Vector3 position = feet[key];
                float lift = Math.Clamp((position.Y - sole - 0.018f) / 0.082f, 0f, 1f);
                float rising = Math.Clamp((velocity.Y - 0.13f) / 0.65f, 0f, 1f);
                float contact = standing ? 1f : airborne ? 0f : (1f - lift * lift * (3f - 2f * lift)) * (1f - rising * 0.72f);
                WriteVector(side + "P", key, position);
                WriteVector(side + "V", key, velocity);
                Write(side + "Contact", key, contact);
            }
        }
        return [.. values.Select(pair => new AnimationCurveAsset { Name = "MM_" + pair.Key, Times = clip.Times, Values = pair.Value })];

        void Write(string name, int key, float value)
        {
            if (!values.TryGetValue(name, out float[]? curve))
                values[name] = curve = new float[count];
            curve[key] = value;
        }

        void WriteVector(string name, int key, Vector3 value)
        {
            Write(name + "X", key, value.X);
            Write(name + "Y", key, value.Y);
            Write(name + "Z", key, value.Z);
        }

        (Vector3 Position, float Yaw) Sample(float time)
        {
            int index = Array.BinarySearch(source.Times, time);
            if (index >= 0)
                return (roots[index], headings[index]);
            int next = Math.Clamp(~index, 1, roots.Length - 1);
            float t = Math.Clamp((time - source.Times[next - 1]) / (source.Times[next] - source.Times[next - 1]), 0f, 1f);
            return (Vector3.Lerp(roots[next - 1], roots[next], t), headings[next - 1] + (headings[next] - headings[next - 1]) * t);
        }
    }

    private static void Evaluate(AnimationPose pose, AnimationClip clip, int key)
    {
        for (int joint = 0; joint < clip.Tracks.Length; joint++)
        {
            if (clip.Tracks[joint] is { } track)
            {
                int index = Math.Min(key, track.KeyCount - 1);
                pose.SetLocalTRS(joint, track.Translations[index], track.Rotations[index], track.Scales[index]);
            }
        }
        pose.LocalToModel();
    }
}
