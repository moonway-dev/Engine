using System.Text;
using Engine.Animation;
using Engine.Mathematics;

namespace Engine.Assets;

internal static class ModelCacheAnimation
{
    public static void Write(BinaryWriter writer, ModelData model)
    {
        Skeleton? skeleton = model.Skeleton;
        writer.Write(skeleton is not null);
        if (skeleton is null)
        {
            writer.Write(0);
            return;
        }
        WriteText(writer, skeleton.Name);
        writer.Write(skeleton.JointCount);
        for (int joint = 0; joint < skeleton.JointCount; joint++)
        {
            WriteText(writer, skeleton.JointNames[joint]);
            writer.Write(skeleton.ParentIndices[joint]);
            JointRestPose pose = skeleton.RestPose[joint];
            WriteVector(writer, pose.Translation);
            WriteQuaternion(writer, pose.Rotation);
            WriteVector(writer, pose.Scale);
        }
        for (int joint = 0; joint < skeleton.JointCount; joint++)
            WriteMatrix(writer, skeleton.InverseBindMatrices[joint]);

        SkinWeights? skin = model.Skin;
        writer.Write(skin is not null);
        if (skin is not null)
        {
            writer.Write(skin.VertexCount);
            for (int index = 0; index < skin.Weights.Length; index++)
            {
                writer.Write(skin.JointIndices[index]);
                writer.Write(skin.Weights[index]);
            }
        }

        writer.Write(model.Clips.Length);
        foreach (AnimationClip clip in model.Clips)
        {
            WriteText(writer, clip.Name);
            writer.Write(clip.FrameRate);
            writer.Write(clip.Loops);
            writer.Write(clip.Times.Length);
            foreach (float time in clip.Times)
                writer.Write(time);
            writer.Write(clip.Tracks.Length);
            foreach (JointTrack? track in clip.Tracks)
            {
                writer.Write(track is not null);
                if (track is null)
                    continue;
                writer.Write(track.KeyCount);
                for (int key = 0; key < track.KeyCount; key++)
                {
                    WriteVector(writer, track.Translations[key]);
                    WriteQuaternion(writer, track.Rotations[key]);
                    WriteVector(writer, track.Scales[key]);
                }
                if (track.Interpolation.Length == 0)
                {
                    writer.Write(0);
                }
                else
                {
                    writer.Write(track.Interpolation.Length);
                    writer.Write(track.Interpolation);
                }
            }
            writer.Write(clip.Events.Length);
            foreach (AnimationEvent animationEvent in clip.Events)
            {
                WriteText(writer, animationEvent.Name);
                writer.Write(animationEvent.Time);
                writer.Write(animationEvent.Value);
            }
        }
    }

    public static (Skeleton? Skeleton, SkinWeights? Skin, AnimationClip[] Clips) Read(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            reader.ReadInt32();
            return (null, null, []);
        }
        string skeletonName = ReadText(reader);
        int jointCount = reader.ReadInt32();
        if (jointCount is < 0 or > 4096)
            throw new InvalidDataException("Invalid model cache skeleton.");
        string[] names = new string[jointCount];
        int[] parents = new int[jointCount];
        JointRestPose[] rest = new JointRestPose[jointCount];
        for (int joint = 0; joint < jointCount; joint++)
        {
            names[joint] = ReadText(reader);
            parents[joint] = reader.ReadInt32();
            if (parents[joint] < -1 || parents[joint] >= joint)
                throw new InvalidDataException("Invalid model cache skeleton parent.");
            rest[joint] = new JointRestPose(ReadVector(reader), ReadQuaternion(reader), ReadVector(reader));
        }
        Matrix4x4[] inverseBind = new Matrix4x4[jointCount];
        for (int joint = 0; joint < jointCount; joint++)
            inverseBind[joint] = ReadMatrix(reader);
        Skeleton skeleton = new(skeletonName, names, parents, rest, inverseBind);

        SkinWeights? skin = null;
        if (reader.ReadBoolean())
        {
            int vertexCount = reader.ReadInt32();
            if (vertexCount is < 0 or > 8_000_000)
                throw new InvalidDataException("Invalid model cache skin weights.");
            int influences = checked(vertexCount * SkinWeights.InfluencesPerVertex);
            ushort[] indices = new ushort[influences];
            float[] weights = new float[influences];
            for (int index = 0; index < influences; index++)
            {
                indices[index] = reader.ReadUInt16();
                weights[index] = reader.ReadSingle();
                if (indices[index] >= jointCount || !float.IsFinite(weights[index]) || weights[index] < 0f)
                    throw new InvalidDataException("Invalid model cache skin influence.");
            }
            skin = new SkinWeights(indices, weights);
        }

