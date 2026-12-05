using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Animation;
using Engine.Mathematics;

namespace Engine.Assets;

public sealed class AnimationTrackAsset
{
    public int Joint { get; set; }

    public string JointName { get; set; } = string.Empty;

    public Vector3[] Translations { get; set; } = [];

    public Quaternion[] Rotations { get; set; } = [];

    public Vector3[] Scales { get; set; } = [];

    public byte[] Interpolation { get; set; } = [];

    public Vector3[]? TangentIn { get; set; }

    public Vector3[]? TangentOut { get; set; }

    [JsonIgnore]
    public bool HasTangents => TangentIn is not null && TangentOut is not null && TangentIn.Length == Translations.Length;

    [JsonIgnore]
    public int KeyCount => Translations.Length;

    public KeyInterpolation InterpolationAt(int index) =>
        Interpolation.Length == 0 || Interpolation.Length <= index || Interpolation[index] == (byte)KeyInterpolation.Linear
            ? KeyInterpolation.Linear
            : (KeyInterpolation)Interpolation[index];

    public Vector3 TangentAt(int index, bool outgoing)
    {
        Vector3[]? tangents = outgoing ? TangentOut : TangentIn;
        if (tangents is null || index < 0 || index >= tangents.Length)
            return Vector3.Zero;
        return tangents[index];
    }

    public void EnsureTangents()
    {
        if (HasTangents)
            return;
        TangentIn = JointTrack.AutoTangents(Translations);
        TangentOut = JointTrack.AutoTangents(Translations);
    }

    public void SetTangent(int index, bool outgoing, Vector3 value)
    {
        EnsureTangents();
        Vector3[] target = outgoing ? TangentOut! : TangentIn!;
        if (index < 0 || index >= target.Length)
            return;
        target[index] = value;
    }

    public AnimationTrackAsset Clone() => new()
    {
        Joint = Joint,
        JointName = JointName,
        Translations = [.. Translations],
        Rotations = [.. Rotations],
        Scales = [.. Scales],
        Interpolation = [.. Interpolation],
        TangentIn = TangentIn is null ? null : [.. TangentIn],
        TangentOut = TangentOut is null ? null : [.. TangentOut],
    };

    public JointTrack ToJointTrack()
    {
        Quaternion[] rotations = new Quaternion[Rotations.Length];
        for (int index = 0; index < Rotations.Length; index++)
            rotations[index] = Rotations[index].LengthSquared > 1e-6f ? Rotations[index].Normalized : Quaternion.Identity;
        return new JointTrack(Translations, rotations, Scales, Interpolation.Length == 0 ? null : Interpolation,
            HasTangents ? TangentIn : null, HasTangents ? TangentOut : null);
    }

    public static AnimationTrackAsset FromTrack(int joint, string jointName, JointTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return new AnimationTrackAsset
        {
            Joint = joint,
            JointName = jointName ?? string.Empty,
            Translations = [.. track.Translations],
            Rotations = [.. track.Rotations],
            Scales = [.. track.Scales],
            Interpolation = [.. track.Interpolation],
            TangentIn = track.TangentIn is null ? null : [.. track.TangentIn],
            TangentOut = track.TangentOut is null ? null : [.. track.TangentOut],
        };
    }
}

public sealed class AnimationCurveAsset
{
    public string Name { get; set; } = string.Empty;

    public float[] Times { get; set; } = [];

    public float[] Values { get; set; } = [];

    public AnimationCurveAsset Clone() => new()
    {
        Name = Name,
        Times = [.. Times],
        Values = [.. Values],
    };
}

public sealed class AnimationClipAsset
{
    public int Version { get; set; } = 1;

    public string Name { get; set; } = string.Empty;

    public float FrameRate { get; set; } = 30f;

    public bool Loop { get; set; } = true;

    public float[] Times { get; set; } = [];

    public AnimationTrackAsset[] Tracks { get; set; } = [];

    public AnimationEvent[] Events { get; set; } = [];

    public AnimationCurveAsset[] Curves { get; set; } = [];

