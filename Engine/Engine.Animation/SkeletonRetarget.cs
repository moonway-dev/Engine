using Engine.Mathematics;

namespace Engine.Animation;

public sealed class AnimationRetargetMap
{
    public Dictionary<string, string> Joints { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Unmapped { get; } = new(StringComparer.Ordinal);

    public float Scale { get; set; } = 1f;

    public int Count => Joints.Count;

    public bool TryMap(string source, out string target) => Joints.TryGetValue(source, out target!);

    public string Map(string source) => Joints.TryGetValue(source, out string? target) ? target : source;

    public IEnumerable<string> MappedSources => Joints.Keys;
}

public static class SkeletonRetarget
{
    private const float RootVerticalLimit = 0.4f;

    private enum Family
    {
        None,
        Root,
        Spine,
        Neck,
        Head,
        Arm,
        Leg,
        Finger,
    }

    private readonly record struct Slot(Family Family, int Side, string Digit, int Index, bool Valid);

    public static AnimationRetargetMap BuildMap(Skeleton source, Skeleton target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        AnimationRetargetMap map = new();
        HashSet<string> handled = new(StringComparer.Ordinal);
        foreach (string name in source.JointNames)
        {
            Slot slot = Classify(name);
            if (!slot.Valid)
                continue;
            foreach (string candidate in target.JointNames)
            {
                if (handled.Contains(candidate))
                    continue;
                if (!Match(slot, Classify(candidate)))
                    continue;
                handled.Add(candidate);
                map.Joints[name] = candidate;
                break;
            }
        }

        foreach (string name in source.JointNames)
        {
            if (!map.Joints.ContainsKey(name))
                map.Unmapped[name] = string.Empty;
        }
        return map;
    }

    public static float PositionScale(Skeleton source, Skeleton target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        float sourceHeight = ChainHeight(source, FindHips(source), [], []);
        float targetHeight = ChainHeight(target, FindHips(target), [], []);
        if (sourceHeight > 1e-4f && targetHeight > 1e-4f)
            return targetHeight / sourceHeight;
        float sourceExtent = ModelHeight(source, [], []);
        float targetExtent = ModelHeight(target, [], []);
        if (sourceExtent > 1e-4f && targetExtent > 1e-4f)
            return targetExtent / sourceExtent;
        return 1f;
    }

    public static string FindHips(Skeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        foreach (string name in skeleton.JointNames)
        {
            if (Classify(name) is { Family: Family.Spine, Index: 0, Valid: true })
                return name;
        }
        return skeleton.JointNames.Length > 0 ? skeleton.JointNames[0] : string.Empty;
    }

    private static float ChainHeight(Skeleton skeleton, string jointName, ReadOnlySpan<Vector3> translations, ReadOnlySpan<Quaternion> rotations)
    {
        int index = skeleton.IndexOf(jointName);
        if (index < 0)
            return 0f;
        Vector3 position = Vector3.Zero;
        Quaternion rotation = Quaternion.Identity;
        ReadOnlySpan<int> parents = skeleton.ParentIndices;
        List<int> chain = [];
        for (int joint = index; joint >= 0; joint = parents[joint])
            chain.Add(joint);
        chain.Reverse();
        foreach (int joint in chain)
        {
            position += rotation.Rotate(TranslationsAt(translations, skeleton, joint));
            rotation = rotation * RotationsAt(rotations, skeleton, joint);
        }
        return position.Y;
    }

    private static float ModelHeight(Skeleton skeleton, ReadOnlySpan<Vector3> translations, ReadOnlySpan<Quaternion> rotations)
    {
        Vector3[] positions = new Vector3[skeleton.JointCount];
        Quaternion[] models = new Quaternion[skeleton.JointCount];
        float minimum = float.MaxValue;
        float maximum = float.MinValue;
        for (int joint = 0; joint < skeleton.JointCount; joint++)
        {
            int parent = skeleton.ParentIndices[joint];
            Quaternion local = RotationsAt(rotations, skeleton, joint);
            if (parent >= 0)
            {
                positions[joint] = positions[parent] + models[parent].Rotate(TranslationsAt(translations, skeleton, joint));
                models[joint] = models[parent] * local;
            }
            else
            {
                positions[joint] = TranslationsAt(translations, skeleton, joint);
                models[joint] = local;
            }
            minimum = MathF.Min(minimum, positions[joint].Y);
            maximum = MathF.Max(maximum, positions[joint].Y);
        }
        return maximum - minimum;
    }

