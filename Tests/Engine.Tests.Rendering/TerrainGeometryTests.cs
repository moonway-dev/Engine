using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainGeometryTests
{
    [Fact]
    public void BuildChunkKeepsPartialOuterBoundaryAndValidTriangles()
    {
        Terrain terrain = CreateTerrain(6, 4, chunkResolution: 4);
        TerrainGeometry.BuildChunk(terrain, 1, 0, 1, out Vertex[] vertices, out uint[] indices);

        Assert.Equal(6, vertices.Length);
        Assert.Equal(12, indices.Length);
        Assert.Equal(terrain.SizeX, vertices.Max(vertex => vertex.Position.X));
        Assert.Equal(terrain.SizeZ, vertices.Max(vertex => vertex.Position.Z));
        Assert.All(indices, index => Assert.InRange(index, 0u, (uint)vertices.Length - 1));
    }

    [Fact]
    public void BuildChunkNormalsFollowHeightGradientAndMatchAtChunkSeam()
    {
        Terrain terrain = CreateTerrain(5, 3, chunkResolution: 2);
        for (int z = 0; z < terrain.Data!.Depth; z++)
            for (int x = 0; x < terrain.Data.Width; x++)
                terrain.Data.SetHeight(x, z, 2f * x + 3f * z);

        TerrainGeometry.BuildChunk(terrain, 0, 0, 0, out Vertex[] left, out _);
        TerrainGeometry.BuildChunk(terrain, 1, 0, 0, out Vertex[] right, out _);

        Vector3 expected = new Vector3(-2f, 1f, -3f).Normalized;
        Vertex leftSeam = left[2];
        Vertex rightSeam = right[0];
        Assert.Equal(expected.X, leftSeam.Normal.X, 5);
        Assert.Equal(expected.Y, leftSeam.Normal.Y, 5);
        Assert.Equal(expected.Z, leftSeam.Normal.Z, 5);
        Assert.Equal(leftSeam.Position, rightSeam.Position);
        Assert.Equal(leftSeam.Normal.X, rightSeam.Normal.X, 5);
        Assert.Equal(leftSeam.Normal.Y, rightSeam.Normal.Y, 5);
        Assert.Equal(leftSeam.Normal.Z, rightSeam.Normal.Z, 5);
    }

    [Fact]
    public void RaycastHitsTriangleDiagonalAndOuterTerrainBoundary()
    {
        Terrain terrain = CreateTerrain(3, 3, chunkResolution: 2);
        terrain.SizeX = 4f;
        terrain.SizeZ = 2f;
        terrain.Data!.SetHeight(1, 0, 2f);
        terrain.Data.SetHeight(0, 1, 2f);
        terrain.Data!.SetHeight(2, 2, 4f);

        Assert.True(terrain.Raycast(new Vector3(1f, 10f, 0.5f), -Vector3.Up, out Vector3 diagonalHit));
        Assert.Equal(2f, diagonalHit.Y, 4);
        Assert.True(terrain.Raycast(new Vector3(4f, 10f, 2f), -Vector3.Up, out Vector3 boundaryHit));
        Assert.Equal(4f, boundaryHit.Y, 4);
        Assert.Equal(4f, boundaryHit.X, 4);
        Assert.Equal(2f, boundaryHit.Z, 4);
    }

    [Fact]
    public void RaycastTransformsWorldRayIntoTerrainLocalSpace()
    {
        Terrain terrain = CreateTerrain(3, 3, chunkResolution: 2);
        terrain.SizeX = 4f;
        terrain.SizeZ = 2f;
        terrain.Transform.Position = new Vector3(10f, 3f, -4f);
        terrain.Transform.LocalScale = new Vector3(2f, 1f, 3f);

        Assert.True(terrain.Raycast(new Vector3(14f, 20f, -1f), -Vector3.Up, out Vector3 hit));
        Assert.Equal(new Vector3(14f, 3f, -1f), hit);
    }

    [Fact]
    public void SampleHeightUsesWorldCoordinatesAndTerrainHeightScale()
    {
        Terrain terrain = CreateTerrain(3, 3, 2);
        terrain.Data!.SetHeights(0, 0, new float[,] { { 0f, 1f, 2f }, { 0f, 1f, 2f }, { 0f, 1f, 2f } });
        terrain.HeightScale = 4f;
        terrain.Transform.Position = new Vector3(10f, 3f, -4f);
        terrain.Transform.LocalScale = new Vector3(2f, 3f, 2f);
        Assert.Equal(15f, terrain.SampleHeight(new Vector3(12f, 100f, -2f)), 4);
        Assert.Equal(27f, terrain.SampleHeight(new Vector3(30f, 0f, -2f)), 4);
    }

    private static Terrain CreateTerrain(int width, int depth, int chunkResolution)
    {
        var scene = new Scene.Scene("Terrain geometry tests");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(width, depth);
        terrain.Width = width;
        terrain.Depth = depth;
        terrain.SizeX = width - 1;
        terrain.SizeZ = depth - 1;
        terrain.ChunkResolution = chunkResolution;
        return terrain;
    }
}