    [JsonIgnore]
    public float Duration => Times.Length == 0 ? 0f : Times[^1];

    [JsonIgnore]
    public int KeyCount => Times.Length;

    public AnimationClipAsset Clone() => new()
    {
        Version = Version,
        Name = Name,
        FrameRate = FrameRate,
        Loop = Loop,
        Times = [.. Times],
        Tracks = [.. Tracks.Select(track => track.Clone())],
        Events = [.. Events],
        Curves = [.. Curves.Select(curve => curve.Clone())],
    };

    public AnimationTrackAsset? TrackFor(int joint)
    {
        foreach (AnimationTrackAsset track in Tracks)
        {
            if (track.Joint == joint)
                return track;
        }
        return null;
    }

    public int FindTrackIndex(int joint)
    {
        for (int index = 0; index < Tracks.Length; index++)
        {
            if (Tracks[index].Joint == joint)
                return index;
        }
        return -1;
    }

    public void Validate()
    {
        if (Version <= 0)
            throw new InvalidDataException("Animation clip version must be positive.");
        if (!float.IsFinite(FrameRate) || FrameRate <= 0f)
            throw new InvalidDataException("Animation clip frame rate must be positive.");
        for (int index = 0; index < Times.Length; index++)
        {
            if (!float.IsFinite(Times[index]))
                throw new InvalidDataException("Animation clip key times must be finite.");
            if (index > 0 && !(Times[index] > Times[index - 1]))
                throw new InvalidDataException("Animation clip key times must increase strictly.");
        }
        HashSet<int> joints = [];
        foreach (AnimationTrackAsset track in Tracks)
        {
            if (track.Joint < 0)
                throw new InvalidDataException("Animation tracks need a non-negative joint index.");
            if (!joints.Add(track.Joint))
                throw new InvalidDataException($"Animation clip has duplicate tracks for joint {track.Joint}.");
            if (track.Translations.Length != Times.Length || track.Rotations.Length != Times.Length || track.Scales.Length != Times.Length)
                throw new InvalidDataException("Animation tracks must have one key per clip timepoint.");
            if (track.Interpolation.Length != 0 && track.Interpolation.Length != Times.Length)
                throw new InvalidDataException("Animation track interpolation must be empty or match the key count.");
            if (track.TangentIn is not null && track.TangentIn.Length != Times.Length)
                throw new InvalidDataException("Animation track in-tangents must match the key count.");
            if (track.TangentOut is not null && track.TangentOut.Length != Times.Length)
                throw new InvalidDataException("Animation track out-tangents must match the key count.");
            for (int index = 0; index < track.Translations.Length; index++)
            {
                if (!IsFinite(track.Translations[index]) || !IsFinite(track.Scales[index]))
                    throw new InvalidDataException("Animation track keys must be finite.");
                if (!IsFinite(track.Rotations[index]))
                    throw new InvalidDataException("Animation track rotations must be finite.");
            }
            foreach (byte value in track.Interpolation)
            {
                if (value > (byte)KeyInterpolation.Cubic)
                    throw new InvalidDataException("Animation track interpolation is unknown.");
            }
        }
        foreach (AnimationEvent animationEvent in Events)
        {
            if (!float.IsFinite(animationEvent.Time) || !float.IsFinite(animationEvent.Value))
                throw new InvalidDataException("Animation events must be finite.");
        }
        HashSet<string> curveNames = new(StringComparer.Ordinal);
        foreach (AnimationCurveAsset curve in Curves)
        {
            if (string.IsNullOrWhiteSpace(curve.Name))
                throw new InvalidDataException("Animation curves need a name.");
            if (!curveNames.Add(curve.Name))
                throw new InvalidDataException($"Animation clip has duplicate curve '{curve.Name}'.");
            if (curve.Times.Length == 0 || curve.Times.Length != curve.Values.Length)
                throw new InvalidDataException($"Animation curve '{curve.Name}' needs one value per timepoint.");
            for (int index = 0; index < curve.Times.Length; index++)
            {
                if (!float.IsFinite(curve.Times[index]) || !float.IsFinite(curve.Values[index]))
                    throw new InvalidDataException($"Animation curve '{curve.Name}' keys must be finite.");
                if (index > 0 && !(curve.Times[index] > curve.Times[index - 1]))
                    throw new InvalidDataException($"Animation curve '{curve.Name}' times must increase strictly.");
            }
        }
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);

