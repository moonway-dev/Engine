using Assimp;
using Engine.Animation;
using Engine.Mathematics;
using AssimpMatrix4x4 = Assimp.Matrix4x4;
using EngineVector3 = Engine.Mathematics.Vector3;
using EngineQuaternion = Engine.Mathematics.Quaternion;
using EngineMatrix4x4 = Engine.Mathematics.Matrix4x4;
using AssimpAnimation = Assimp.Animation;

namespace Engine.Assets;

public static class AssimpSkeletonImporter
{
    public static EngineMatrix4x4 ToEngineMatrix(AssimpMatrix4x4 matrix) => new()
    {
        M11 = matrix.A1,
        M12 = matrix.A2,
        M13 = matrix.A3,
        M14 = matrix.A4,
        M21 = matrix.B1,
        M22 = matrix.B2,
        M23 = matrix.B3,
        M24 = matrix.B4,
        M31 = matrix.C1,
        M32 = matrix.C2,
        M33 = matrix.C3,
        M34 = matrix.C4,
        M41 = matrix.D1,
        M42 = matrix.D2,
        M43 = matrix.D3,
        M44 = matrix.D4,
    };

    public static Skeleton? BuildSkeleton(Assimp.Scene scene, string name, CancellationToken cancellationToken) =>
        BuildSkeleton(scene, name, requireSkinBones: true, cancellationToken);

    public static Skeleton? BuildAnimationSkeleton(Assimp.Scene scene, string name, CancellationToken cancellationToken) =>
        BuildSkeleton(scene, name, requireSkinBones: false, cancellationToken);

    public static Skeleton? BuildSkeleton(Assimp.Scene scene, string name, bool requireSkinBones, CancellationToken cancellationToken)
    {
        if (scene.RootNode is null || (requireSkinBones && scene.MeshCount == 0))
            return null;
        List<string> names = [];
        List<int> parents = [];
        List<AssimpMatrix4x4> locals = [];
        Flatten(scene, names, parents, locals, cancellationToken);
        if (names.Count == 0)
            return null;

        HashSet<string> boneNames = new(StringComparer.Ordinal);
        for (int meshIndex = 0; meshIndex < scene.MeshCount; meshIndex++)
        {
            Mesh mesh = scene.Meshes[meshIndex];
            foreach (Bone bone in mesh.Bones)
            {
                if (!string.IsNullOrWhiteSpace(bone.Name))
                    boneNames.Add(bone.Name);
            }
        }
        if (boneNames.Count == 0)
        {
            if (requireSkinBones)
                return null;
            for (int index = 0; index < names.Count; index++)
                boneNames.Add(names[index]);
        }

        bool[] needed = new bool[names.Count];
        for (int index = 0; index < names.Count; index++)
        {
            if (!boneNames.Contains(names[index]))
                continue;
            for (int current = index; current >= 0; current = parents[current])
                needed[current] = true;
        }

        int[] remap = new int[names.Count];
        Array.Fill(remap, -1);
        List<string> jointNames = [];
        List<int> jointParents = [];
        List<JointRestPose> rest = [];
        for (int index = 0; index < names.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!needed[index])
                continue;
            remap[index] = jointNames.Count;
            jointNames.Add(names[index]);
            int parent = parents[index];
            jointParents.Add(parent >= 0 ? remap[parent] : -1);
            rest.Add(JointRestPose.FromMatrix(ToEngineMatrix(locals[index])));
        }
        if (jointNames.Count == 0)
            return null;

