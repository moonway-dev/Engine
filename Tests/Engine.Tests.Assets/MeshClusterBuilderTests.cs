using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class MeshClusterBuilderTests
{
    private static (Vertex[] Vertices, uint[] Indices) Grid(int segments, int rings)
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        for (int ring = 0; ring <= rings; ring++)
        {
            float v = (float)ring / rings;
            float phi = v * MathF.PI;
            for (int segment = 0; segment <= segments; segment++)
            {
                float u = (float)segment / segments;
                float theta = u * MathF.Tau;
                Vector3 position = new(
                    MathF.Sin(phi) * MathF.Cos(theta),
                    MathF.Cos(phi),
                    MathF.Sin(phi) * MathF.Sin(theta));
                Vector3 normal = position;
                vertices.Add(new Vertex
                {
                    Position = position,
                    Normal = normal,
                    UV = new Vector2(u, v),
                    Tangent = new Vector4(Vector3.Cross(Vector3.Up, normal).LengthSquared > 1e-4f
                        ? Vector3.Cross(Vector3.Up, normal).Normalized
                        : Vector3.Right, 1f),
                });
            }
        }
        int stride = segments + 1;
        for (int ring = 0; ring < rings; ring++)
        for (int segment = 0; segment < segments; segment++)
        {
            uint a = (uint)(ring * stride + segment);
            uint b = a + 1;
            uint c = (uint)((ring + 1) * stride + segment);
            uint d = c + 1;
            indices.Add(a); indices.Add(c); indices.Add(b);
            indices.Add(b); indices.Add(c); indices.Add(d);
        }
        return ([.. vertices], [.. indices]);
    }

    private static SkinWeights SingleJointSkin(int vertexCount) => SkinWeights.BindSingle(vertexCount, 3);

    [Fact]
    public void Build_PacksEveryClusterWithinTheTriangleBudget()
    {
        (Vertex[] vertices, uint[] indices) = Grid(48, 24);
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions(TrianglesPerCluster: 64));

        MeshClusterData dag = result.Clusters;
        Assert.False(dag.IsEmpty);
        Assert.True(dag.ClusterCount > 8, $"expected many clusters, got {dag.ClusterCount}");
        Assert.True(dag.Levels >= 2, $"expected a hierarchy, got {dag.Levels} levels");
        uint clusterLimit = (uint)(64 * 4);
        foreach (ClusterData cluster in dag.Clusters)
        {
            Assert.InRange(cluster.IndexCount / 3, 1u, clusterLimit);
            Assert.True(cluster.VertexCount >= 3);
            Assert.Equal(0u, cluster.IndexOffset % 3);
        }
        ulong expectedIndices = 0;
        foreach (ClusterData cluster in dag.Clusters)
            expectedIndices += cluster.IndexCount;
        Assert.Equal((ulong)dag.Indices.Length, expectedIndices);
    }

    [Fact]
    public void Build_HierarchyIsCoarserAndMoreErroneousTowardsTheRoot()
    {
        (Vertex[] vertices, uint[] indices) = Grid(48, 24);
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions());
        MeshClusterData dag = result.Clusters;

        int visited = 0;
        Queue<int> queue = new();
        foreach (ClusterData root in dag.GroupClusters(dag.RootGroupIndex))
        {
            Assert.Equal(0u, root.GroupIndex);
            queue.Enqueue((int)root.GroupIndex);
        }
        HashSet<int> groups = [];
        while (queue.Count > 0)
        {
            int group = queue.Dequeue();
            if (!groups.Add(group))
                continue;
            foreach (ClusterData cluster in dag.GroupClusters(group))
            {
                visited++;
                if (!cluster.HasChildren)
                    continue;
                Assert.True(cluster.ChildGroup < dag.GroupCount);
                long childTriangles = 0;
                float childError = 0f;
                foreach (ClusterData child in dag.GroupClusters(cluster.ChildGroup))
                {
                    childTriangles += child.IndexCount;
                    childError = MathF.Max(childError, child.Error);
                    Assert.Equal((uint)cluster.ChildGroup, child.GroupIndex);
                }
                Assert.True(childTriangles >= cluster.IndexCount, "a parent cluster must not add geometry");
                Assert.True(cluster.Error >= childError, "cluster error must not decrease towards the root");
                queue.Enqueue(cluster.ChildGroup);
            }
        }
        Assert.Equal(dag.ClusterCount, visited);
    }

    [Fact]
    public void Build_RootGroupCoversTheWholeMesh()
    {
        (Vertex[] vertices, uint[] indices) = Grid(40, 20);
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions());
        MeshClusterData dag = result.Clusters;

        Assert.InRange(dag.Groups[dag.RootGroupIndex].ClusterCount, 1u, (uint)dag.ClusterCount);
        Assert.True(dag.ClusterCount > 4, $"expected a real hierarchy, got {dag.ClusterCount} clusters");
        Assert.True(dag.Levels >= 3, $"expected several levels, got {dag.Levels}");
        Assert.Equal(-1, dag.Groups[dag.RootGroupIndex].ParentCluster);
        Vector3 minimum = default;
        Vector3 maximum = default;
        bool first = true;
        foreach (Vertex vertex in vertices)
        {
            minimum = first ? vertex.Position : Vector3.Min(minimum, vertex.Position);
            maximum = first ? vertex.Position : Vector3.Max(maximum, vertex.Position);
            first = false;
        }
        Vector3 extent = maximum - minimum;
        Vector3 center = (minimum + maximum) * 0.5f;
        ClusterGroup root = dag.Groups[dag.RootGroupIndex];
        Vector3 offset = root.BoundsCenter - center;
        Assert.True(offset.Length <= extent.Length * 0.2f, $"the root group centre is off by {offset.Length:F3}");
        float reach = 0f;
        for (uint index = 0; index < root.ClusterCount; index++)
        {
            int cluster = (int)(root.FirstCluster + index);
            foreach (Vertex vertex in dag.ClusterVertices(cluster))
                reach = MathF.Max(reach, (vertex.Position - root.BoundsCenter).Length);
        }
        Assert.True(root.BoundsRadius >= reach * 0.99f,
            $"the root group radius {root.BoundsRadius:F3} must cover its geometry, which reaches {reach:F3}");
    }

    [Fact]
    public void Build_CoversSourceTrianglesAcrossTheFinestLevel()
    {
        (Vertex[] vertices, uint[] indices) = Grid(24, 12);
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions(TrianglesPerCluster: 32));
        MeshClusterData dag = result.Clusters;

        int finest = 0;
        int finestTriangles = 0;
        foreach (ClusterData cluster in dag.Clusters)
        {
            if (cluster.HasChildren)
                continue;
            finest++;
            finestTriangles += (int)cluster.IndexCount / 3;
        }
        Assert.True(finest > 0);
        Assert.Equal(dag.SourceTriangleCount, finestTriangles);
    }

    [Fact]
    public void Build_SimplifiesInternalTangentSplitsWhileKeepingFullDetail()
    {
        const int size = 16;
        List<Vertex> vertices = [];
        List<uint> indices = [];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            AddTriangle((x, y), (x + 1, y), (x + 1, y + 1), Vector3.UnitX);
            AddTriangle((x, y), (x + 1, y + 1), (x, y + 1), new Vector3(1f, 0.01f, 0f).Normalized);
        }

        MeshClusterData data = MeshClusterBuilder.Build([.. vertices], [.. indices],
            new MeshClusterOptions(TrianglesPerCluster: 32, MinimumTrianglesPerGroup: 4)).Clusters;

        long coarse = 0;
        foreach (ClusterData cluster in data.GroupClusters(data.RootGroupIndex))
            coarse += cluster.IndexCount / 3;
        Assert.True(coarse < data.SourceTriangleCount * 0.75f);

        Dictionary<(Vertex A, Vertex B, Vertex C), int> source = [];
        for (int i = 0; i < vertices.Count; i += 3)
            source.Add((vertices[i], vertices[i + 1], vertices[i + 2]), i);
        for (int i = 0; i < data.ClusterCount; i++)
        {
            if (data.Clusters[i].HasChildren)
                continue;
            ReadOnlySpan<Vertex> clusterVertices = data.ClusterVertices(i);
            ReadOnlySpan<uint> clusterIndices = data.ClusterIndices(i);
            for (int j = 0; j < clusterIndices.Length; j += 3)
                Assert.True(source.Remove((clusterVertices[(int)clusterIndices[j]],
                    clusterVertices[(int)clusterIndices[j + 1]], clusterVertices[(int)clusterIndices[j + 2]])));
        }
        Assert.Empty(source);

        void AddTriangle((int X, int Y) a, (int X, int Y) b, (int X, int Y) c, Vector3 tangent)
        {
            foreach ((int x, int y) in new[] { a, b, c })
            {
                indices.Add((uint)vertices.Count);
                vertices.Add(new Vertex
                {
                    Position = new Vector3(x, y, 0f),
                    Normal = Vector3.UnitZ,
                    UV = new Vector2((float)x / size, (float)y / size),
                    Tangent = new Vector4(tangent, 1f),
                });
            }
        }
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        (Vertex[] vertices, uint[] indices) = Grid(32, 16);
        MeshClusterOptions options = new(TrianglesPerCluster: 48);
        MeshClusterData first = MeshClusterBuilder.Build(vertices, indices, options).Clusters;
        MeshClusterData second = MeshClusterBuilder.Build(vertices, indices, options).Clusters;

        Assert.Equal(first.ClusterCount, second.ClusterCount);
        Assert.Equal(first.Indices, second.Indices);
        Assert.Equal(first.Vertices, second.Vertices);
        Assert.Equal(first.Clusters, second.Clusters);
        Assert.Equal(first.Groups, second.Groups);
    }

    [Fact]
    public void Build_CarriesSkinWeightsForEveryClusterVertex()
    {
        (Vertex[] vertices, uint[] indices) = Grid(24, 12);
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions(),
            default, SingleJointSkin(vertices.Length));
        MeshClusterData dag = result.Clusters;

        Assert.True(dag.IsSkinned);
        Assert.Equal(dag.Vertices.Length, dag.Skin!.VertexCount);
        MeshClusterData.ClusterSkinVertex[] packed = dag.PackSkin();
        Assert.Equal(dag.Vertices.Length, packed.Length);
        foreach (MeshClusterData.ClusterSkinVertex skin in packed)
        {
            Assert.Equal(3f, skin.Joints.X);
            Assert.Equal(1f, skin.Weights.X);
            Assert.Equal(0f, skin.Weights.Y);
        }
    }

    [Fact]
    public void Build_KeepsBoundaryOfAnOpenMesh()
    {
        Vertex[] vertices =
        [
            new() { Position = new Vector3(0f, 0f, 0f), Normal = Vector3.Up, UV = new Vector2(0f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.Up, UV = new Vector2(1f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 1f), Normal = Vector3.Up, UV = new Vector2(1f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(0f, 0f, 1f), Normal = Vector3.Up, UV = new Vector2(0f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
        ];
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, [0u, 2u, 1u, 0u, 3u, 2u], new MeshClusterOptions(TrianglesPerCluster: 2));

        MeshClusterData dag = result.Clusters;
        Assert.Single(dag.Clusters);
        Assert.Equal(1, dag.Levels);
        Assert.Equal(2, dag.SourceTriangleCount);
        Assert.Equal(6u, dag.Clusters[0].IndexCount);
        Assert.Equal(-1, dag.Clusters[0].ChildGroup);
    }

    [Fact]
    public void Build_SkipsMeshesBelowTheClusterThreshold()
    {
        Vertex[] vertices =
        [
            new() { Position = new Vector3(0f, 0f, 0f), Normal = Vector3.Up, UV = Vector2.Zero, Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.Up, UV = new Vector2(1f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(0f, 1f, 0f), Normal = Vector3.Up, UV = new Vector2(0f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
        ];
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, [0u, 1u, 2u], new MeshClusterOptions()).Clusters;

        Assert.False(dag.IsEmpty);
        Assert.Equal(1, dag.ClusterCount);
        Assert.Equal(1, dag.Levels);
        Assert.Equal(-1, dag.Clusters[0].ChildGroup);
    }

    [Fact]
    public void Build_BuildsProxyMeshWhenRequested()
    {
        (Vertex[] vertices, uint[] indices) = Grid(32, 16);
        int triangles = indices.Length / 3;
        MeshClusterBuildResult result = MeshClusterBuilder.Build(vertices, indices,
            new MeshClusterOptions(ProxyTrianglePercent: 25f));

        Assert.NotNull(result.Proxy);
        Assert.InRange(result.Proxy!.Indices.Length / 3, triangles / 8, triangles / 2);
        Assert.True(result.Proxy.Skin is null);
    }

    [Fact]
    public void Build_OmitsProxyForFullPercent()
    {
        (Vertex[] vertices, uint[] indices) = Grid(16, 8);
        Assert.Null(MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions()).Proxy);
    }

    [Fact]
    public void Build_RejectsWorkingSetsAboveTheMemoryBudget()
    {
        (Vertex[] vertices, uint[] indices) = Grid(64, 32);
        Assert.Throws<SimplifyMemoryBudgetException>(() =>
            MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions(MemoryBudget: 64 * 1024)));
    }

    [Fact]
    public void Build_HonoursTheTimeBudget()
    {
        (Vertex[] vertices, uint[] indices) = Grid(96, 48);
        Assert.Throws<SimplifyTimeoutException>(() =>
            MeshClusterBuilder.Build(vertices, indices,
                new MeshClusterOptions(MemoryBudget: 512L * 1024 * 1024, TimeBudget: TimeSpan.Zero)));
    }

    [Fact]
    public void Build_KeepsHardEdgeNormals()
    {
        Vertex Shared(float x, float y, float z, Vector3 normal) => new()
        {
            Position = new Vector3(x, y, z),
            Normal = normal,
            UV = new Vector2(x, z),
            Tangent = new Vector4(1f, 0f, 0f, 1f),
        };
        Vector3 up = Vector3.UnitY;
        Vector3 side = Vector3.UnitZ;
        Vertex[] vertices =
        [
            Shared(0f, 0f, 1f, up), Shared(1f, 0f, 1f, up), Shared(1f, 0f, 0f, up),
            Shared(0f, 0f, 1f, side), Shared(1f, 0f, 1f, side), Shared(0f, 1f, 1f, side),
        ];
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, [0u, 1u, 2u, 3u, 4u, 5u],
            new MeshClusterOptions(TrianglesPerCluster: 8)).Clusters;

        bool AtSharedCorner(Vector3 normal) => dag.Vertices.Any(vertex =>
            MathF.Abs(vertex.Position.X - 1f) < 1e-4f
            && MathF.Abs(vertex.Position.Z - 1f) < 1e-4f
            && Vector3.Dot(vertex.Normal, normal) > 0.9f);
        Assert.True(AtSharedCorner(Vector3.UnitY), "the flat side of the hard edge lost its normal");
        Assert.True(AtSharedCorner(Vector3.UnitZ), "the sloped side of the hard edge lost its normal");
    }

    [Fact]
    public void Build_ReturnsEmptyForDegenerateInput()
    {
        MeshClusterData dag = MeshClusterBuilder.Build([], [], new MeshClusterOptions()).Clusters;
        Assert.True(dag.IsEmpty);
        Assert.Equal(0, dag.ClusterCount);
        Assert.Equal(0, dag.MemoryBytes);
        Assert.Equal(0f, dag.MaximumError);
    }

    [Fact]
    public void Options_DeriveFromVirtualizedGeometrySettings()
    {
        VirtualizedGeometrySettings settings = VirtualizedGeometrySettings.ForPreset(VirtualizedGeometryPreset.Low);
        MeshClusterOptions options = MeshClusterOptions.FromSettings(settings);

        Assert.Equal(settings.TrianglesPerCluster, options.TrianglesPerCluster);
        Assert.Equal(settings.ClustersPerGroup, options.ClustersPerGroup);
        Assert.Equal(settings.ProxyTrianglePercent, options.ProxyTrianglePercent);
        Assert.Equal((long)settings.StreamingPoolSizeMiB * 1024 * 1024, options.MemoryBudget);
        options.Validate();
    }
}