    private static Vector3 TranslationsAt(ReadOnlySpan<Vector3> values, Skeleton skeleton, int joint) =>
        values.Length == skeleton.JointCount ? values[joint] : skeleton.RestPose[joint].Translation;

    private static Quaternion RotationsAt(ReadOnlySpan<Quaternion> values, Skeleton skeleton, int joint) =>
        values.Length == skeleton.JointCount ? values[joint] : skeleton.RestPose[joint].Rotation;

    private static Quaternion[] AccumulateBind(Skeleton skeleton)
    {
        Quaternion[] models = new Quaternion[skeleton.JointCount];
        for (int joint = 0; joint < skeleton.JointCount; joint++)
        {
            int parent = skeleton.ParentIndices[joint];
            Quaternion local = skeleton.RestPose[joint].Rotation;
            models[joint] = parent >= 0 ? models[parent] * local : local;
        }
        return models;
    }

    private static Quaternion Heading(Skeleton skeleton)
    {
        int left = -1;
        int right = -1;
        for (int joint = 0; joint < skeleton.JointCount; joint++)
        {
            if (Classify(skeleton.JointNames[joint]) is not { Family: Family.Leg, Index: 0 } slot)
                continue;
            if (slot.Side == 1)
                left = joint;
            else if (slot.Side == 2)
                right = joint;
        }
        if (left < 0 || right < 0)
            return Quaternion.Identity;
        AnimationPose bind = new(skeleton);
        bind.LocalToModel();
        Vector3 across = bind.GetModelMatrix(left).Translation - bind.GetModelMatrix(right).Translation;
        Vector3 forward = Vector3.Cross(across, Vector3.UnitY);
        return forward.LengthSquared > 1e-8f
            ? Quaternion.LookRotation(forward, Vector3.UnitY)
            : Quaternion.Identity;
    }

    private static int[] BuildTargetIndices(Skeleton sourceSkeleton, Skeleton targetSkeleton, AnimationRetargetMap map)
    {
        int[] targets = new int[sourceSkeleton.JointCount];
        Array.Fill(targets, -1);
        for (int joint = 0; joint < sourceSkeleton.JointCount; joint++)
        {
            if (!map.TryMap(sourceSkeleton.JointNames[joint], out string targetName))
                continue;
            targets[joint] = targetSkeleton.IndexOf(targetName);
        }
        return targets;
    }

    private static int CountKeys(AnimationClip source, ReadOnlySpan<int> targets)
    {
        int keys = 0;
        for (int joint = 0; joint < source.Tracks.Length; joint++)
        {
            if (joint < targets.Length && targets[joint] < 0)
                continue;
            if (source.Tracks[joint] is { } track)
                keys = Math.Max(keys, track.KeyCount);
        }
        if (source.Times.Length > 0)
            keys = Math.Min(keys, source.Times.Length);
        return keys;
    }

    public static AnimationClip Apply(AnimationClip source, Skeleton sourceSkeleton, Skeleton targetSkeleton, AnimationRetargetMap map)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceSkeleton);
        ArgumentNullException.ThrowIfNull(targetSkeleton);
        ArgumentNullException.ThrowIfNull(map);
        float scale = map.Scale <= 0f ? 1f : map.Scale;
        int[] targets = BuildTargetIndices(sourceSkeleton, targetSkeleton, map);
        int keys = CountKeys(source, targets);
        Quaternion[] sourceBind = AccumulateBind(sourceSkeleton);
        Quaternion[] targetBind = AccumulateBind(targetSkeleton);
        Quaternion alignment = Heading(targetSkeleton) * Heading(sourceSkeleton).Inverse;
        Quaternion inverseAlignment = alignment.Inverse;
        int[] sources = new int[targetSkeleton.JointCount];
        Array.Fill(sources, -1);
        for (int joint = 0; joint < sourceSkeleton.JointCount; joint++)
        {
            if (targets[joint] >= 0 && joint < source.Tracks.Length && source.Tracks[joint] is { KeyCount: > 0 })
                sources[targets[joint]] = joint;
        }