        return new Skeleton(name ?? string.Empty, [.. jointNames], [.. jointParents], [.. rest]);
    }

    public static (ushort[] Indices, float[] Weights)? BuildInfluences(Mesh mesh, Skeleton skeleton)
    {
        int vertexCount = mesh.VertexCount;
        if (vertexCount == 0)
            return null;
        float[] accumulated = new float[vertexCount * SkinWeights.InfluencesPerVertex];
        ushort[] indices = new ushort[vertexCount * SkinWeights.InfluencesPerVertex];
        int[] counts = new int[vertexCount];
        for (int boneIndex = 0; boneIndex < mesh.BoneCount; boneIndex++)
        {
            Bone bone = mesh.Bones[boneIndex];
            int joint = skeleton.IndexOf(bone.Name);
            if (joint < 0)
                continue;
            foreach (VertexWeight weight in bone.VertexWeights)
            {
                int vertex = weight.VertexID;
                if (vertex < 0 || vertex >= vertexCount || !(weight.Weight > 0f))
                    continue;
                Insert(vertex, joint, weight.Weight, indices, accumulated, counts);
            }
        }
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            int offset = vertex * SkinWeights.InfluencesPerVertex;
            float total = 0f;
            for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
                total += accumulated[offset + slot];
            if (total <= 0f)
            {
                indices[offset] = 0;
                accumulated[offset] = 1f;
                for (int slot = 1; slot < SkinWeights.InfluencesPerVertex; slot++)
                    accumulated[offset + slot] = 0f;
                continue;
            }
            float inverse = 1f / total;
            for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
                accumulated[offset + slot] *= inverse;
            Sort(vertex, indices, accumulated);
        }
        return (indices, accumulated);
    }

    public static AnimationClip[] BuildClips(Assimp.Scene scene, Skeleton skeleton, string formatId, CancellationToken cancellationToken)
    {
        if (scene.AnimationCount == 0 || skeleton.JointCount == 0)
            return [];
        List<AnimationClip> clips = [];
        for (int index = 0; index < scene.AnimationCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssimpAnimation animation = scene.Animations[index];
            if (!animation.HasNodeAnimations)
                continue;
            float ticksPerSecond = ResolveTicksPerSecond(formatId, animation);
            AnimationClip clip = BuildClip(animation, skeleton, ticksPerSecond, cancellationToken);
            if (clip.Times.Length > 0)
                clips.Add(clip);
        }
        return [.. clips];
    }

    private static float ResolveTicksPerSecond(string formatId, AssimpAnimation animation)
    {
        if (formatId is "gltf" or "glb")
            return 1000f;
        double ticks = animation.TicksPerSecond;
        if (ticks is >= 1d and <= 480d && double.IsFinite(ticks))
            return (float)ticks;
        return animation.DurationInTicks > 0d ? 1000f : 25f;
    }

    private static AnimationClip BuildClip(AssimpAnimation animation, Skeleton skeleton, float ticksPerSecond, CancellationToken cancellationToken)
    {
        List<NodeAnimationChannel> channels = [];
        SortedSet<float> times = [];
        for (int index = 0; index < animation.NodeAnimationChannelCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NodeAnimationChannel channel = animation.NodeAnimationChannels[index];
            if (skeleton.IndexOf(channel.NodeName) < 0)
                continue;
            channels.Add(channel);
            AddTimes(times, channel.PositionKeys, ticksPerSecond);
            AddTimes(times, channel.RotationKeys, ticksPerSecond);
            AddTimes(times, channel.ScalingKeys, ticksPerSecond);
        }
        float[] timepoints = [.. times];
        JointTrack?[] tracks = new JointTrack?[skeleton.JointCount];
        foreach (NodeAnimationChannel channel in channels)
        {
            int joint = skeleton.IndexOf(channel.NodeName);
            if (joint < 0 || tracks[joint] is not null)
                continue;
            JointRestPose rest = skeleton.RestPose[joint];
            EngineVector3[] translations = Sample(channel.PositionKeys, timepoints, ticksPerSecond, rest.Translation, channel.HasPositionKeys);
            EngineQuaternion[] rotations = SampleRotations(channel.RotationKeys, timepoints, ticksPerSecond, rest.Rotation, channel.HasRotationKeys);
            EngineVector3[] scales = Sample(channel.ScalingKeys, timepoints, ticksPerSecond, rest.Scale, channel.HasScalingKeys);
            tracks[joint] = new JointTrack(translations, rotations, scales);
        }
        return new AnimationClip(animation.Name ?? $"Clip{animation.NodeAnimationChannelCount}", timepoints, tracks);
    }

    private static void AddTimes(SortedSet<float> times, IReadOnlyList<VectorKey> keys, float ticksPerSecond)
    {
        foreach (VectorKey key in keys)
            times.Add((float)(key.Time / ticksPerSecond));
    }

    private static void AddTimes(SortedSet<float> times, IReadOnlyList<QuaternionKey> keys, float ticksPerSecond)
    {
        foreach (QuaternionKey key in keys)
            times.Add((float)(key.Time / ticksPerSecond));
    }

    private static EngineVector3[] Sample(
        IReadOnlyList<VectorKey> keys,
        float[] times,
        float ticksPerSecond,
        EngineVector3 fallback,
        bool hasKeys)
    {
        EngineVector3[] values = new EngineVector3[times.Length];
        if (!hasKeys || keys.Count == 0)
        {
            Array.Fill(values, fallback);
            return values;
        }
        for (int index = 0; index < times.Length; index++)
        {
            float time = times[index] * ticksPerSecond;
            FindKey(keys, time, out int key, out float alpha);
            int next = Math.Min(key + 1, keys.Count - 1);
            EngineVector3 a = new(keys[key].Value.X, keys[key].Value.Y, keys[key].Value.Z);
            EngineVector3 b = new(keys[next].Value.X, keys[next].Value.Y, keys[next].Value.Z);
            values[index] = EngineVector3.Lerp(a, b, alpha);
        }
        return values;
    }

    private static EngineQuaternion[] SampleRotations(
        IReadOnlyList<QuaternionKey> keys,
        float[] times,
        float ticksPerSecond,
        EngineQuaternion fallback,
        bool hasKeys)
    {
        EngineQuaternion[] values = new EngineQuaternion[times.Length];
        if (!hasKeys || keys.Count == 0)
        {
            Array.Fill(values, fallback);
            return values;
        }
        for (int index = 0; index < times.Length; index++)
        {
            float time = times[index] * ticksPerSecond;
            FindKey(keys, time, out int key, out float alpha);
            int next = Math.Min(key + 1, keys.Count - 1);
            EngineQuaternion a = ToEngine(keys[key].Value);
            EngineQuaternion b = ToEngine(keys[next].Value);
            if (EngineQuaternion.Dot(a, b) < 0f)
                b = -b;
            values[index] = EngineQuaternion.Slerp(a, b, alpha);
            if (index > 0 && EngineQuaternion.Dot(values[index], values[index - 1]) < 0f)
                values[index] = -values[index];
        }
        return values;
    }

    private static void FindKey<T>(IReadOnlyList<T> keys, float time, out int index, out float alpha)
    {
        index = 0;
        alpha = 0f;
        if (keys.Count == 1)
            return;
        int last = keys.Count - 1;
        if (TimeOf(keys[0]) >= time)
            return;
        if (TimeOf(keys[last]) <= time)
        {
            index = last - 1;
            alpha = 1f;
            return;
        }
        int low = 0;
        int high = last;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (TimeOf(keys[middle]) <= time)
                low = middle;
            else
                high = middle;
        }
        index = low;
        double start = TimeOf(keys[low]);
        double span = TimeOf(keys[high]) - start;
        alpha = span > 0d ? (float)Math.Clamp((time - start) / span, 0d, 1d) : 0f;
    }

    private static double TimeOf<T>(T key) => key switch
    {
        VectorKey vector => vector.Time,
        QuaternionKey quaternion => quaternion.Time,
        _ => 0f,
    };

    private static EngineQuaternion ToEngine(Assimp.Quaternion value) => new(value.X, value.Y, value.Z, value.W);

    private static void Flatten(
        Assimp.Scene scene,
        List<string> names,
        List<int> parents,
        List<AssimpMatrix4x4> locals,
        CancellationToken cancellationToken)
    {
        Node root = scene.RootNode!;
        if (!root.HasMeshes && root.Transform == AssimpMatrix4x4.Identity)
        {
            foreach (Node child in root.Children)
                Visit(child, -1);
        }
        else
        {
            Visit(root, -1);
        }

        void Visit(Node node, int parent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = names.Count;
            names.Add(string.IsNullOrWhiteSpace(node.Name) ? $"Node_{index}" : node.Name);
            parents.Add(parent);
            locals.Add(node.Transform);
            foreach (Node child in node.Children)
                Visit(child, index);
        }
    }

    private static void Insert(int vertex, int joint, float weight, ushort[] indices, float[] weights, int[] counts)
    {
        int offset = vertex * SkinWeights.InfluencesPerVertex;
        int count = Math.Min(counts[vertex], SkinWeights.InfluencesPerVertex);
        int slot = count;
        if (count == SkinWeights.InfluencesPerVertex)
        {
            int smallest = 0;
            for (int candidate = 1; candidate < SkinWeights.InfluencesPerVertex; candidate++)
            {
                if (weights[offset + candidate] < weights[offset + smallest])
                    smallest = candidate;
            }
            if (weights[offset + smallest] >= weight)
                return;
            slot = smallest;
        }
        else
        {
            counts[vertex] = count + 1;
        }
        indices[offset + slot] = (ushort)joint;
        weights[offset + slot] = weight;
    }

    private static void Sort(int vertex, ushort[] indices, float[] weights)
    {
        int offset = vertex * SkinWeights.InfluencesPerVertex;
        for (int index = 1; index < SkinWeights.InfluencesPerVertex; index++)
        {
            float weight = weights[offset + index];
            ushort joint = indices[offset + index];
            int position = index - 1;
            while (position >= 0 && weights[offset + position] < weight)
            {
                weights[offset + position + 1] = weights[offset + position];
                indices[offset + position + 1] = indices[offset + position];
                position--;
            }
            weights[offset + position + 1] = weight;
            indices[offset + position + 1] = joint;
        }
    }
}
