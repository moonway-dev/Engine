using Engine.Mathematics;

namespace Engine.Animation;

public enum AnimationTrackType
{
    Value,
    Position,
    Rotation,
    Scale,
    Method,
}

public enum AnimationInterpolationType
{
    Nearest,
    Linear,
    Cubic,
}

public enum AnimationUpdateMode
{
    Continuous,
    Discrete,
    Capture,
}

public enum AnimationLoopMode
{
    None,
    Linear,
    PingPong,
}

public sealed class AnimationTrack
{
    public AnimationTrackType Type { get; set; }

    public string Path { get; set; } = string.Empty;

    public AnimationInterpolationType Interpolation { get; set; } = AnimationInterpolationType.Linear;

    public AnimationUpdateMode UpdateMode { get; set; } = AnimationUpdateMode.Continuous;

    public bool LoopWrap { get; set; } = true;

    public float[] Times { get; set; } = [];

    public AnimationInterpolationType[] Interpolations { get; set; } = [];

    public Vector3[] TangentIn { get; set; } = [];

    public Vector3[] TangentOut { get; set; } = [];

    public float[] Floats { get; set; } = [];

    public Vector3[] Vectors { get; set; } = [];

    public Quaternion[] Quaternions { get; set; } = [];

    public string[] Methods { get; set; } = [];

    public int KeyCount => Times.Length;

    public float LastKeyTime => Times.Length == 0 ? 0f : Times[^1];

    public bool HasTangents => TangentIn.Length == KeyCount && TangentOut.Length == KeyCount;

    public AnimationInterpolationType InterpolationAt(int index) =>
        index >= 0 && index < Interpolations.Length ? Interpolations[index] : Interpolation;

    public AnimationTrack Clone() => new()
    {
        Type = Type,
        Path = Path,
        Interpolation = Interpolation,
        UpdateMode = UpdateMode,
        LoopWrap = LoopWrap,
        Times = [.. Times],
        Interpolations = [.. Interpolations],
        TangentIn = [.. TangentIn],
        TangentOut = [.. TangentOut],
        Floats = [.. Floats],
        Vectors = [.. Vectors],
        Quaternions = [.. Quaternions],
        Methods = [.. Methods],
    };
}

public sealed class AnimationData
{
    public const string Bones = "bones/";
    public const string Value = "value/";
    public const string RootMotion = "root_motion";

    public string Name { get; set; } = string.Empty;

    public float Length { get; set; }

    public AnimationLoopMode LoopMode { get; set; } = AnimationLoopMode.Linear;

    public float Step { get; set; } = 0.1f;

    public AnimationTrack[] Tracks { get; set; } = [];

    public AnimationEvent[] Events { get; set; } = [];

    public float ResolvedLength
    {
        get
        {
            if (Length > 0f)
                return Length;
            float maximum = 0f;
            foreach (AnimationTrack track in Tracks)
                maximum = MathF.Max(maximum, track.LastKeyTime);
            return maximum;
        }
    }

