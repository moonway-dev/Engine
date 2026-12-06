using Engine.Animation;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public sealed record SimplifiedMesh(Vertex[] Vertices, uint[] Indices, float Error, SkinWeights? Skin = null);

public sealed class SimplifyTimeoutException : TimeoutException
{
    public SimplifyTimeoutException() : base("LOD generation exceeded its time budget.") { }
}

public sealed class SimplifyMemoryBudgetException : InvalidOperationException
{
    public long EstimatedBytes { get; }
    public long MemoryBudget { get; }

    public SimplifyMemoryBudgetException(long estimatedBytes, long memoryBudget)
        : base($"LOD generation skipped: estimated working set {estimatedBytes / (1024.0 * 1024.0):F0} MiB exceeds memory budget {memoryBudget / (1024.0 * 1024.0):F0} MiB.")
    {
        EstimatedBytes = estimatedBytes;
        MemoryBudget = memoryBudget;
    }
}

public static class MeshSimplifier
{
    private const float DefaultUvWeight = 1f;
    internal const float DefaultAttributeNormalWeight = 0.5f;

    private struct Quadric
    {
        public double XX, XY, XZ, XW, YY, YZ, YW, ZZ, ZW, WW;
        public double Weight;

        public void Add(Vector3 normal, double d)
        {
            double x = normal.X, y = normal.Y, z = normal.Z;
            XX += x * x; XY += x * y; XZ += x * z; XW += x * d;
            YY += y * y; YZ += y * z; YW += y * d;
            ZZ += z * z; ZW += z * d; WW += d * d;
            Weight += 1d;
        }

        public readonly double Evaluate(Vector3 p) => Math.Max(0,
            XX * p.X * p.X + 2 * XY * p.X * p.Y + 2 * XZ * p.X * p.Z + 2 * XW * p.X
            + YY * p.Y * p.Y + 2 * YZ * p.Y * p.Z + 2 * YW * p.Y
            + ZZ * p.Z * p.Z + 2 * ZW * p.Z + WW);
    }

