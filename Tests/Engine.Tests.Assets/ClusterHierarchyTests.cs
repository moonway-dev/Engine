using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class ClusterHierarchyTests
{
    private static (Vertex[] Vertices, uint[] Indices) Sphere(int segments, int rings)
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
                vertices.Add(new Vertex
                {
                    Position = position,
                    Normal = position,
                    UV = new Vector2(u, v),
                    Tangent = new Vector4(1f, 0f, 0f, 1f),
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

    private static Camera CameraAt(float distance)
    {
        Camera camera = new() { Position = new Vector3(0f, 0f, distance), AspectRatio = 16f / 9f };
        camera.LookAt(Vector3.Zero);
        return camera;
    }

    private static long LevelTriangles(MeshClusterData dag, int level)
    {
        long total = 0;
        for (int index = 0; index < dag.ClusterCount; index++)
        {
            int depth = 0;
            int cursor = index;
            while (depth < dag.Levels + 2)
            {
                ClusterGroup group = dag.Groups[(int)dag.Clusters[cursor].GroupIndex];
                if (group.ParentCluster < 0)
                    break;
                cursor = group.ParentCluster;
                depth++;
            }
            if (depth == dag.Levels - 1 - level)
                total += dag.Clusters[index].IndexCount / 3;
        }
        return total;
    }

    [Fact]
    public void HierarchyHalvesTrianglesPerLevelAndReachesASingleRootCluster()
    {
        (Vertex[] vertices, uint[] indices) = Sphere(64, 32);
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions()).Clusters;

        Assert.Equal(4096, dag.SourceTriangleCount);
        Assert.True(dag.Levels >= 5, $"expected a deep hierarchy, got {dag.Levels} levels");
        Assert.InRange(dag.Groups[dag.RootGroupIndex].ClusterCount, 1u, 4u);

        long finest = LevelTriangles(dag, 0);
        Assert.Equal(dag.SourceTriangleCount, finest);
        long coarsest = LevelTriangles(dag, dag.Levels - 1);
        Assert.True(coarsest * 8 < finest, $"the coarsest level ({coarsest}) must be far cheaper than the finest ({finest})");
        Assert.True(dag.MaximumError > 0f, "the hierarchy must carry a non-zero error");
        Assert.True(dag.MaximumError < 0.35f,
            $"the error must be a surface deviation, got {dag.MaximumError:F3} on a unit sphere");
    }

    [Fact]
    public void ForcedClusterLevelsSelectDifferentGeometry()
    {
        (Vertex[] vertices, uint[] indices) = Sphere(64, 32);
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions()).Clusters;
        Camera camera = CameraAt(3f);
        List<uint> selected = [];
        HashSet<long> counts = [];

        for (int level = 0; level <= dag.Levels; level++)
        {
            ClusterSelection.Result result = ClusterSelection.Select(dag, camera, new Size2D(1280, 720),
                Matrix4x4.Identity, 1.5f, selected, forcedLevel: level);
            Assert.Equal(Math.Min(level, dag.Levels - 1), result.ClusterLevel);
            counts.Add(result.SelectedTriangles);
        }

        Assert.True(counts.Count >= 4, $"the forced cut must change the drawn geometry, got {counts.Count} distinct counts");
        ClusterSelection.Result root = ClusterSelection.Select(dag, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected, forcedLevel: 0);
        ClusterSelection.Result leaves = ClusterSelection.Select(dag, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected, forcedLevel: dag.Levels);
        Assert.True(root.SelectedTriangles * 4 < leaves.SelectedTriangles,
            $"the root cut ({root.SelectedTriangles}) must be much cheaper than the leaves ({leaves.SelectedTriangles})");
    }

    [Fact]
    public void DistantViewsCoarsenWithoutLosingCoverage()
    {
        (Vertex[] vertices, uint[] indices) = Sphere(64, 32);
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions()).Clusters;
        List<uint> selected = [];

        ClusterSelection.Result near = ClusterSelection.Select(dag, CameraAt(3f), new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected);
        ClusterSelection.Result far = ClusterSelection.Select(dag, CameraAt(400f), new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected);

        Assert.True(far.SelectedTriangles < near.SelectedTriangles,
            $"a distant view ({far.SelectedTriangles}) must draw less than a near one ({near.SelectedTriangles})");
        Assert.True(far.VisibleClusters > 0);

        ClusterSelection.Result leaves = ClusterSelection.Select(dag, CameraAt(3f), new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected, forcedLevel: dag.Levels - 1);
        ClusterSelection.Result root = ClusterSelection.Select(dag, CameraAt(400f), new Size2D(1280, 720),
            Matrix4x4.Identity, 1.5f, selected, forcedLevel: 0);
        Assert.Equal(leaves.SelectedTriangles, near.SelectedTriangles);
        Assert.Equal(root.SelectedTriangles, far.SelectedTriangles);
    }

    [Fact]
    public void NearGeometryIgnoresTheErrorBudget()
    {
        (Vertex[] vertices, uint[] indices) = Sphere(64, 32);
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices, new MeshClusterOptions()).Clusters;
        List<uint> selected = [];

        ClusterSelection.Result clamped = ClusterSelection.Select(dag, CameraAt(3f), new Size2D(1280, 720),
            Matrix4x4.Identity, 16f, selected, forcedLevel: -1, fullDetailDistance: 500f);
        ClusterSelection.Result leaves = ClusterSelection.Select(dag, CameraAt(3f), new Size2D(1280, 720),
            Matrix4x4.Identity, 16f, selected, forcedLevel: dag.Levels - 1);

        Assert.Equal(clamped.SelectedTriangles, leaves.SelectedTriangles);
    }
}