        int clipCount = reader.ReadInt32();
        if (clipCount is < 0 or > 512)
            throw new InvalidDataException("Invalid model cache clip count.");
        AnimationClip[] clips = new AnimationClip[clipCount];
        for (int clipIndex = 0; clipIndex < clipCount; clipIndex++)
        {
            string name = ReadText(reader);
            float frameRate = reader.ReadSingle();
            bool loops = reader.ReadBoolean();
            int timeCount = reader.ReadInt32();
            if (timeCount is < 0 or > 4_000_000)
                throw new InvalidDataException("Invalid model cache clip times.");
            float[] times = new float[timeCount];
            for (int index = 0; index < timeCount; index++)
            {
                times[index] = reader.ReadSingle();
                if (!float.IsFinite(times[index]) || (index > 0 && times[index] <= times[index - 1]))
                    throw new InvalidDataException("Invalid model cache clip time.");
            }
            int trackCount = reader.ReadInt32();
            if (trackCount is < 0 or > 4096)
                throw new InvalidDataException("Invalid model cache clip tracks.");
            JointTrack?[] tracks = new JointTrack?[trackCount];
            for (int trackIndex = 0; trackIndex < trackCount; trackIndex++)
            {
                if (!reader.ReadBoolean())
                    continue;
                int keyCount = reader.ReadInt32();
                if (keyCount is <= 0 or > 4_000_000)
                    throw new InvalidDataException("Invalid model cache track keys.");
                Vector3[] translations = new Vector3[keyCount];
                Quaternion[] rotations = new Quaternion[keyCount];
                Vector3[] scales = new Vector3[keyCount];
                for (int key = 0; key < keyCount; key++)
                {
                    translations[key] = ReadVector(reader);
                    rotations[key] = ReadQuaternion(reader);
                    scales[key] = ReadVector(reader);
                }
                int interpolationCount = reader.ReadInt32();
                if (interpolationCount is < 0 || (interpolationCount != 0 && interpolationCount != keyCount))
                    throw new InvalidDataException("Invalid model cache track interpolation.");
                byte[] interpolation = reader.ReadBytes(interpolationCount);
                if (interpolation.Length != interpolationCount)
                    throw new EndOfStreamException();
                tracks[trackIndex] = new JointTrack(translations, rotations, scales, interpolationCount == 0 ? null : interpolation);
            }
            int eventCount = reader.ReadInt32();
            if (eventCount is < 0 or > 65536)
                throw new InvalidDataException("Invalid model cache clip events.");
            AnimationEvent[] events = new AnimationEvent[eventCount];
            for (int index = 0; index < events.Length; index++)
                events[index] = new AnimationEvent(ReadText(reader), reader.ReadSingle(), reader.ReadSingle());
            clips[clipIndex] = new AnimationClip(name, times, tracks, frameRate) { Loops = loops, Events = events };
        }
        return (skeleton, skin, clips);
    }

    private static void WriteText(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadText(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length is < 0 or > 65536 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid model cache text.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static Vector3 ReadVector(BinaryReader reader)
    {
        Vector3 value = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new InvalidDataException("Invalid model cache vector.");
        return value;
    }

    private static void WriteQuaternion(BinaryWriter writer, Quaternion value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
        writer.Write(value.W);
    }

    private static Quaternion ReadQuaternion(BinaryReader reader)
    {
        Quaternion value = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
            throw new InvalidDataException("Invalid model cache quaternion.");
        return value;
    }

    private static void WriteMatrix(BinaryWriter writer, in Matrix4x4 value)
    {
        writer.Write(value.M11);
        writer.Write(value.M12);
        writer.Write(value.M13);
        writer.Write(value.M14);
        writer.Write(value.M21);
        writer.Write(value.M22);
        writer.Write(value.M23);
        writer.Write(value.M24);
        writer.Write(value.M31);
        writer.Write(value.M32);
        writer.Write(value.M33);
        writer.Write(value.M34);
        writer.Write(value.M41);
        writer.Write(value.M42);
        writer.Write(value.M43);
        writer.Write(value.M44);
    }

    private static Matrix4x4 ReadMatrix(BinaryReader reader)
    {
        Matrix4x4 value = new()
        {
            M11 = reader.ReadSingle(),
            M12 = reader.ReadSingle(),
            M13 = reader.ReadSingle(),
            M14 = reader.ReadSingle(),
            M21 = reader.ReadSingle(),
            M22 = reader.ReadSingle(),
            M23 = reader.ReadSingle(),
            M24 = reader.ReadSingle(),
            M31 = reader.ReadSingle(),
            M32 = reader.ReadSingle(),
            M33 = reader.ReadSingle(),
            M34 = reader.ReadSingle(),
            M41 = reader.ReadSingle(),
            M42 = reader.ReadSingle(),
            M43 = reader.ReadSingle(),
            M44 = reader.ReadSingle(),
        };
        if (!float.IsFinite(value.M11) || !float.IsFinite(value.M22) || !float.IsFinite(value.M33) || !float.IsFinite(value.M44))
            throw new InvalidDataException("Invalid model cache matrix.");
        return value;
    }
}