    public static SimplifiedMesh Weld(Vertex[] sourceVertices, uint[] sourceIndices, SkinWeights? skin = null,
        float positionTolerance = 1e-4f, float uvTolerance = 1e-3f, float normalTolerance = -1f)
    {
        ArgumentNullException.ThrowIfNull(sourceVertices);
        ArgumentNullException.ThrowIfNull(sourceIndices);
        if (skin is not null && skin.VertexCount != sourceVertices.Length)
            throw new ArgumentException("Skin weights must cover every vertex.", nameof(skin));
        bool mergeAttributes = uvTolerance >= 0f;
        bool mergeNormals = normalTolerance > 0f;
        Dictionary<(long X, long Y, long Z, long U, long V, long NX, long NY, long NZ, long TW), int> groups = [];
        int[] remap = new int[sourceVertices.Length];
        List<int> representatives = [];
        long positionScale = Math.Max(1f, 1f / Math.Max(positionTolerance, 1e-6f)) is var scale ? (long)scale : 1L;
        long uvScale = mergeAttributes ? (long)Math.Max(1f, 1f / Math.Max(uvTolerance, 1e-6f)) : 0L;
        long normalScale = mergeNormals ? (long)Math.Max(1f, 1f / Math.Max(normalTolerance, 1e-6f)) : 0L;
        for (int index = 0; index < sourceVertices.Length; index++)
        {
            Vertex vertex = sourceVertices[index];
            (long X, long Y, long Z, long U, long V, long NX, long NY, long NZ, long TW) key = (
                (long)MathF.Round(vertex.Position.X * positionScale),
                (long)MathF.Round(vertex.Position.Y * positionScale),
                (long)MathF.Round(vertex.Position.Z * positionScale),
                mergeAttributes ? (long)MathF.Round(vertex.UV.X * uvScale) : 0L,
                mergeAttributes ? (long)MathF.Round(vertex.UV.Y * uvScale) : 0L,
                mergeNormals ? (long)MathF.Round(vertex.Normal.X * normalScale) : 0L,
                mergeNormals ? (long)MathF.Round(vertex.Normal.Y * normalScale) : 0L,
                mergeNormals ? (long)MathF.Round(vertex.Normal.Z * normalScale) : 0L,
                mergeNormals ? (vertex.Tangent.W >= 0f ? 1L : -1L) : 0L);
            if (!groups.TryGetValue(key, out int group))
            {
                group = representatives.Count;
                groups.Add(key, group);
                representatives.Add(index);
            }
            remap[index] = group;
        }
        List<Vertex> vertices = new(representatives.Count);
        List<Vector3> normals = new(representatives.Count);
        List<Vector4> tangents = new(representatives.Count);
        List<int> counts = new(representatives.Count);
        for (int index = 0; index < sourceVertices.Length; index++)
        {
            int group = remap[index];
            Vertex vertex = sourceVertices[index];
            if (group == vertices.Count)
            {
                vertices.Add(vertex);
                normals.Add(vertex.Normal);
                tangents.Add(vertex.Tangent);
                counts.Add(1);
                continue;
            }
            normals[group] += vertex.Normal;
            Vector3 tangent = new(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            Vector4 accumulated = tangents[group];
            tangents[group] = new Vector4(
                accumulated.X + tangent.X,
                accumulated.Y + tangent.Y,
                accumulated.Z + tangent.Z,
                accumulated.W + vertex.Tangent.W);
            counts[group]++;
        }
        for (int group = 0; group < vertices.Count; group++)
        {
            Vertex vertex = vertices[group];
            Vector3 normal = normals[group].LengthSquared > 1e-12f ? normals[group].Normalized : vertex.Normal;
            Vector4 tangent = tangents[group];
            Vector3 direction = new(tangent.X, tangent.Y, tangent.Z);
            vertex.Normal = normal;
            vertex.Tangent = direction.LengthSquared > 1e-12f
                ? new Vector4(direction.Normalized, tangent.W >= 0f ? 1f : -1f)
                : vertex.Tangent;
            vertices[group] = vertex;
        }
        uint[] indices = new uint[sourceIndices.Length];
        for (int index = 0; index < sourceIndices.Length; index++)
            indices[index] = (uint)remap[sourceIndices[index]];
        SkinWeights? weldedSkin = null;
        if (skin is not null)
        {
            int influences = SkinWeights.InfluencesPerVertex;
            ushort[] joints = new ushort[vertices.Count * influences];
            float[] weights = new float[joints.Length];
            for (int vertex = 0; vertex < sourceVertices.Length; vertex++)
            {
                int group = remap[vertex];
                for (int influence = 0; influence < influences; influence++)
                {
                    int source = vertex * influences + influence;
                    if (skin.Weights[source] <= 0f)
                        continue;
                    AddInfluence(joints, weights, group, skin.JointIndices[source], skin.Weights[source]);
                }
            }
            for (int group = 0; group < vertices.Count; group++)
                NormalizeInfluences(joints, weights, group);
            weldedSkin = new SkinWeights(joints, weights);
        }
        return new SimplifiedMesh([.. vertices], indices, 0f, weldedSkin);
    }

    private static void AddInfluence(ushort[] joints, float[] weights, int vertex, ushort joint, float weight)
    {
        int influences = SkinWeights.InfluencesPerVertex;
        int offset = vertex * influences;
        int slot = -1;
        for (int index = 0; index < influences; index++)
        {
            if (weights[offset + index] > 0f && joints[offset + index] == joint)
            {
                weights[offset + index] += weight;
                return;
            }
            if (weights[offset + index] <= 0f && slot < 0)
                slot = index;
        }
        if (slot < 0)
        {
            slot = 0;
            float smallest = weights[offset];
            for (int index = 1; index < influences; index++)
            {
                if (weights[offset + index] >= smallest)
                    continue;
                smallest = weights[offset + index];
                slot = index;
            }
        }
        joints[offset + slot] = joint;
        weights[offset + slot] += weight;
    }

    private static void NormalizeInfluences(ushort[] joints, float[] weights, int vertex)
    {
        int influences = SkinWeights.InfluencesPerVertex;
        int offset = vertex * influences;
        float total = 0f;
        for (int index = 0; index < influences; index++)
            total += weights[offset + index];
        if (total <= 0f)
        {
            joints[offset] = 0;
            weights[offset] = 1f;
            for (int index = 1; index < influences; index++)
                weights[offset + index] = 0f;
            return;
        }
        for (int index = 0; index < influences; index++)
            weights[offset + index] /= total;
    }

    public static SimplifiedMesh Simplify(Vertex[] sourceVertices, uint[] sourceIndices, float ratio,
        long memoryBudget = 1536L * 1024 * 1024, CancellationToken cancellationToken = default,
        TimeSpan? timeBudget = null, SkinWeights? skin = null, float uvWeight = DefaultUvWeight,
        float maximumError = float.PositiveInfinity, bool allowBoundaryTargets = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!(ratio > 0 && ratio < 1))
            throw new ArgumentOutOfRangeException(nameof(ratio));
        if (sourceIndices.Length % 3 != 0)
            throw new ArgumentException("Triangle index count must be divisible by three.", nameof(sourceIndices));
        if (skin is not null && skin.VertexCount != sourceVertices.Length)
            throw new ArgumentException("Skin weights must cover every vertex.", nameof(skin));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memoryBudget);
        ArgumentOutOfRangeException.ThrowIfNegative(uvWeight);
        if (timeBudget is { } requestedTime && requestedTime < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeBudget));
        long estimate = checked((long)sourceVertices.Length * 240 + (long)sourceIndices.Length * 24);
        if (estimate > memoryBudget)
            throw new SimplifyMemoryBudgetException(estimate, memoryBudget);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan limit = timeBudget ?? TimeSpan.FromMinutes(2);
        int target = Math.Max(4, (int)(sourceIndices.Length / 3 * ratio));
        double uvScale = AttributeScale(sourceVertices, sourceIndices, uvWeight);
        Vertex[] vertices = sourceVertices;
        uint[] indices = sourceIndices;
        ushort[]? jointIndices = skin is null ? null : skin.JointIndices.ToArray();
        float[]? jointWeights = skin is null ? null : skin.Weights.ToArray();
        float[] vertexError = new float[vertices.Length];
        if (limit <= TimeSpan.Zero)
            throw new SimplifyTimeoutException();
        for (int pass = 0; pass < 48 && indices.Length / 3 > target; pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > limit)
                throw new SimplifyTimeoutException();
            int[] offsets = new int[vertices.Length + 1];
            for (int i = 0; i < indices.Length; i++)
            {
                if ((i & 16383) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > limit)
                        throw new SimplifyTimeoutException();
                }
                uint index = indices[i];
                if (index >= vertices.Length)
                    throw new InvalidDataException("Invalid simplification index.");
                offsets[index + 1]++;
            }
            for (int i = 1; i < offsets.Length; i++)
                offsets[i] += offsets[i - 1];
            int[] cursor = (int[])offsets.Clone();
            int[] adjacency = new int[indices.Length];
            Quadric[] quadrics = new Quadric[vertices.Length];
            for (int i = 0; i < indices.Length; i += 3)
            {
                if ((i & 16383) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > limit)
                        throw new SimplifyTimeoutException();
                }
                int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
                adjacency[cursor[a]++] = i;
                adjacency[cursor[b]++] = i;
                adjacency[cursor[c]++] = i;
                Vector3 normal = Vector3.Cross(vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position);
                if (normal.LengthSquared <= 1e-30f)
                    continue;
                normal = normal.Normalized;
                double d = -Vector3.Dot(normal, vertices[a].Position);
                quadrics[a].Add(normal, d);
                quadrics[b].Add(normal, d);
                quadrics[c].Add(normal, d);
            }
            bool[] locked = new bool[vertices.Length];
            for (int a = 0; a < vertices.Length; a++)
            {
                if ((a & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (offsets[a + 1] - offsets[a] > 64)
                {
                    locked[a] = true;
                    continue;
                }
                for (int j = offsets[a]; j < offsets[a + 1] && !locked[a]; j++)
                {
                    int triangle = adjacency[j];
                    for (int k = 0; k < 3; k++)
                    {
                        int b = (int)indices[triangle + k];
                        if (b != a && EdgeFaces(a, b, offsets, adjacency, indices) != 2)
                        {
                            locked[a] = true;
                            break;
                        }
                    }
                }
            }
            int[] remap = new int[vertices.Length];
            Array.Fill(remap, -1);
            bool[] touched = new bool[vertices.Length];
            int removed = 0;
            for (int a = 0; a < vertices.Length && (indices.Length / 3 - removed) > target; a++)
            {
                if ((a & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (locked[a] || touched[a])
                    continue;
                int best = -1;
                double cost = double.PositiveInfinity;
                for (int j = offsets[a]; j < offsets[a + 1]; j++)
                {
                    int triangle = adjacency[j];
                    for (int k = 0; k < 3; k++)
                    {
                        int b = (int)indices[triangle + k];
                        if (a == b || (locked[b] && !allowBoundaryTargets) || touched[b])
                            continue;
                        double candidate = CollapseCost(quadrics, vertices, a, b, uvScale);
                        if (candidate < cost && (float.IsPositiveInfinity(maximumError)
                                || SurfaceDeviation(quadrics, vertices, a, b) <= maximumError)
                            && CanCollapse(a, b, vertices, indices, offsets, adjacency))
                        {
                            cost = candidate;
                            best = b;
                        }
                    }
                }
                if (best < 0)
                    continue;
                remap[a] = best;
                vertexError[best] = MathF.Max(vertexError[best],
                    MathF.Max(vertexError[a], SurfaceDeviation(quadrics, vertices, a, best)));
                if (jointWeights is not null && !locked[best])
                    MergeInfluences(jointIndices!, jointWeights, a, best);
                MarkRing(a, touched, indices, offsets, adjacency);
                MarkRing(best, touched, indices, offsets, adjacency);
                removed += 2;
            }
            if (removed == 0)
                break;
            List<uint> output = new(indices.Length - removed * 3);
            for (int i = 0; i < indices.Length; i += 3)
            {
                if ((i & 16383) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                uint a = Map(indices[i]), b = Map(indices[i + 1]), c = Map(indices[i + 2]);
                if (a == b || a == c || b == c)
                    continue;
                output.Add(a); output.Add(b); output.Add(c);
            }
            Array.Fill(remap, -1);
            List<Vertex> compact = [];
            List<float> compactError = [];
            List<ushort>? compactJoints = jointWeights is null ? null : [];
            List<float>? compactWeights = jointWeights is null ? null : [];
            for (int i = 0; i < output.Count; i++)
            {
                int index = (int)output[i];
                if (remap[index] < 0)
                {
                    remap[index] = compact.Count;
                    compact.Add(vertices[index]);
                    compactError.Add(vertexError[index]);
                    if (jointWeights is not null)
                    {
                        int offset = index * SkinWeights.InfluencesPerVertex;
                        for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
                        {
                            compactJoints!.Add(jointIndices![offset + influence]);
                            compactWeights!.Add(jointWeights[offset + influence]);
                        }
                    }
                }
                output[i] = (uint)remap[index];
            }
            vertices = [.. compact];
            indices = [.. output];
            vertexError = [.. compactError];
            if (jointWeights is not null)
            {
                jointIndices = [.. compactJoints!];
                jointWeights = [.. compactWeights!];
            }

            uint Map(uint index) => remap[index] < 0 ? index : (uint)remap[index];
        }
        float error = 0f;
        foreach (float deviation in vertexError)
            error = MathF.Max(error, deviation);
        SkinWeights? resultSkin = jointWeights is null ? null : new SkinWeights(jointIndices!, jointWeights);
        return new SimplifiedMesh(vertices, indices, error, resultSkin);
    }

    private static void MergeInfluences(ushort[] jointIndices, float[] weights, int source, int destination)
    {
        int sourceOffset = source * SkinWeights.InfluencesPerVertex;
        int destinationOffset = destination * SkinWeights.InfluencesPerVertex;
        Span<ushort> mergedJoints = stackalloc ushort[SkinWeights.InfluencesPerVertex * 2];
        Span<float> mergedWeights = stackalloc float[SkinWeights.InfluencesPerVertex * 2];
        for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
        {
            mergedJoints[influence] = jointIndices[sourceOffset + influence];
            mergedWeights[influence] = weights[sourceOffset + influence];
            mergedJoints[SkinWeights.InfluencesPerVertex + influence] = jointIndices[destinationOffset + influence];
            mergedWeights[SkinWeights.InfluencesPerVertex + influence] = weights[destinationOffset + influence];
        }
        for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
        {
            int best = -1;
            for (int candidate = 0; candidate < mergedWeights.Length; candidate++)
            {
                if (mergedWeights[candidate] <= 0f)
                    continue;
                if (best < 0 || mergedWeights[candidate] > mergedWeights[best])
                    best = candidate;
            }
            if (best < 0)
            {
                jointIndices[destinationOffset + slot] = 0;
                weights[destinationOffset + slot] = 0f;
                continue;
            }
            ushort joint = mergedJoints[best];
            float weight = 0f;
            for (int candidate = 0; candidate < mergedJoints.Length; candidate++)
            {
                if (mergedJoints[candidate] == joint)
                {
                    weight += mergedWeights[candidate];
                    mergedWeights[candidate] = 0f;
                }
            }
            jointIndices[destinationOffset + slot] = joint;
            weights[destinationOffset + slot] = weight;
        }
        float total = 0f;
        for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
            total += weights[destinationOffset + slot];
        if (total <= 0f)
        {
            jointIndices[destinationOffset] = 0;
            weights[destinationOffset] = 1f;
            for (int slot = 1; slot < SkinWeights.InfluencesPerVertex; slot++)
                weights[destinationOffset + slot] = 0f;
            return;
        }
        for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
            weights[destinationOffset + slot] /= total;
    }

    private static float SurfaceDeviation(Quadric[] quadrics, Vertex[] vertices, int a, int b)
    {
        double weight = Math.Max(1d, quadrics[a].Weight + quadrics[b].Weight);
        Vector3 position = vertices[b].Position;
        double squared = quadrics[a].Evaluate(position) + quadrics[b].Evaluate(position);
        return (float)Math.Sqrt(Math.Max(0d, squared) / weight);
    }

    private static double AttributeScale(Vertex[] vertices, uint[] indices, float uvWeight)
    {
        if (!(uvWeight > 0f))
            return 0d;
        double uvArea = 0d;
        double worldArea = 0d;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            Vertex a = vertices[indices[i]];
            Vertex b = vertices[indices[i + 1]];
            Vertex c = vertices[indices[i + 2]];
            Vector2 uvAb = b.UV - a.UV;
            Vector2 uvAc = c.UV - a.UV;
            uvArea += Math.Abs(uvAb.X * uvAc.Y - uvAb.Y * uvAc.X);
            worldArea += Vector3.Cross(b.Position - a.Position, c.Position - a.Position).Length;
        }
        if (!(uvArea > 1e-12) || !(worldArea > 1e-12))
            return 0d;
        return Math.Sqrt(worldArea / uvArea) * uvWeight;
    }

    private static double CollapseCost(Quadric[] quadrics, Vertex[] vertices, int a, int b, double uvScale)
    {
        Vector3 position = vertices[b].Position;
        double cost = quadrics[a].Evaluate(position) + quadrics[b].Evaluate(position);
        double weight = quadrics[a].Weight + quadrics[b].Weight;
        if (weight <= 0d)
            return cost;
        Vector2 uv = vertices[a].UV - vertices[b].UV;
        Vector3 normal = vertices[a].Normal - vertices[b].Normal;
        double attribute = uvScale * uvScale * (uv.X * uv.X + uv.Y * uv.Y);
        double normalWeight = DefaultAttributeNormalWeight;
        attribute += normalWeight * normalWeight * Vector3.Dot(normal, normal);
        return cost + weight * attribute;
    }

    private static int EdgeFaces(int a, int b, int[] offsets, int[] adjacency, uint[] indices)
    {
        int count = 0;
        for (int j = offsets[a]; j < offsets[a + 1]; j++)
        {
            int t = adjacency[j];
            if (indices[t] == b || indices[t + 1] == b || indices[t + 2] == b)
                count++;
        }
        return count;
    }

    private static bool CanCollapse(int a, int b, Vertex[] vertices, uint[] indices, int[] offsets, int[] adjacency)
    {
        if (EdgeFaces(a, b, offsets, adjacency, indices) != 2)
            return false;
        int common = 0;
        Span<int> neighbors = stackalloc int[192];
        int count = 0;
        for (int j = offsets[a]; j < offsets[a + 1]; j++)
        {
            int t = adjacency[j];
            for (int k = 0; k < 3; k++)
            {
                int n = (int)indices[t + k];
                if (n == a || n == b || neighbors[..count].Contains(n))
                    continue;
                if (count == neighbors.Length)
                    return false;
                neighbors[count++] = n;
                if (EdgeFaces(b, n, offsets, adjacency, indices) > 0)
                    common++;
            }
            int x = (int)indices[t], y = (int)indices[t + 1], z = (int)indices[t + 2];
            if (x == b || y == b || z == b)
                continue;
            Vector3 oldNormal = Vector3.Cross(vertices[y].Position - vertices[x].Position, vertices[z].Position - vertices[x].Position);
            Vector3 p = x == a ? vertices[b].Position : vertices[x].Position;
            Vector3 q = y == a ? vertices[b].Position : vertices[y].Position;
            Vector3 r = z == a ? vertices[b].Position : vertices[z].Position;
            Vector3 nextNormal = Vector3.Cross(q - p, r - p);
            if (nextNormal.LengthSquared <= 1e-30f || Vector3.Dot(oldNormal, nextNormal) <= 0
                || Vector3.Dot(oldNormal, nextNormal) * Vector3.Dot(oldNormal, nextNormal)
                    < 0.04f * oldNormal.LengthSquared * nextNormal.LengthSquared)
                return false;
        }
        if (common != 2)
            return false;
        for (int j = offsets[a]; j < offsets[a + 1]; j++)
        {
            int t = adjacency[j];
            if (indices[t] == b || indices[t + 1] == b || indices[t + 2] == b)
                continue;
            int x = (int)indices[t] == a ? (int)indices[t + 1] : (int)indices[t];
            int y = (int)indices[t + 2] == a ? (int)indices[t + 1] : (int)indices[t + 2];
            for (int k = offsets[b]; k < offsets[b + 1]; k++)
            {
                int other = adjacency[k];
                bool hasX = indices[other] == x || indices[other + 1] == x || indices[other + 2] == x;
                bool hasY = indices[other] == y || indices[other + 1] == y || indices[other + 2] == y;
                if (hasX && hasY)
                    return false;
            }
        }
        return true;
    }

    private static void MarkRing(int a, bool[] touched, uint[] indices, int[] offsets, int[] adjacency)
    {
        touched[a] = true;
        for (int j = offsets[a]; j < offsets[a + 1]; j++)
        {
            int t = adjacency[j];
            touched[indices[t]] = true;
            touched[indices[t + 1]] = true;
            touched[indices[t + 2]] = true;
        }
    }
}