    public AnimationClip ToClip(Skeleton? skeleton = null)
    {
        Validate();
        int jointCount = JointCount(skeleton);
        JointTrack?[] tracks = new JointTrack?[jointCount];
        foreach (AnimationTrackAsset track in Tracks)
        {
            int joint = ResolveJoint(track, skeleton);
            if (joint < 0 || joint >= jointCount)
                throw new InvalidDataException($"Animation track joint {joint} is outside the skeleton.");
            tracks[joint] = track.ToJointTrack();
        }
        return new AnimationClip(Name, [.. Times], tracks, FrameRate)
        {
            Loops = Loop,
            Events = [.. Events],
            Curves = [.. Curves.Select(curve => new AnimationCurveTrack(curve.Name, [.. curve.Times], [.. curve.Values]))],
        };
    }

    private int JointCount(Skeleton? skeleton)
    {
        if (skeleton is not null)
            return skeleton.JointCount;
        int highest = -1;
        foreach (AnimationTrackAsset track in Tracks)
            highest = Math.Max(highest, track.Joint);
        return highest + 1;
    }

    private static int ResolveJoint(AnimationTrackAsset track, Skeleton? skeleton)
    {
        if (skeleton is null || string.IsNullOrEmpty(track.JointName))
            return track.Joint;
        int index = skeleton.IndexOf(track.JointName);
        return index >= 0 ? index : track.Joint;
    }

    public static AnimationClipAsset FromClip(AnimationClip clip, Skeleton? skeleton = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        List<AnimationTrackAsset> tracks = [];
        for (int joint = 0; joint < clip.Tracks.Length; joint++)
        {
            if (clip.Tracks[joint] is not { } track)
                continue;
            string name = skeleton is not null && joint < skeleton.JointCount ? skeleton.JointNames[joint] : string.Empty;
            tracks.Add(AnimationTrackAsset.FromTrack(joint, name, track));
        }
        return new AnimationClipAsset
        {
            Version = 1,
            Name = clip.Name,
            FrameRate = clip.FrameRate,
            Loop = clip.Loops,
            Times = [.. clip.Times],
            Tracks = [.. tracks],
            Events = [.. clip.Events],
            Curves = [.. clip.Curves.Select(curve => new AnimationCurveAsset
            {
                Name = curve.Name,
                Times = [.. curve.Times],
                Values = [.. curve.Values],
            })],
        };
    }

    public AnimationTrackAsset EnsureTrack(int joint, string jointName = "")
    {
        if (TrackFor(joint) is { } existing)
            return existing;
        AnimationTrackAsset track = new()
        {
            Joint = joint,
            JointName = jointName,
            Translations = new Vector3[Times.Length],
            Rotations = Fill(Quaternion.Identity),
            Scales = Fill(Vector3.One),
        };
        Tracks = [.. Tracks, track];
        return track;
    }

    private Quaternion[] Fill(Quaternion value)
    {
        Quaternion[] values = new Quaternion[Times.Length];
        Array.Fill(values, value);
        return values;
    }

    private Vector3[] Fill(Vector3 value)
    {
        Vector3[] values = new Vector3[Times.Length];
        Array.Fill(values, value);
        return values;
    }

    public bool RemoveTrack(int joint)
    {
        int index = FindTrackIndex(joint);
        if (index < 0)
            return false;
        List<AnimationTrackAsset> tracks = [.. Tracks];
        tracks.RemoveAt(index);
        Tracks = [.. tracks];
        return true;
    }

