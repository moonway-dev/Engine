using System.Globalization;
using System.Runtime.InteropServices;
using Engine.Animation;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public sealed record MeshClusterOptions(
    int TrianglesPerCluster = 128,
    int ClustersPerGroup = 4,
    int MinimumTrianglesPerGroup = 32,
    float ProxyTrianglePercent = 100f,
    long MemoryBudget = 1024L * 1024 * 1024,
    TimeSpan? TimeBudget = null,
    float UvWeight = 1f,
    bool Tessellation = false,
    float DicingRate = 1f,
    float DisplacementScale = 1f,
    float MaxDisplacement = 1f)
{
    public const int MaximumDicedTriangles = 4 * 1024 * 1024;

    public int DicingSubdivisions => Tessellation ? MeshTessellator.SubdivisionsFor(DicingRate) : 1;

    public string SettingsKey => string.Create(CultureInfo.InvariantCulture,
        $"{TrianglesPerCluster}|{ClustersPerGroup}|{MinimumTrianglesPerGroup}|{ProxyTrianglePercent:R}|{MemoryBudget}|{TimeBudget?.Ticks ?? -1}|{UvWeight:R}|{Tessellation}|{DicingRate:R}|{DisplacementScale:R}|{MaxDisplacement:R}");

    public static MeshClusterOptions FromSettings(VirtualizedGeometrySettings settings, TimeSpan? timeBudget = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new MeshClusterOptions(
            settings.TrianglesPerCluster,
            settings.ClustersPerGroup,
            Math.Max(4, settings.TrianglesPerCluster / 4),
            settings.ProxyTrianglePercent,
            Math.Max(16L, settings.StreamingPoolSizeMiB) * 1024L * 1024L,
            timeBudget,
            Tessellation: settings.Tessellation,
            DicingRate: settings.DicingRate,
            DisplacementScale: settings.DisplacementScale,
            MaxDisplacement: settings.MaxDisplacement);
    }

    public void Validate()
    {
        if (TrianglesPerCluster < 1)
            throw new ArgumentOutOfRangeException(nameof(TrianglesPerCluster));
        if (ClustersPerGroup < 2)
            throw new ArgumentOutOfRangeException(nameof(ClustersPerGroup));
        if (MinimumTrianglesPerGroup < 1)
            throw new ArgumentOutOfRangeException(nameof(MinimumTrianglesPerGroup));
        if (!float.IsFinite(UvWeight) || UvWeight < 0f)
            throw new ArgumentOutOfRangeException(nameof(UvWeight));
        if (!float.IsFinite(DicingRate) || DicingRate <= 0f)
            throw new ArgumentOutOfRangeException(nameof(DicingRate));
        if (!float.IsFinite(DisplacementScale) || !float.IsFinite(MaxDisplacement))
            throw new ArgumentOutOfRangeException(nameof(DisplacementScale));
        if (!float.IsFinite(ProxyTrianglePercent) || ProxyTrianglePercent < 0f || ProxyTrianglePercent > 100f)
            throw new ArgumentOutOfRangeException(nameof(ProxyTrianglePercent));
        if (MemoryBudget <= 0)
            throw new ArgumentOutOfRangeException(nameof(MemoryBudget));
        if (TimeBudget is { } budget && budget < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(TimeBudget));
    }
}

public sealed record MeshClusterBuildResult(MeshClusterData Clusters, SimplifiedMesh? Proxy);

public static class MeshClusterBuilder
{
    private const float MaximumGroupErrorFraction = 0.06f;
    private const float NormalWeldScale = 1000f;