    public int FindTrack(string path)
    {
        for (int index = 0; index < Tracks.Length; index++)
        {
            if (string.Equals(Tracks[index].Path, path, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    public bool HasTrack(string path) => FindTrack(path) >= 0;

    public AnimationTrack? Track(string path)
    {
        int index = FindTrack(path);
        return index < 0 ? null : Tracks[index];
    }

    public static string BonePath(string joint, string property) => $"{Bones}{joint}/{property}";

    public static string ValuePath(string property) => $"{Value}{property}";

    public static bool TryParseBonePath(string path, out string joint, out string property)
    {
        joint = string.Empty;
        property = string.Empty;
        if (!path.StartsWith(Bones, StringComparison.Ordinal))
            return false;
        int separator = path.LastIndexOf('/');
        if (separator <= Bones.Length)
            return false;
        joint = path[Bones.Length..separator];
        property = path[(separator + 1)..];
        return joint.Length > 0 && property.Length > 0;
    }

    public float WrapTime(float time)
    {
        float length = ResolvedLength;
        if (length <= 0f || LoopMode == AnimationLoopMode.None)
            return Math.Clamp(time, 0f, MathF.Max(0f, length));
        float wrapped = time % length;
        if (wrapped < 0f)
            wrapped += length;
        if (LoopMode == AnimationLoopMode.PingPong)
        {
            float phase = (time % (length * 2f) + length * 2f) % (length * 2f);
            return phase <= length ? phase : length * 2f - phase;
        }
        return wrapped;
    }

    public Vector3 SampleVector(AnimationTrack track, float time, Vector3 fallback)
    {
        if (track.KeyCount == 0 || track.Vectors.Length == 0)
            return fallback;
        if (track.KeyCount == 1)
            return track.Vectors[0];
        FindKeys(track, time, out int previous, out int next, out float blend);
        return track.InterpolationAt(previous) switch
        {
            AnimationInterpolationType.Nearest => track.Vectors[previous],
            AnimationInterpolationType.Cubic => CubicVector(track, previous, next, blend),
            _ => Vector3.Lerp(track.Vectors[previous], track.Vectors[next], blend),
        };
    }

    public Quaternion SampleQuaternion(AnimationTrack track, float time, Quaternion fallback)
    {
        if (track.KeyCount == 0 || track.Quaternions.Length == 0)
            return fallback;
        if (track.KeyCount == 1)
            return track.Quaternions[0];
        FindKeys(track, time, out int previous, out int next, out float blend);
        return track.InterpolationAt(previous) switch
        {
            AnimationInterpolationType.Nearest => track.Quaternions[previous],
            _ => Quaternion.Slerp(track.Quaternions[previous], track.Quaternions[next], blend),
        };
    }

    public float SampleFloat(AnimationTrack track, float time, float fallback)
    {
        if (track.KeyCount == 0 || track.Floats.Length == 0)
            return fallback;
        if (track.KeyCount == 1)
            return track.Floats[0];
        FindKeys(track, time, out int previous, out int next, out float blend);
        return track.InterpolationAt(previous) switch
        {
            AnimationInterpolationType.Nearest => track.Floats[previous],
            _ => track.Floats[previous] + (track.Floats[next] - track.Floats[previous]) * blend,
        };
    }

    public string SampleMethod(AnimationTrack track, float time)
    {
        if (track.KeyCount == 0 || track.Methods.Length == 0)
            return string.Empty;
        return track.Methods[KeyAt(track, time)];
    }

    public int KeyAt(AnimationTrack track, float time)
    {
        int count = track.KeyCount;
        if (count == 0)
            return -1;
        if (time <= track.Times[0])
            return 0;
        if (time >= track.Times[count - 1])
            return count - 1;
        int low = 0;
        int high = count - 1;
        while (low + 1 < high)
        {
            int middle = (low + high) / 2;
            if (track.Times[middle] <= time)
                low = middle;
            else
                high = middle;
        }
        return low;
    }

    private void FindKeys(AnimationTrack track, float time, out int previous, out int next, out float blend)
    {
        previous = KeyAt(track, time);
        next = Math.Min(previous + 1, track.KeyCount - 1);
        float timeA = track.Times[previous];
        float timeB = track.Times[next];
        blend = timeB <= timeA ? 0f : Math.Clamp((time - timeA) / (timeB - timeA), 0f, 1f);
    }

    private Vector3 CubicVector(AnimationTrack track, int previous, int next, float alpha)
    {
        Vector3[] values = track.Vectors;
        Vector3 start = values[previous];
        Vector3 end = values[next];
        float alpha2 = alpha * alpha;
        float alpha3 = alpha2 * alpha;
        if (track.HasTangents)
        {
            Vector3 startSlope = track.TangentOut[previous];
            Vector3 endSlope = track.TangentIn[next];
            return ((2f * alpha3) - (3f * alpha2) + 1f) * start
                + (alpha3 - (2f * alpha2) + alpha) * startSlope
                + ((-2f * alpha3) + (3f * alpha2)) * end
                + (alpha3 - alpha2) * endSlope;
        }
        Vector3 before = values[Math.Max(previous - 1, 0)];
        Vector3 after = values[Math.Min(next + 1, values.Length - 1)];
        return 0.5f * ((2f * start)
            + ((-before + end) * alpha)
            + (((2f * before) - (5f * start) + (4f * end) - after) * alpha2)
            + ((-before + (3f * start) - (3f * end) + after) * alpha3));
    }

    public void TrackInsertKey(AnimationTrack track, float time, Vector3 vector, Quaternion quaternion, float value, string method)
    {
        int count = track.KeyCount;
        int at = count;
        for (int index = 0; index < count; index++)
        {
            if (track.Times[index] >= time)
            {
                at = index;
                break;
            }
        }

        bool hasInterpolations = track.Interpolations.Length == count;
        bool hasTangents = track.HasTangents;
        track.Times = Insert(track.Times, at, time);
        if (hasInterpolations)
            track.Interpolations = Insert(track.Interpolations, at, track.Interpolation);
        if (hasTangents)
        {
            track.TangentIn = Insert(track.TangentIn, at, Vector3.Zero);
            track.TangentOut = Insert(track.TangentOut, at, Vector3.Zero);
        }
        switch (track.Type)
        {
            case AnimationTrackType.Rotation:
                track.Quaternions = Insert(track.Quaternions, at, quaternion);
                break;
            case AnimationTrackType.Position:
            case AnimationTrackType.Scale:
                track.Vectors = Insert(track.Vectors, at, vector);
                break;
            case AnimationTrackType.Method:
                track.Methods = Insert(track.Methods, at, method);
                break;
            default:
                track.Floats = Insert(track.Floats, at, value);
                break;
        }
    }

    public void TrackRemoveKey(AnimationTrack track, int index)
    {
        if (index < 0 || index >= track.KeyCount)
            return;
        track.Times = Remove(track.Times, index);
        track.Interpolations = Remove(track.Interpolations, index);
        track.TangentIn = Remove(track.TangentIn, index);
        track.TangentOut = Remove(track.TangentOut, index);
        track.Quaternions = Remove(track.Quaternions, index);
        track.Vectors = Remove(track.Vectors, index);
        track.Floats = Remove(track.Floats, index);
        track.Methods = Remove(track.Methods, index);
    }

    public void Optimize(float tolerance = 1e-4f)
    {
        foreach (AnimationTrack track in Tracks)
        {
            int count = track.KeyCount;
            if (count < 3)
                continue;
            bool hadInterpolations = track.Interpolations.Length == count;
            bool hadTangents = track.HasTangents;
            List<int> keep = [0];
            int anchor = 0;
            for (int index = 1; index < count - 1; index++)
            {
                int next = index + 1;
                float span = track.Times[next] - track.Times[anchor];
                float t = span <= 1e-6f ? 0f : (track.Times[index] - track.Times[anchor]) / span;
                if (IsCloseToInterpolation(track, anchor, next, index, t, tolerance))
                    continue;
                keep.Add(index);
                anchor = index;
            }
            keep.Add(count - 1);
            if (keep.Count == count)
                continue;
            track.Times = [.. keep.Select(index => track.Times[index])];
            switch (track.Type)
            {
                case AnimationTrackType.Rotation:
                    track.Quaternions = [.. keep.Select(index => track.Quaternions[index])];
                    break;
                case AnimationTrackType.Position:
                case AnimationTrackType.Scale:
                    track.Vectors = [.. keep.Select(index => track.Vectors[index])];
                    break;
                case AnimationTrackType.Method:
                    track.Methods = [.. keep.Select(index => track.Methods[index])];
                    break;
                default:
                    track.Floats = [.. keep.Select(index => track.Floats[index])];
                    break;
            }
            if (track.Interpolations.Length == count && hadInterpolations)
                track.Interpolations = [.. keep.Select(index => track.Interpolations[index])];
            if (hadTangents)
            {
                track.TangentIn = [.. keep.Select(index => track.TangentIn[index])];
                track.TangentOut = [.. keep.Select(index => track.TangentOut[index])];
            }
        }
    }

    private static bool IsCloseToInterpolation(AnimationTrack track, int first, int last, int key, float t, float tolerance)
    {
        switch (track.Type)
        {
            case AnimationTrackType.Rotation:
            {
                Quaternion expected = Quaternion.Slerp(track.Quaternions[first], track.Quaternions[last], t);
                return MathF.Abs(Quaternion.Dot(expected, track.Quaternions[key])) > 1f - tolerance;
            }
            case AnimationTrackType.Position:
            case AnimationTrackType.Scale:
            {
                Vector3 expected = Vector3.Lerp(track.Vectors[first], track.Vectors[last], t);
                return (expected - track.Vectors[key]).LengthSquared < tolerance;
            }
            default:
            {
                float expected = track.Floats[first] + (track.Floats[last] - track.Floats[first]) * t;
                return MathF.Abs(expected - track.Floats[key]) < tolerance;
            }
        }
    }

    private static T[] Insert<T>(T[] source, int index, T value)
    {
        T[] result = new T[source.Length + 1];
        Array.Copy(source, 0, result, 0, index);
        result[index] = value;
        Array.Copy(source, index, result, index + 1, source.Length - index);
        return result;
    }

    private static T[] Remove<T>(T[] source, int index)
    {
        if (source.Length == 0 || index >= source.Length)
            return source;
        T[] result = new T[source.Length - 1];
        Array.Copy(source, 0, result, 0, index);
        Array.Copy(source, index + 1, result, index, source.Length - index - 1);
        return result;
    }
}

public sealed class AnimationLibrary
{
    public string Name { get; set; } = string.Empty;

    private readonly Dictionary<string, AnimationData> _animations = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, AnimationData> Animations => _animations;

    public IReadOnlyList<string> AnimationNames => [.. _animations.Keys];

    public bool HasAnimation(string name) => _animations.ContainsKey(name);

    public AnimationData? GetAnimation(string name) => _animations.TryGetValue(name, out AnimationData? animation) ? animation : null;

    public bool AddAnimation(string name, AnimationData animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        if (string.IsNullOrEmpty(name) || _animations.ContainsKey(name))
            return false;
        animation.Name = name;
        _animations[name] = animation;
        return true;
    }

    public bool RemoveAnimation(string name) => _animations.Remove(name);

    public bool RenameAnimation(string name, string newName)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(newName) || string.Equals(name, newName, StringComparison.Ordinal))
            return false;
        if (!_animations.TryGetValue(name, out AnimationData? animation) || _animations.ContainsKey(newName))
            return false;
        _animations.Remove(name);
        animation.Name = newName;
        _animations[newName] = animation;
        return true;
    }

    public static AnimationLibrary FromClip(AnimationClip clip, Skeleton? skeleton = null)
    {
        AnimationLibrary library = new();
        library.AddAnimation(clip.Name, FromClipAnimation(clip, skeleton));
        return library;
    }

    public static AnimationData FromClipAnimation(AnimationClip clip, Skeleton? skeleton)
    {
        ArgumentNullException.ThrowIfNull(clip);
        List<AnimationTrack> tracks = [];
        for (int index = 0; index < clip.Tracks.Length; index++)
        {
            JointTrack? joint = clip.Tracks[index];
            if (joint is null)
                continue;
            string name = skeleton is not null && index < skeleton.JointCount ? skeleton.JointNames[index] : index.ToString();
            AnimationInterpolationType[] interpolations = joint.Interpolation.Length == joint.KeyCount
                ? [.. joint.Interpolation.Select(MapInterpolation)]
                : [];
            tracks.Add(new AnimationTrack
            {
                Type = AnimationTrackType.Position,
                Path = AnimationData.BonePath(name, "position"),
                Times = [.. clip.Times],
                Interpolations = [.. interpolations],
                TangentIn = joint.TangentIn is { } tangentIn ? [.. tangentIn] : [],
                TangentOut = joint.TangentOut is { } tangentOut ? [.. tangentOut] : [],
                Vectors = [.. joint.Translations],
            });
            tracks.Add(new AnimationTrack
            {
                Type = AnimationTrackType.Rotation,
                Path = AnimationData.BonePath(name, "rotation"),
                Times = [.. clip.Times],
                Interpolations = [.. interpolations],
                Quaternions = [.. joint.Rotations],
            });
            tracks.Add(new AnimationTrack
            {
                Type = AnimationTrackType.Scale,
                Path = AnimationData.BonePath(name, "scale"),
                Times = [.. clip.Times],
                Interpolations = [.. interpolations],
                TangentIn = joint.TangentIn is { } scaleIn ? [.. scaleIn] : [],
                TangentOut = joint.TangentOut is { } scaleOut ? [.. scaleOut] : [],
                Vectors = [.. joint.Scales],
            });
        }
        foreach (AnimationCurveTrack curve in clip.Curves)
        {
            if (curve.Times.Length == 0 || curve.Times.Length != curve.Values.Length)
                continue;
            tracks.Add(new AnimationTrack
            {
                Type = AnimationTrackType.Value,
                Path = AnimationData.ValuePath(curve.Name),
                Times = [.. curve.Times],
                Floats = [.. curve.Values],
            });
        }
        return new AnimationData
        {
            Name = clip.Name,
            Length = clip.Duration,
            LoopMode = clip.Loops ? AnimationLoopMode.Linear : AnimationLoopMode.None,
            Tracks = [.. tracks],
            Events = [.. clip.Events],
        };
    }

    public AnimationClip ToClip(Skeleton? skeleton)
    {
        AnimationData? animation = AnimationNames.Count > 0 ? GetAnimation(AnimationNames[0]) : null;
        if (animation is null || animation.Tracks.Length == 0)
            return new AnimationClip(string.Empty, [], []);

        List<float> allTimes = [];
        foreach (AnimationTrack track in animation.Tracks)
            allTimes.AddRange(track.Times);
        allTimes.Sort();
        List<float> times = [];
        foreach (float time in allTimes)
        {
            if (times.Count == 0 || time > times[^1] + 1e-5f)
                times.Add(time);
        }
        if (times.Count == 0)
            return new AnimationClip(animation.Name, [], []);

        int jointCount = skeleton?.JointCount ?? 0;
        Dictionary<int, List<AnimationTrack>> byJoint = [];
        foreach (AnimationTrack track in animation.Tracks)
        {
            if (!AnimationData.TryParseBonePath(track.Path, out string jointName, out _))
                continue;
            int joint = ResolveJoint(skeleton, jointName);
            if (joint < 0)
                continue;
            if (!byJoint.TryGetValue(joint, out List<AnimationTrack>? jointTracks))
                byJoint[joint] = jointTracks = [];
            jointTracks.Add(track);
        }

        int slots = Math.Max(jointCount, byJoint.Count == 0 ? 0 : byJoint.Keys.Max() + 1);
        JointTrack?[] tracks = new JointTrack?[slots];
        foreach ((int joint, List<AnimationTrack> jointTracks) in byJoint)
        {
            JointRestPose rest = skeleton is not null && joint < skeleton.JointCount ? skeleton.RestPose[joint] : JointRestPose.Identity;
            AnimationTrack? position = jointTracks.FirstOrDefault(value => value.Type == AnimationTrackType.Position);
            AnimationTrack? rotation = jointTracks.FirstOrDefault(value => value.Type == AnimationTrackType.Rotation);
            AnimationTrack? scale = jointTracks.FirstOrDefault(value => value.Type == AnimationTrackType.Scale);
            AnimationTrack? interpolationSource = position ?? rotation ?? scale;
            Vector3[] translations = new Vector3[times.Count];
            Quaternion[] rotations = new Quaternion[times.Count];
            Vector3[] scales = new Vector3[times.Count];
            byte[] interpolation = new byte[times.Count];
            Vector3[]? tangentIn = null;
            Vector3[]? tangentOut = null;
            for (int index = 0; index < times.Count; index++)
            {
                float time = times[index];
                translations[index] = rest.Translation;
                rotations[index] = rest.Rotation;
                scales[index] = rest.Scale;
                interpolation[index] = (byte)KeyInterpolation.Linear;
                if (position is not null)
                    translations[index] = animation.SampleVector(position, time, rest.Translation);
                if (rotation is not null)
                    rotations[index] = animation.SampleQuaternion(rotation, time, rest.Rotation);
                if (scale is not null)
                    scales[index] = animation.SampleVector(scale, time, rest.Scale);
                int key = interpolationSource is null ? -1 : animation.KeyAt(interpolationSource, time);
                if (key >= 0 && interpolationSource is not null)
                {
                    interpolation[index] = (byte)MapInterpolation(interpolationSource.InterpolationAt(key));
                    if (interpolationSource.HasTangents)
                    {
                        tangentIn ??= new Vector3[times.Count];
                        tangentOut ??= new Vector3[times.Count];
                        tangentIn[index] = interpolationSource.TangentIn[Math.Min(key, interpolationSource.TangentIn.Length - 1)];
                        tangentOut[index] = interpolationSource.TangentOut[Math.Min(key, interpolationSource.TangentOut.Length - 1)];
                    }
                }
            }
            tracks[joint] = new JointTrack(translations, rotations, scales, interpolation, tangentIn, tangentOut);
        }

        List<AnimationCurveTrack> curves = [];
        foreach (AnimationTrack track in animation.Tracks)
        {
            if (track.Type != AnimationTrackType.Value || !track.Path.StartsWith(AnimationData.Value, StringComparison.Ordinal))
                continue;
            if (track.Times.Length == 0 || track.Times.Length != track.Floats.Length)
                continue;
            string curveName = track.Path[AnimationData.Value.Length..];
            if (curveName.Length == 0)
                continue;
            curves.Add(new AnimationCurveTrack(curveName, [.. track.Times], [.. track.Floats]));
        }
        return new AnimationClip(animation.Name, [.. times], tracks)
        {
            Events = [.. animation.Events],
            Curves = [.. curves],
            Loops = animation.LoopMode != AnimationLoopMode.None,
        };
    }

    private static int ResolveJoint(Skeleton? skeleton, string name)
    {
        if (skeleton is not null)
        {
            int index = skeleton.IndexOf(name);
            if (index >= 0)
                return index;
        }
        return int.TryParse(name, out int parsed) && parsed >= 0 ? parsed : -1;
    }

    private static AnimationInterpolationType MapInterpolation(byte value) => (KeyInterpolation)value switch
    {
        KeyInterpolation.Step => AnimationInterpolationType.Nearest,
        KeyInterpolation.Cubic => AnimationInterpolationType.Cubic,
        _ => AnimationInterpolationType.Linear,
    };

    private static KeyInterpolation MapInterpolation(AnimationInterpolationType value) => value switch
    {
        AnimationInterpolationType.Nearest => KeyInterpolation.Step,
        AnimationInterpolationType.Cubic => KeyInterpolation.Cubic,
        _ => KeyInterpolation.Linear,
    };
}