    public int InsertTime(float time)
    {
        if (!float.IsFinite(time) || time < 0f)
            throw new ArgumentOutOfRangeException(nameof(time));
        int index = 0;
        while (index < Times.Length && Times[index] < time)
            index++;
        if (index < Times.Length && MathF.Abs(Times[index] - time) < 1e-6f)
            return index;
        float[] times = new float[Times.Length + 1];
        Array.Copy(Times, 0, times, 0, index);
        times[index] = time;
        Array.Copy(Times, index, times, index + 1, Times.Length - index);
        Times = times;
        foreach (AnimationTrackAsset track in Tracks)
        {
            int source = Math.Clamp(index - 1, 0, Math.Max(track.KeyCount - 1, 0));
            bool hasTangents = track.HasTangents;
            int tangentSource = Math.Clamp(index, 0, Math.Max(track.KeyCount - 1, 0));
            Vector3 tangentIn = hasTangents ? track.TangentIn![tangentSource] : Vector3.Zero;
            Vector3 tangentOut = hasTangents ? track.TangentOut![tangentSource] : Vector3.Zero;
            track.Translations = Insert(track.Translations, index, track.KeyCount == 0 ? Vector3.Zero : track.Translations[source]);
            track.Rotations = Insert(track.Rotations, index, track.KeyCount == 0 ? Quaternion.Identity : track.Rotations[source]);
            track.Scales = Insert(track.Scales, index, track.KeyCount == 0 ? Vector3.One : track.Scales[source]);
            if (track.Interpolation.Length != 0)
                track.Interpolation = Insert(track.Interpolation, index, track.Interpolation[source]);
            if (hasTangents)
            {
                track.TangentIn = Insert(track.TangentIn!, index, tangentIn);
                track.TangentOut = Insert(track.TangentOut!, index, tangentOut);
            }
        }
        return index;
    }

    private static T[] Insert<T>(T[] values, int index, T value)
    {
        T[] result = new T[values.Length + 1];
        Array.Copy(values, 0, result, 0, index);
        result[index] = value;
        Array.Copy(values, index, result, index + 1, values.Length - index);
        return result;
    }

    public bool RemoveTime(int index)
    {
        if (index < 0 || index >= Times.Length || Times.Length <= 1)
            return false;
        List<float> times = [.. Times];
        times.RemoveAt(index);
        Times = [.. times];
        foreach (AnimationTrackAsset track in Tracks)
        {
            bool hasTangents = track.HasTangents;
            track.Translations = Remove(track.Translations, index);
            track.Rotations = Remove(track.Rotations, index);
            track.Scales = Remove(track.Scales, index);
            if (track.Interpolation.Length != 0)
                track.Interpolation = Remove(track.Interpolation, index);
            if (hasTangents && track.TangentIn is not null && track.TangentOut is not null)
            {
                track.TangentIn = Remove(track.TangentIn, index);
                track.TangentOut = Remove(track.TangentOut, index);
            }
        }
        return true;
    }

