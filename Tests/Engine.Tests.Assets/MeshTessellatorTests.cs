using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class MeshTessellatorTests
{
    private static (Vertex[] Vertices, uint[] Indices) Quad()
    {
        Vertex[] vertices =
        [
            new() { Position = new Vector3(0f, 0f, 0f), Normal = Vector3.Up, UV = new Vector2(0f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.Up, UV = new Vector2(1f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 1f), Normal = Vector3.Up, UV = new Vector2(1f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(0f, 0f, 1f), Normal = Vector3.Up, UV = new Vector2(0f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
        ];
        return (vertices, [1u, 2u, 0u, 0u, 2u, 3u]);
    }

    [Theory]
    [InlineData(1f, 1)]
    [InlineData(2f, 1)]
    [InlineData(3f, 2)]
    [InlineData(4f, 2)]
    [InlineData(6f, 3)]
    [InlineData(20f, 4)]
    public void SubdivisionsScaleWithTheDicingRate(float dicingRate, int expected) =>
        Assert.Equal(expected, MeshTessellator.SubdivisionsFor(dicingRate));

    [Fact]
    public void SubdivideMultipliesTrianglesAndKeepsIndicesValid()
    {
        (Vertex[] vertices, uint[] indices) = Quad();
        (Vertex[] dense, uint[] denseIndices, _) = MeshTessellator.Subdivide(vertices, indices, null, 3);

        Assert.Equal(2 * 9, denseIndices.Length / 3);
        Assert.Equal(0, denseIndices.Length % 3);
        foreach (uint index in denseIndices)
            Assert.InRange(index, 0u, (uint)dense.Length - 1);
        Assert.True(dense.Length >= denseIndices.Length / 3 + 2);
    }

    [Fact]
    public void SubdivideCoversTheSourceSurface()
    {
        (Vertex[] vertices, uint[] indices) = Quad();
        (Vertex[] dense, uint[] denseIndices, _) = MeshTessellator.Subdivide(vertices, indices, null, 2);

        float area = 0f;
        for (int triangle = 0; triangle < denseIndices.Length / 3; triangle++)
        {
            Vector3 a = dense[denseIndices[triangle * 3]].Position;
            Vector3 b = dense[denseIndices[triangle * 3 + 1]].Position;
            Vector3 c = dense[denseIndices[triangle * 3 + 2]].Position;
            area += Vector3.Cross(b - a, c - a).Length * 0.5f;
        }
        Assert.Equal(1f, area, 2);
    }

    [Fact]
    public void SubdivideCarriesSkinWeights()
    {
        (Vertex[] vertices, uint[] indices) = Quad();
        SkinWeights skin = SkinWeights.BindSingle(vertices.Length, 4);
        (Vertex[] dense, uint[] denseIndices, SkinWeights? denseSkin) = MeshTessellator.Subdivide(vertices, indices, skin, 2);

        Assert.NotNull(denseSkin);
        Assert.Equal(dense.Length, denseSkin!.VertexCount);
        for (int index = 0; index < denseSkin.VertexCount; index++)
        {
            float total = 0f;
            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
                total += denseSkin.Weights[index * SkinWeights.InfluencesPerVertex + influence];
            Assert.Equal(1f, total, 3);
            Assert.Equal(4, denseSkin.JointIndices[index * SkinWeights.InfluencesPerVertex]);
        }
    }

    [Fact]
    public void SubdivideSkipsTrivialSubdivision()
    {
        (Vertex[] vertices, uint[] indices) = Quad();
        (Vertex[] dense, uint[] denseIndices, SkinWeights? skin) = MeshTessellator.Subdivide(vertices, indices, null, 1);

        Assert.Same(vertices, dense);
        Assert.Same(indices, denseIndices);
        Assert.Null(skin);
    }

    [Fact]
    public void ClusterOptionsCarryTessellationIntoTheSettingsKey()
    {
        MeshClusterOptions plain = new();
        MeshClusterOptions diced = plain with { Tessellation = true, DicingRate = 4f, DisplacementScale = 2f, MaxDisplacement = 0.5f };

        Assert.Equal(1, plain.DicingSubdivisions);
        Assert.Equal(2, diced.DicingSubdivisions);
        Assert.NotEqual(plain.SettingsKey, diced.SettingsKey);
        diced.Validate();

        VirtualizedGeometrySettings settings = VirtualizedGeometrySettings.ForPreset(VirtualizedGeometryPreset.High) with
        {
            Tessellation = true,
            DicingRate = 3f,
            DisplacementScale = 1.5f,
            MaxDisplacement = 0.25f,
        };
        MeshClusterOptions fromSettings = MeshClusterOptions.FromSettings(settings);
        Assert.True(fromSettings.Tessellation);
        Assert.Equal(3f, fromSettings.DicingRate);
        Assert.Equal(1.5f, fromSettings.DisplacementScale);
        Assert.Equal(0.25f, fromSettings.MaxDisplacement);
    }

    [Fact]
    public void DicedClusterHierarchyStillCoversEveryTriangle()
    {
        (Vertex[] vertices, uint[] indices) = Quad();
        MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices,
            new MeshClusterOptions(TrianglesPerCluster: 8, Tessellation: true, DicingRate: 4f)).Clusters;

        Assert.False(dag.IsEmpty);
        Assert.True(dag.SourceTriangleCount > indices.Length / 3, "tessellation must add geometry before clustering");
        Assert.Equal(2 * 4, dag.SourceTriangleCount);
    }
}