        int motion = Array.FindIndex(sources, joint => joint >= 0 && Classify(sourceSkeleton.JointNames[joint]).Family == Family.Root);
        if (motion < 0)
        {
            int hips = sourceSkeleton.IndexOf(FindHips(sourceSkeleton));
            if (hips >= 0 && targets[hips] >= 0 && sources[targets[hips]] == hips)
                motion = targets[hips];
        }

        JointTrack?[] tracks = new JointTrack?[targetSkeleton.JointCount];
        for (int joint = 0; joint < tracks.Length; joint++)
        {
            if (keys == 0 || sources[joint] < 0)
                continue;
            JointTrack input = source.Tracks[sources[joint]]!;
            byte[]? interpolation = input.Interpolation.Length == 0 ? null : new byte[keys];
            if (interpolation is not null)
            {
                for (int key = 0; key < keys; key++)
                {
                    if (input.InterpolationAt(Math.Min(key, input.KeyCount - 1)) == KeyInterpolation.Step)
                        interpolation[key] = (byte)KeyInterpolation.Step;
                }
            }
            tracks[joint] = new JointTrack(new Vector3[keys], new Quaternion[keys], new Vector3[keys], interpolation);
        }

        Quaternion[] sourceModel = new Quaternion[sourceSkeleton.JointCount];
        Quaternion[] targetModel = new Quaternion[targetSkeleton.JointCount];
        for (int key = 0; key < keys; key++)
        {
            for (int joint = 0; joint < sourceModel.Length; joint++)
            {
                int parent = sourceSkeleton.ParentIndices[joint];
                JointTrack? track = joint < source.Tracks.Length ? source.Tracks[joint] : null;
                Quaternion local = track is { KeyCount: > 0 } ? track.Rotations[Math.Min(key, track.KeyCount - 1)] : sourceSkeleton.RestPose[joint].Rotation;
                sourceModel[joint] = parent >= 0 ? sourceModel[parent] * local : local;
            }
            for (int joint = 0; joint < targetModel.Length; joint++)
            {
                int parent = targetSkeleton.ParentIndices[joint];
                Quaternion parentModel = parent >= 0 ? targetModel[parent] : Quaternion.Identity;
                JointRestPose rest = targetSkeleton.RestPose[joint];
                if (tracks[joint] is not { } track)
                {
                    targetModel[joint] = parentModel * rest.Rotation;
                    continue;
                }

                int from = sources[joint];
                Quaternion delta = alignment * sourceModel[from] * sourceBind[from].Inverse * inverseAlignment;
                targetModel[joint] = (delta * targetBind[joint]).Normalized;
                track.Rotations[key] = (parentModel.Inverse * targetModel[joint]).Normalized;
                track.Translations[key] = rest.Translation;
                track.Scales[key] = rest.Scale;
                if (joint != motion)
                    continue;

                JointTrack sourceTrack = source.Tracks[from]!;
                Vector3 reference = sourceSkeleton.RestPose[from].Translation;
                if (reference.LengthSquared < 1e-8f && Classify(sourceSkeleton.JointNames[from]).Family == Family.Spine)
                    reference = sourceTrack.Translations[0];
                int sourceParent = sourceSkeleton.ParentIndices[from];
                Quaternion sourceParentBind = sourceParent >= 0 ? sourceBind[sourceParent] : Quaternion.Identity;
                Vector3 offset = alignment.Rotate(sourceParentBind.Rotate(sourceTrack.Translations[Math.Min(key, sourceTrack.KeyCount - 1)] - reference));
                float height = Math.Clamp(offset.Y * scale, -RootVerticalLimit, RootVerticalLimit);
                track.Translations[key] += parentModel.Inverse.Rotate(Vector3.UnitY * height);
            }
        }