    public static MeshClusterBuildResult Build(
        Vertex[] vertices,
        uint[] indices,
        MeshClusterOptions options,
        CancellationToken cancellationToken = default,
        SkinWeights? skin = null)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (indices.Length % 3 != 0)
            throw new ArgumentException("Triangle index count must be divisible by three.", nameof(indices));
        if (vertices.Length == 0 || indices.Length == 0)
            return new MeshClusterBuildResult(MeshClusterData.Empty(), null);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (options.DicingSubdivisions > 1)
            (vertices, indices, skin) = MeshTessellator.Subdivide(vertices, indices, skin, options.DicingSubdivisions,
                cancellationToken);
        SimplifiedMesh welded = Weld(vertices, indices, skin);
        ClusterBuilder builder = new(welded, options, started, cancellationToken);
        MeshClusterData clusters = builder.Build();
        return new MeshClusterBuildResult(clusters, BuildProxy(welded, options, started, cancellationToken));
    }

    private static SimplifiedMesh Weld(Vertex[] vertices, uint[] indices, SkinWeights? skin, bool mergeInteriorAttributes = false)
    {
        if (skin is not null && skin.VertexCount != vertices.Length)
            throw new ArgumentException("Skin weights must cover every vertex.", nameof(skin));
        Dictionary<(Vector3 Position, Vector3 Normal, Vector2 UV, Vector4 Tangent, Vector4 Joints, Vector4 Weights), uint> unique = [];
        MeshClusterData.ClusterSkinVertex[] packedSkin = skin is null ? [] : MeshClusterData.PackSkin(skin);
        List<Vertex> output = [];
        List<ushort>? joints = skin is null ? null : [];
        List<float>? weights = skin is null ? null : [];
        HashSet<Vector3>? boundary = mergeInteriorAttributes ? FindBoundaryPositions(vertices, indices) : null;
        uint[] remap = new uint[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vertex vertex = vertices[i];
            MeshClusterData.ClusterSkinVertex influences = skin is null ? default : packedSkin[i];
            bool interior = boundary is not null && !boundary.Contains(vertex.Position);
            Vector3 normal = interior ? new Vector3(MathF.Round(vertex.Normal.X * NormalWeldScale) / NormalWeldScale,
                MathF.Round(vertex.Normal.Y * NormalWeldScale) / NormalWeldScale, MathF.Round(vertex.Normal.Z * NormalWeldScale) / NormalWeldScale) : vertex.Normal;
            Vector4 tangent = interior ? new Vector4(0f, 0f, 0f, vertex.Tangent.W) : vertex.Tangent;
            var key = (vertex.Position, normal, vertex.UV, tangent, influences.Joints, influences.Weights);
            ref uint index = ref CollectionsMarshal.GetValueRefOrAddDefault(unique, key, out bool exists);
            if (!exists)
            {
                index = (uint)output.Count;
                output.Add(vertex);
                if (skin is not null)
                {
                    int offset = i * SkinWeights.InfluencesPerVertex;
                    foreach (ushort joint in skin.JointIndices.Slice(offset, SkinWeights.InfluencesPerVertex))
                        joints!.Add(joint);
                    foreach (float weight in skin.Weights.Slice(offset, SkinWeights.InfluencesPerVertex))
                        weights!.Add(weight);
                }
            }
            remap[i] = index;
        }
        uint[] outputIndices = new uint[indices.Length];
        for (int i = 0; i < indices.Length; i++)
            outputIndices[i] = remap[indices[i]];
        return new SimplifiedMesh([.. output], outputIndices, 0f,
            skin is null ? null : new SkinWeights([.. joints!], [.. weights!]));
    }

    private static HashSet<Vector3> FindBoundaryPositions(Vertex[] vertices, uint[] indices)
    {
        Dictionary<Vector3, int> positions = [];
        int[] vertexPositions = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            ref int index = ref CollectionsMarshal.GetValueRefOrAddDefault(positions, vertices[i].Position, out bool exists);
            if (!exists)
                index = i;
            vertexPositions[i] = index;
        }

        Dictionary<(int A, int B), (int Count, int Winding)> edges = [];
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = vertexPositions[indices[i]];
            int b = vertexPositions[indices[i + 1]];
            int c = vertexPositions[indices[i + 2]];
            AddEdge(a, b);
            AddEdge(b, c);
            AddEdge(c, a);
        }

        HashSet<Vector3> boundary = [];
        foreach (((int a, int b), (int count, int winding)) in edges)
        {
            if (count == 2 && winding == 0)
                continue;
            boundary.Add(vertices[a].Position);
            boundary.Add(vertices[b].Position);
        }
        return boundary;

        void AddEdge(int a, int b)
        {
            if (a == b)
                return;
            var key = a < b ? (a, b) : (b, a);
            ref var edge = ref CollectionsMarshal.GetValueRefOrAddDefault(edges, key, out _);
            edge.Count++;
            edge.Winding += a < b ? 1 : -1;
        }
    }

    internal static SimplifiedMesh? BuildProxy(SimplifiedMesh source, MeshClusterOptions options, long started,
        CancellationToken cancellationToken)
    {
        float ratio = options.ProxyTrianglePercent / 100f;
        int triangles = source.Indices.Length / 3;
        if (ratio >= 1f || triangles <= options.MinimumTrianglesPerGroup || (int)(triangles * ratio) >= triangles)
            return null;
        TimeSpan? budget = options.TimeBudget is { } total
            ? total - System.Diagnostics.Stopwatch.GetElapsedTime(started)
            : null;
        if (budget is { Ticks: <= 0 })
            throw new SimplifyTimeoutException();
        return MeshSimplifier.Simplify(source.Vertices, source.Indices, ratio, options.MemoryBudget, cancellationToken,
            budget, source.Skin, options.UvWeight);
    }

    private sealed class ClusterBuilder
    {
        private readonly MeshClusterOptions _options;
        private readonly long _started;
        private readonly CancellationToken _token;
        private readonly List<Vertex> _vertices = [];
        private readonly List<uint> _indices = [];
        private readonly List<ushort>? _joints;
        private readonly List<float>? _weights;
        private readonly List<Node> _nodes = [];
        private readonly List<GroupNode> _groups = [];
        private readonly List<List<int>> _levels = [];
        private readonly Dictionary<int, int> _groupOrder = [];
        private readonly Dictionary<int, int> _clusterOrder = [];
        private int _rootGroup = -1;
        private Vector3 _boundsMin;
        private Vector3 _boundsMax;

        public ClusterBuilder(SimplifiedMesh source, MeshClusterOptions options, long started, CancellationToken token)
        {
            _options = options;
            _started = started;
            _token = token;
            Source = source;
            if (source.Skin is { VertexCount: > 0 })
            {
                _joints = [];
                _weights = [];
            }
        }

        private SimplifiedMesh Source { get; }

        public MeshClusterData Build()
        {
            BuildLeafLevel();
            BuildHierarchy();
            BuildRootGroup();
            Order();
            if (_clusterOrder.Count != _nodes.Count)
                throw new InvalidOperationException("The cluster hierarchy does not reach every cluster.");
            return new MeshClusterData
            {
                Vertices = [.. _vertices],
                Indices = [.. _indices],
                Clusters = BuildClusters(),
                Groups = BuildGroups(),
                Skin = _joints is null ? null : new SkinWeights([.. _joints], _weights!.ToArray()),
                Levels = _levels.Count,
                SourceTriangleCount = Source.Indices.Length / 3,
            };
        }

        private void BuildLeafLevel()
        {
            _boundsMin = _boundsMax = Source.Vertices[Source.Indices[0]].Position;
            foreach (uint index in Source.Indices)
            {
                Vector3 position = Source.Vertices[index].Position;
                _boundsMin = Vector3.Min(_boundsMin, position);
                _boundsMax = Vector3.Max(_boundsMax, position);
            }
            int[] seeds = OrderTriangles(Source.Vertices, Source.Indices, _token);
            List<int[]> clusters = ClusterTriangles(Source.Indices, seeds, _options.TrianglesPerCluster, _token);
            List<int> level = new(clusters.Count);
            foreach (int[] triangles in clusters)
                level.Add(AppendCluster(triangles, Source.Vertices, Source.Indices, Source.Skin, 0f));
            _levels.Add(level);
            CheckBudget();
        }

        private void BuildHierarchy()
        {
            int level = 0;
            while (_levels[level].Count > 1)
            {
                CheckBudget();
                List<int> children = _levels[level];
                List<int[]> chunks = Chunk(children);
                if (chunks.Count == 0)
                    break;
                List<int> parents = new(chunks.Count);
                foreach (int[] chunk in chunks)
                {
                    int group = CreateGroup(chunk);
                    SimplifyGroup(chunk, group, parents);
                }
                _levels.Add(parents);
                CheckBudget();
                level++;
            }
        }

        private void BuildRootGroup() => _rootGroup = CreateGroup([.. _levels[^1]]);

        private List<int[]> Chunk(List<int> clusterIds)
        {
            List<(uint Code, int Start, int Count)> bundles = [];
            for (int start = 0; start < clusterIds.Count;)
            {
                Node node = _nodes[clusterIds[start]];
                int end = start + 1;
                if (node.ChildGroup >= 0)
                {
                    while (end < clusterIds.Count && _nodes[clusterIds[end]].ChildGroup == node.ChildGroup)
                        end++;
                }
                Vector3 center = node.ChildGroup < 0 ? node.Center : _groups[node.ChildGroup].Center;
                bundles.Add((Morton.Encode(Normalize(center)), start, end - start));
                start = end;
            }
            if (bundles.Count == 1)
                return [];
            bundles.Sort(static (left, right) => left.Code != right.Code
                ? left.Code.CompareTo(right.Code)
                : left.Start.CompareTo(right.Start));
            List<int[]> chunks = [];
            List<int> chunk = [];
            int bundleCount = 0;
            for (int index = 0; index < bundles.Count; index++)
            {
                (_, int start, int count) = bundles[index];
                for (int offset = 0; offset < count; offset++)
                    chunk.Add(clusterIds[start + offset]);
                bundleCount++;
                if (bundleCount >= 2 && chunk.Count >= _options.ClustersPerGroup && index < bundles.Count - 2)
                {
                    chunks.Add([.. chunk]);
                    chunk.Clear();
                    bundleCount = 0;
                }
            }
            chunks.Add([.. chunk]);
            return chunks;
        }

        private Vector3 Normalize(Vector3 point)
        {
            Vector3 extent = _boundsMax - _boundsMin;
            return new Vector3(
                extent.X > 1e-6f ? (point.X - _boundsMin.X) / extent.X : 0.5f,
                extent.Y > 1e-6f ? (point.Y - _boundsMin.Y) / extent.Y : 0.5f,
                extent.Z > 1e-6f ? (point.Z - _boundsMin.Z) / extent.Z : 0.5f);
        }

        private int CreateGroup(int[] clusters)
        {
            Node first = _nodes[clusters[0]];
            Vector3 minimum = first.Minimum;
            Vector3 maximum = first.Maximum;
            float error = 0f;
            foreach (int cluster in clusters)
            {
                Node node = _nodes[cluster];
                minimum = Vector3.Min(minimum, node.Minimum);
                maximum = Vector3.Max(maximum, node.Maximum);
                if (node.ChildGroup >= 0)
                {
                    GroupNode child = _groups[node.ChildGroup];
                    minimum = Vector3.Min(minimum, child.Minimum);
                    maximum = Vector3.Max(maximum, child.Maximum);
                }
                error = MathF.Max(error, node.Error);
            }
            _groups.Add(new GroupNode
            {
                Clusters = clusters,
                Minimum = minimum,
                Maximum = maximum,
                Center = (minimum + maximum) * 0.5f,
                Radius = (maximum - minimum).Length * 0.5f,
                Error = error,
            });
            int index = _groups.Count - 1;
            foreach (int cluster in clusters)
                _nodes[cluster].Group = index;
            return index;
        }

        private void SimplifyGroup(int[] chunk, int group, List<int> parents)
        {
            int mergedVertices = 0;
            int mergedIndices = 0;
            float childError = 0f;
            foreach (int cluster in chunk)
            {
                Node node = _nodes[cluster];
                mergedVertices += node.VertexCount;
                mergedIndices += node.IndexCount;
                childError = MathF.Max(childError, node.Error);
            }
            int mergedTriangles = mergedIndices / 3;
            Vertex[] merged = new Vertex[mergedVertices];
            uint[] mergedIndex = new uint[mergedIndices];
            ushort[]? mergedJoints = _joints is null ? null : new ushort[mergedVertices * SkinWeights.InfluencesPerVertex];
            float[]? mergedWeights = _weights is null ? null : new float[mergedVertices * SkinWeights.InfluencesPerVertex];
            int vertexOffset = 0;
            int indexOffset = 0;
            foreach (int cluster in chunk)
            {
                Node node = _nodes[cluster];
                _vertices.CopyTo((int)node.VertexOffset, merged, vertexOffset, node.VertexCount);
                _indices.CopyTo((int)node.IndexOffset, mergedIndex, indexOffset, node.IndexCount);
                for (int index = 0; index < node.IndexCount; index++)
                    mergedIndex[indexOffset + index] += (uint)vertexOffset;
                if (mergedJoints is not null)
                {
                    int first = (int)node.VertexOffset * SkinWeights.InfluencesPerVertex;
                    int count = node.VertexCount * SkinWeights.InfluencesPerVertex;
                    _joints!.CopyTo(first, mergedJoints, vertexOffset * SkinWeights.InfluencesPerVertex, count);
                    _weights!.CopyTo(first, mergedWeights!, vertexOffset * SkinWeights.InfluencesPerVertex, count);
                }
                vertexOffset += node.VertexCount;
                indexOffset += node.IndexCount;
            }
            SkinWeights? mergedSkin = mergedJoints is null ? null : new SkinWeights(mergedJoints, mergedWeights!);
            SimplifiedMesh combined = Weld(merged, mergedIndex, mergedSkin, mergeInteriorAttributes: true);
            Vertex[] vertices = combined.Vertices;
            uint[] indices = combined.Indices;
            SkinWeights? skin = combined.Skin;
            float achievedError = 0f;
            int combinedTriangles = indices.Length / 3;
            int target = combinedTriangles / 2;
            if (target >= _options.MinimumTrianglesPerGroup && target < combinedTriangles)
            {
                float ratio = Math.Clamp((float)target / combinedTriangles, 0.05f, 0.95f);
                SimplifiedMesh simplified = MeshSimplifier.Simplify(combined.Vertices, combined.Indices, ratio,
                    _options.MemoryBudget, _token, RemainingTime(), combined.Skin, _options.UvWeight,
                    maximumError: _groups[group].Radius * MaximumGroupErrorFraction, allowBoundaryTargets: true);
                if (simplified.Indices.Length / 3 < combinedTriangles)
                {
                    vertices = simplified.Vertices;
                    indices = simplified.Indices;
                    skin = simplified.Skin;
                    achievedError = simplified.Error;
                }
            }
            float error = childError + achievedError;
            int[] triangles = OrderTriangles(vertices, indices, _token);
            for (int first = 0; first < triangles.Length; first += _options.TrianglesPerCluster)
            {
                int count = Math.Min(_options.TrianglesPerCluster, triangles.Length - first);
                int parent = AppendCluster(triangles.AsSpan(first, count), vertices, indices, skin, error);
                Node parentNode = _nodes[parent];
                parentNode.Group = group;
                parentNode.ChildGroup = group;
                parents.Add(parent);
            }
            _groups[group].ParentCluster = parents[^1];
        }

        private TimeSpan? RemainingTime()
        {
            if (_options.TimeBudget is not { } budget)
                return null;
            TimeSpan available = budget - System.Diagnostics.Stopwatch.GetElapsedTime(_started);
            if (available <= TimeSpan.Zero)
                throw new SimplifyTimeoutException();
            return available;
        }

        private int[] OrderTriangles(Vertex[] vertices, uint[] indices, CancellationToken token)
        {
            int triangleCount = indices.Length / 3;
            List<(uint Code, int Triangle)> ordered = new(triangleCount);
            for (int triangle = 0; triangle < triangleCount; triangle++)
            {
                token.ThrowIfCancellationRequested();
                Vector3 a = vertices[indices[triangle * 3]].Position;
                Vector3 b = vertices[indices[triangle * 3 + 1]].Position;
                Vector3 c = vertices[indices[triangle * 3 + 2]].Position;
                ordered.Add((Morton.Encode(Normalize((a + b + c) / 3f)), triangle));
            }
            ordered.Sort(static (left, right) => left.Code != right.Code
                ? left.Code.CompareTo(right.Code)
                : left.Triangle.CompareTo(right.Triangle));
            int[] triangles = new int[ordered.Count];
            for (int i = 0; i < triangles.Length; i++)
                triangles[i] = ordered[i].Triangle;
            return triangles;
        }

        private int AppendCluster(ReadOnlySpan<int> triangleMap, Vertex[] sourceVertices, uint[] sourceIndices, SkinWeights? sourceSkin,
            float error)
        {
            Dictionary<uint, uint> remap = new(triangleMap.Length * 3);
            uint vertexOffset = (uint)_vertices.Count;
            uint indexOffset = (uint)_indices.Count;
            Vector3 minimum = sourceVertices[sourceIndices[triangleMap[0] * 3]].Position;
            Vector3 maximum = minimum;
            foreach (int triangle in triangleMap)
            {
                _token.ThrowIfCancellationRequested();
                for (int corner = 0; corner < 3; corner++)
                {
                    uint index = sourceIndices[triangle * 3 + corner];
                    uint localIndex = (uint)remap.Count;
                    if (remap.TryAdd(index, localIndex))
                    {
                        Vertex vertex = sourceVertices[index];
                        _vertices.Add(vertex);
                        if (_joints is not null && sourceSkin is not null)
                        {
                            int first = (int)index * SkinWeights.InfluencesPerVertex;
                            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
                            {
                                _joints.Add(sourceSkin.JointIndices[first + influence]);
                                _weights!.Add(sourceSkin.Weights[first + influence]);
                            }
                        }
                        minimum = Vector3.Min(minimum, vertex.Position);
                        maximum = Vector3.Max(maximum, vertex.Position);
                    }
                    else
                        localIndex = remap[index];
                    _indices.Add(localIndex);
                }
            }
            Vector3 center = (minimum + maximum) * 0.5f;
            float radius = 0f;
            for (int index = 0; index < remap.Count; index++)
                radius = MathF.Max(radius, (_vertices[(int)vertexOffset + index].Position - center).Length);
            _nodes.Add(new Node
            {
                VertexOffset = vertexOffset,
                VertexCount = remap.Count,
                IndexOffset = indexOffset,
                IndexCount = _indices.Count - (int)indexOffset,
                Minimum = minimum,
                Maximum = maximum,
                Center = center,
                Radius = radius,
                Error = error,
                Group = -1,
                ChildGroup = -1,
            });
            return _nodes.Count - 1;
        }

        private void CheckBudget()
        {
            if (_options.TimeBudget is { } budget && System.Diagnostics.Stopwatch.GetElapsedTime(_started) > budget)
                throw new SimplifyTimeoutException();
            long bytes = (long)_vertices.Count * Marshal.SizeOf<Vertex>() + (long)_indices.Count * sizeof(uint)
                + (long)_nodes.Count * ClusterData.SizeInBytes + (long)_groups.Count * ClusterGroup.SizeInBytes;
            if (_joints is not null)
                bytes += (long)_joints.Count * sizeof(ushort) + (long)_weights!.Count * sizeof(float);
            if (bytes > _options.MemoryBudget)
                throw new SimplifyMemoryBudgetException(bytes, _options.MemoryBudget);
        }

        private void Order()
        {
            Queue<int> queue = new();
            queue.Enqueue(_rootGroup);
            List<int> groups = [];
            while (queue.Count > 0)
            {
                int group = queue.Dequeue();
                if (!_groupOrder.TryAdd(group, groups.Count))
                    continue;
                groups.Add(group);
                foreach (int cluster in _groups[group].Clusters)
                {
                    int child = _nodes[cluster].ChildGroup;
                    if (child >= 0)
                        queue.Enqueue(child);
                }
            }
            int clusterIndex = 0;
            foreach (int group in groups)
            {
                foreach (int cluster in _groups[group].Clusters)
                    _clusterOrder[cluster] = clusterIndex++;
            }
        }

        private ClusterData[] BuildClusters()
        {
            ClusterData[] clusters = new ClusterData[_nodes.Count];
            foreach ((int old, int next) in _clusterOrder)
            {
                Node node = _nodes[old];
                clusters[next] = new ClusterData
                {
                    BoundsCenter = node.Center,
                    BoundsRadius = node.Radius,
                    Error = node.Error,
                    VertexOffset = node.VertexOffset,
                    VertexCount = (uint)node.VertexCount,
                    IndexOffset = node.IndexOffset,
                    IndexCount = (uint)node.IndexCount,
                    ChildGroup = node.ChildGroup >= 0 ? _groupOrder[node.ChildGroup] : -1,
                    GroupIndex = (uint)_groupOrder[node.Group],
                };
            }
            return clusters;
        }

        private ClusterGroup[] BuildGroups()
        {
            ClusterGroup[] groups = new ClusterGroup[_groups.Count];
            foreach ((int old, int next) in _groupOrder)
            {
                GroupNode node = _groups[old];
                groups[next] = new ClusterGroup
                {
                    BoundsCenter = node.Center,
                    BoundsRadius = node.Radius,
                    Error = node.Error,
                    FirstCluster = (uint)_clusterOrder[node.Clusters[0]],
                    ClusterCount = (uint)node.Clusters.Length,
                    ParentCluster = node.ParentCluster >= 0 ? _clusterOrder[node.ParentCluster] : -1,
                };
            }
            return groups;
        }

        private sealed class Node
        {
            public uint VertexOffset;
            public int VertexCount;
            public uint IndexOffset;
            public int IndexCount;
            public Vector3 Minimum;
            public Vector3 Maximum;
            public Vector3 Center;
            public float Radius;
            public float Error;
            public int Group;
            public int ChildGroup;
        }

        private sealed class GroupNode
        {
            public required int[] Clusters { get; init; }
            public required Vector3 Minimum { get; init; }
            public required Vector3 Maximum { get; init; }
            public required Vector3 Center { get; init; }
            public required float Radius { get; init; }
            public required float Error { get; init; }
            public int ParentCluster { get; set; } = -1;
        }
    }

    private static List<int[]> ClusterTriangles(uint[] indices, int[] seeds, int trianglesPerCluster, CancellationToken token)
    {
        int triangleCount = indices.Length / 3;
        int vertexCount = 0;
        foreach (uint index in indices)
            vertexCount = Math.Max(vertexCount, (int)index + 1);
        int[] starts = new int[vertexCount + 1];
        foreach (uint index in indices)
            starts[index + 1]++;
        for (int index = 0; index < vertexCount; index++)
            starts[index + 1] += starts[index];
        int[] cursor = new int[vertexCount];
        Array.Copy(starts, cursor, vertexCount);
        int[] incident = new int[indices.Length];
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            for (int corner = 0; corner < 3; corner++)
                incident[cursor[indices[triangle * 3 + corner]]++] = triangle;
        }
        bool[] claimed = new bool[triangleCount];
        Queue<int> queue = new();
        List<int> cluster = new(trianglesPerCluster);
        List<int[]> clusters = [];
        int[] queuedInCluster = new int[triangleCount];
        int seed = 0;
        while (seed < seeds.Length)
        {
            token.ThrowIfCancellationRequested();
            cluster.Clear();
            queue.Clear();
            int stamp = clusters.Count + 1;
            while (cluster.Count < trianglesPerCluster)
            {
                if (!queue.TryDequeue(out int triangle))
                {
                    while (seed < seeds.Length && claimed[seeds[seed]])
                        seed++;
                    if (seed == seeds.Length)
                        break;
                    triangle = seeds[seed++];
                }
                claimed[triangle] = true;
                cluster.Add(triangle);
                if (cluster.Count == trianglesPerCluster)
                    break;
                for (int corner = 0; corner < 3; corner++)
                {
                    uint vertex = indices[triangle * 3 + corner];
                    for (int entry = starts[vertex]; entry < starts[vertex + 1]; entry++)
                    {
                        int neighbour = incident[entry];
                        if (claimed[neighbour] || queuedInCluster[neighbour] == stamp)
                            continue;
                        queuedInCluster[neighbour] = stamp;
                        queue.Enqueue(neighbour);
                    }
                }
            }
            if (cluster.Count > 0)
                clusters.Add([.. cluster]);
        }
        return clusters;
    }
}

internal static class Morton
{
    public static uint Encode(Vector3 position) =>
        (Expand(Quantize(position.X)) << 2) | (Expand(Quantize(position.Y)) << 1) | Expand(Quantize(position.Z));

    private static uint Quantize(float value) =>
        (uint)(Math.Clamp(float.IsFinite(value) ? value : 0.5f, 0f, 1f) * 1023f);

    private static uint Expand(uint value)
    {
        uint result = 0;
        for (int bit = 0; bit < 10; bit++)
            result |= ((value >> bit) & 1u) << (bit * 3);
        return result;
    }
}
