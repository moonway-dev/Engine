using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ClusterSelectionTests
{
    [Fact]
    public void RootLeafAtLeastAsLargeAsBaseMeshUsesBaseMeshOnlyForAutomaticUndisplacedRendering()
    {
        static MeshClusterData Data(int childGroup, uint rootClusterCount) => new()
        {
            Vertices = [],
            Indices = [],
            Clusters = [new ClusterData { IndexCount = 36, ChildGroup = childGroup }],
            Groups = [new ClusterGroup { FirstCluster = 0, ClusterCount = rootClusterCount }],
        };

        MeshClusterData data = Data(-1, 1);
        Assert.True(RendererModule.CanUseBaseMeshForRootCluster(data, 36, -1, 0f));
        Assert.True(RendererModule.CanUseBaseMeshForRootCluster(data, 30, -1, 0f));
        Assert.False(RendererModule.CanUseBaseMeshForRootCluster(data, 37, -1, 0f));
        Assert.False(RendererModule.CanUseBaseMeshForRootCluster(data, 36, 0, 0f));
        Assert.False(RendererModule.CanUseBaseMeshForRootCluster(data, 36, -1, 0.01f));

        Assert.False(RendererModule.CanUseBaseMeshForRootCluster(Data(0, 1), 36, -1, 0f));
        Assert.False(RendererModule.CanUseBaseMeshForRootCluster(Data(-1, 2), 36, -1, 0f));
    }

    private static (MeshClusterData Data, Vector3 Minimum, Vector3 Maximum) Grid()
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        const int segments = 48;
        const int rings = 24;
        for (int ring = 0; ring <= rings; ring++)
        for (int segment = 0; segment <= segments; segment++)
        {
            float u = (float)segment / segments;
            float v = (float)ring / rings;
            float phi = v * MathF.PI;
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
        MeshClusterData data = MeshClusterBuilder.Build([.. vertices], [.. indices],
            new MeshClusterOptions(TrianglesPerCluster: 64)).Clusters;
        return (data, new Vector3(-1f, -1f, -1f), new Vector3(1f, 1f, 1f));
    }

    private static Camera CameraAt(Vector3 position, float distance)
    {
        Camera camera = new()
        {
            Position = position,
            AspectRatio = 1280f / 720f,
        };
        camera.LookAt(position + new Vector3(0f, 0f, -distance));
        return camera;
    }

    [Fact]
    public void Select_ReturnsGeometryForAVisibleMesh()
    {
        (MeshClusterData data, _, _) = Grid();
        Camera camera = CameraAt(new Vector3(0f, 0f, 6f), 6f);
        List<uint> selected = [];

        ClusterSelection.Result result = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, maximumPixelsPerEdge: 1.5f, selected);

        Assert.True(result.VisibleClusters > 0);
        Assert.Equal(result.VisibleClusters, selected.Count);
        Assert.Equal(data.SourceTriangleCount, result.SourceTriangles);
        Assert.InRange(result.SelectedTriangles, 1, data.SourceTriangleCount);
        foreach (uint cluster in selected)
        {
            Assert.InRange(cluster, 0u, (uint)data.ClusterCount - 1);
            Assert.False(data.Clusters[(int)cluster].HasChildren, "the cut must end at a renderable cluster");
        }
    }

    [Fact]
    public void Select_DrawsLessGeometryWhenTheBudgetGrows()
    {
        (MeshClusterData data, _, _) = Grid();
        Camera camera = CameraAt(new Vector3(0f, 0f, 12f), 12f);
        List<uint> fine = [];
        List<uint> coarse = [];

        ClusterSelection.Result fineResult = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, maximumPixelsPerEdge: 0.5f, fine);
        ClusterSelection.Result coarseResult = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, maximumPixelsPerEdge: 64f, coarse);

        Assert.True(coarseResult.SelectedTriangles < fineResult.SelectedTriangles,
            $"coarse {coarseResult.SelectedTriangles} must be cheaper than fine {fineResult.SelectedTriangles}");
        Assert.True(coarse.Count < fine.Count);
    }

    [Fact]
    public void Select_CullsClustersOutsideTheView()
    {
        (MeshClusterData data, _, _) = Grid();
        Camera camera = CameraAt(new Vector3(0f, 0f, 6f), 6f);
        List<uint> selected = [];

        ClusterSelection.Result result = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.CreateTranslation(new Vector3(0f, 400f, 0f)), maximumPixelsPerEdge: 1.5f, selected);

        Assert.Equal(0, result.VisibleClusters);
        Assert.Empty(selected);
    }

    [Fact]
    public void Select_HonoursTheForcedLevel()
    {
        (MeshClusterData data, _, _) = Grid();
        Camera camera = CameraAt(new Vector3(0f, 0f, 6f), 6f);
        List<uint> automatic = [];
        List<uint> forced = [];

        ClusterSelection.Result automaticResult = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, maximumPixelsPerEdge: 1.5f, automatic);
        ClusterSelection.Result forcedResult = ClusterSelection.Select(data, camera, new Size2D(1280, 720),
            Matrix4x4.Identity, maximumPixelsPerEdge: 1.5f, forced, forcedLevel: 0);

        Assert.Equal(0, forcedResult.ClusterLevel);
        Assert.True(forcedResult.SelectedTriangles <= automaticResult.SelectedTriangles,
            $"the forced coarse cut ({forcedResult.SelectedTriangles}) must not exceed the automatic cut ({automaticResult.SelectedTriangles})");
    }

    [Fact]
    public void Select_RefinesAllPiecesTogetherEvenWhenACoarsePieceIsOutsideTheView()
    {
        MeshClusterData data = new()
        {
            Vertices = [],
            Indices = [],
            SourceTriangleCount = 2,
            Levels = 2,
            Clusters =
            [
                new() { BoundsCenter = new Vector3(20f, 0f, 0f), BoundsRadius = 0.1f, IndexCount = 3, ChildGroup = 1 },
                new() { BoundsCenter = new Vector3(0f, 0f, -50f), BoundsRadius = 0.1f, IndexCount = 3, ChildGroup = 1 },
                new() { BoundsCenter = Vector3.Zero, BoundsRadius = 0.1f, IndexCount = 6, ChildGroup = -1, GroupIndex = 1 },
            ],
            Groups =
            [
                new() { BoundsCenter = new Vector3(10f, 0f, -25f), BoundsRadius = 28f, ClusterCount = 2, ParentCluster = -1 },
                new() { BoundsCenter = Vector3.Zero, BoundsRadius = 0.1f, FirstCluster = 2, ClusterCount = 1, ParentCluster = 1 },
            ],
        };
        Camera camera = CameraAt(new Vector3(0f, 0f, 2f), 2f);
        List<uint> selected = [];

        ClusterSelection.Result result = ClusterSelection.Select(data, camera, new Size2D(640, 480),
            Matrix4x4.Identity, 16f, selected, fullDetailDistance: 3f);

        Assert.Equal([2u], selected);
        Assert.Equal(2, result.SelectedTriangles);
    }

    [Theory]
    [InlineData(VirtualizedGeometryPreset.High)]
    [InlineData(VirtualizedGeometryPreset.Ultra)]
    public void Select_PreservesTheFinestCutInThePresetDetailRange(VirtualizedGeometryPreset preset)
    {
        (MeshClusterData data, _, _) = Grid();
        VirtualizedGeometrySettings settings = VirtualizedGeometrySettings.ForPreset(preset);
        Camera camera = CameraAt(new Vector3(0f, 0f, settings.FullDetailDistance * 0.9f), 1f);
        List<uint> selected = [];

        ClusterSelection.Result result = ClusterSelection.Select(data, camera, new Size2D(640, 480),
            Matrix4x4.Identity, settings.MaxPixelsPerEdge, selected, fullDetailDistance: settings.FullDetailDistance);

        Assert.Equal(data.SourceTriangleCount, result.SelectedTriangles);
        Assert.Equal(selected.Max(index => data.Clusters[index].IndexCount), result.MaximumIndexCount);
    }

    [Fact]
    public void Select_IgnoresEmptyGeometry()
    {
        List<uint> selected = [];
        Camera camera = CameraAt(new Vector3(0f, 0f, 6f), 6f);

        ClusterSelection.Result result = ClusterSelection.Select(MeshClusterData.Empty(), camera, new Size2D(640, 480),
            Matrix4x4.Identity, 1.5f, selected);

        Assert.Equal(0, result.VisibleClusters);
        Assert.Empty(selected);
    }

    [Fact]
    public void PixelsPerUnitMatchesTheVerticalFieldOfView()
    {
        Camera camera = CameraAt(new Vector3(0f, 0f, 6f), 6f);
        float pixelsPerUnit = ClusterSelection.PixelsPerUnit(camera, new Size2D(1280, 720));
        float expected = 720f / (2f * MathF.Tan(camera.FieldOfViewY * 0.5f));

        Assert.Equal(expected, pixelsPerUnit, 3);
    }
}