    public int RemoveRedundantKeys(float tolerance = 0.001f)
    {
        if (Times.Length <= 2)
            return 0;
        foreach (AnimationTrackAsset track in Tracks)
        {
            if (!track.HasTangents)
                continue;
            track.TangentIn = null;
            track.TangentOut = null;
        }
        int removed = 0;
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int index = 1; index < Times.Length - 1; index++)
            {
                if (!IsRedundant(index, tolerance))
                    continue;
                RemoveTime(index);
                removed++;
                changed = true;
                break;
            }
        }
        return removed;
    }

    private bool IsRedundant(int index, float tolerance)
    {
        float time = Times[index];
        float previousTime = Times[index - 1];
        float nextTime = Times[index + 1];
        float span = nextTime - previousTime;
        if (span <= 1e-6f)
            return false;
        float alpha = (time - previousTime) / span;
        foreach (AnimationTrackAsset track in Tracks)
        {
            if (track.KeyCount != Times.Length)
                return false;
            if (track.InterpolationAt(index - 1) != KeyInterpolation.Linear
                || track.InterpolationAt(index) != KeyInterpolation.Linear)
                return false;
            Vector3 translation = Vector3.Lerp(track.Translations[index - 1], track.Translations[index + 1], alpha);
            Vector3 scale = Vector3.Lerp(track.Scales[index - 1], track.Scales[index + 1], alpha);
            Quaternion rotation = Quaternion.Slerp(track.Rotations[index - 1], track.Rotations[index + 1], alpha);
            if (Vector3.Distance(translation, track.Translations[index]) > tolerance
                || Vector3.Distance(scale, track.Scales[index]) > tolerance)
                return false;
            float dot = MathF.Abs(Quaternion.Dot(rotation.Normalized, track.Rotations[index].Normalized));
            if (1f - Math.Clamp(dot, 0f, 1f) > tolerance)
                return false;
        }
        return true;
    }

    private static T[] Remove<T>(T[] values, int index)
    {
        if (index < 0 || index >= values.Length)
            return values;
        T[] result = new T[values.Length - 1];
        Array.Copy(values, 0, result, 0, index);
        Array.Copy(values, index + 1, result, index, values.Length - index - 1);
        return result;
    }

    public bool MoveTime(int index, float time)
    {
        if (index < 0 || index >= Times.Length || !float.IsFinite(time))
            return false;
        float minimum = index > 0 ? Times[index - 1] + 1e-4f : 0f;
        float maximum = index < Times.Length - 1 ? Times[index + 1] - 1e-4f : float.MaxValue;
        float clamped = Math.Clamp(time, minimum, maximum);
        if (MathF.Abs(clamped - Times[index]) < 1e-6f)
            return false;
        Times[index] = clamped;
        return true;
    }

    public bool SetKey(int joint, int timeIndex, Vector3 translation, Quaternion rotation, Vector3 scale)
    {
        AnimationTrackAsset? track = TrackFor(joint);
        if (track is null || timeIndex < 0 || timeIndex >= Times.Length)
            return false;
        if (MathF.Abs(track.Translations[timeIndex].X - translation.X) < 1e-6f
            && MathF.Abs(track.Translations[timeIndex].Y - translation.Y) < 1e-6f
            && MathF.Abs(track.Translations[timeIndex].Z - translation.Z) < 1e-6f
            && MathF.Abs(track.Rotations[timeIndex].X - rotation.X) < 1e-6f
            && MathF.Abs(track.Rotations[timeIndex].Y - rotation.Y) < 1e-6f
            && MathF.Abs(track.Rotations[timeIndex].Z - rotation.Z) < 1e-6f
            && MathF.Abs(track.Rotations[timeIndex].W - rotation.W) < 1e-6f
            && MathF.Abs(track.Scales[timeIndex].X - scale.X) < 1e-6f
            && MathF.Abs(track.Scales[timeIndex].Y - scale.Y) < 1e-6f
            && MathF.Abs(track.Scales[timeIndex].Z - scale.Z) < 1e-6f)
            return false;
        track.Translations[timeIndex] = translation;
        track.Rotations[timeIndex] = rotation;
        track.Scales[timeIndex] = scale;
        return true;
    }

    public bool SetInterpolation(int joint, int timeIndex, KeyInterpolation mode)
    {
        AnimationTrackAsset? track = TrackFor(joint);
        if (track is null || timeIndex < 0 || timeIndex >= Times.Length)
            return false;
        if (track.Interpolation.Length == 0)
        {
            byte[] values = new byte[Times.Length];
            track.Interpolation = values;
        }
        if (track.Interpolation[timeIndex] == (byte)mode)
            return false;
        track.Interpolation[timeIndex] = (byte)mode;
        return true;
    }

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        IncludeFields = true,
        IgnoreReadOnlyProperties = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new RoundedFloatConverter() },
    };
}

internal sealed class RoundedFloatConverter : JsonConverter<float>
{
    public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetSingle();

    public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options)
    {
        if (!float.IsFinite(value))
        {
            writer.WriteNumberValue(value);
            return;
        }
        writer.WriteNumberValue(MathF.Round(value, 5));
    }
}