        return new AnimationClip(source.Name, source.Times[..Math.Min(source.Times.Length, keys)], tracks, source.FrameRate)
        {
            Loops = source.Loops,
            Events = [.. source.Events],
            Curves = [.. source.Curves],
        };
    }

    private static bool Match(Slot source, Slot target)
    {
        if (source.Family != target.Family || source.Side != target.Side)
            return false;
        if (source.Family == Family.Finger)
            return string.Equals(source.Digit, target.Digit, StringComparison.Ordinal) && source.Index == target.Index;
        if (source.Family == Family.Root || source.Family == Family.Head)
            return true;
        return source.Index == target.Index;
    }

    private static Slot Classify(string name)
    {
        if (string.IsNullOrEmpty(name))
            return default;
        string value = name.Trim();
        if (value.EndsWith("_Skeleton", StringComparison.OrdinalIgnoreCase))
            value = value[..^"_Skeleton".Length];
        value = value.ToLowerInvariant();
        if (value.EndsWith("end", StringComparison.Ordinal) || value.EndsWith("tip", StringComparison.Ordinal))
            return default;

        int side = 0;
        if (value.StartsWith("left", StringComparison.Ordinal) || value.EndsWith("_l", StringComparison.Ordinal) || value.Contains("_l_", StringComparison.Ordinal))
            side = 1;
        else if (value.StartsWith("right", StringComparison.Ordinal) || value.EndsWith("_r", StringComparison.Ordinal) || value.Contains("_r_", StringComparison.Ordinal))
            side = 2;

        string core = value
            .Replace("left", string.Empty, StringComparison.Ordinal)
            .Replace("right", string.Empty, StringComparison.Ordinal)
            .Replace("_l", string.Empty, StringComparison.Ordinal)
            .Replace("_r", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty);

        if (core == "root")
            return new Slot(Family.Root, 0, string.Empty, 0, true);
        if (core is "hips" or "pelvis")
            return new Slot(Family.Spine, 0, string.Empty, 0, true);
        if (core.StartsWith("spine", StringComparison.Ordinal))
            return new Slot(Family.Spine, 0, string.Empty, ParseIndex(core, "spine"), true);
        if (core.StartsWith("chest", StringComparison.Ordinal) || core.StartsWith("upperchest", StringComparison.Ordinal))
            return new Slot(Family.Spine, 0, string.Empty, 3, true);
        if (core == "head")
            return new Slot(Family.Head, 0, string.Empty, 0, true);
        if (core.StartsWith("neck", StringComparison.Ordinal))
            return new Slot(Family.Neck, 0, string.Empty, ParseIndex(core, "neck"), true);

        if (core.StartsWith("clavicle", StringComparison.Ordinal) || core.StartsWith("shoulder", StringComparison.Ordinal))
            return new Slot(Family.Arm, side, string.Empty, 0, true);
        if (core.StartsWith("upperarm", StringComparison.Ordinal) || core == "arm")
            return new Slot(Family.Arm, side, string.Empty, 1, true);
        if (core.StartsWith("lowerarm", StringComparison.Ordinal) || core.StartsWith("forearm", StringComparison.Ordinal))
            return new Slot(Family.Arm, side, string.Empty, 2, true);
        if (core == "hand")
            return new Slot(Family.Arm, side, string.Empty, 3, true);

        if (core.StartsWith("thigh", StringComparison.Ordinal) || core.StartsWith("upleg", StringComparison.Ordinal) || core.StartsWith("upperleg", StringComparison.Ordinal) || core == "leg")
            return new Slot(Family.Leg, side, string.Empty, 0, true);
        if (core.StartsWith("calf", StringComparison.Ordinal) || core.StartsWith("shin", StringComparison.Ordinal) || core.StartsWith("lowerleg", StringComparison.Ordinal))
            return new Slot(Family.Leg, side, string.Empty, 1, true);
        if (core == "foot" || core == "ankle")
            return new Slot(Family.Leg, side, string.Empty, 2, true);
        if (core.StartsWith("ball", StringComparison.Ordinal) || core.StartsWith("toe", StringComparison.Ordinal))
            return new Slot(Family.Leg, side, string.Empty, 3, true);

        foreach (string digit in (string[])["thumb", "index", "middle", "ring", "pinky"])
        {
            int position = core.IndexOf(digit, StringComparison.Ordinal);
            if (position < 0)
                continue;
            string tail = core[(position + digit.Length)..];
            int index = 0;
            foreach (char character in tail)
            {
                if (!char.IsAsciiDigit(character))
                    break;
                index = index * 10 + (character - '0');
            }
            if (index == 0)
                index = 1;
            return new Slot(Family.Finger, side, digit, index, true);
        }

        return default;
    }

    private static int ParseIndex(string core, string prefix)
    {
        string tail = core[prefix.Length..];
        int index = 0;
        foreach (char character in tail)
        {
            if (!char.IsAsciiDigit(character))
                break;
            index = index * 10 + (character - '0');
        }
        return index == 0 ? 1 : index;
    }
}
