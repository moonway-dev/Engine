using Camera = Engine.Rendering.Camera;
using System.Diagnostics;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Tests.Rendering;

public sealed class TerrainAdaptiveDetailTests(ITestOutputHelper output)
{
    [Fact]
    public void CameraSelectsPreparedLevelsWithoutAllocatingOrUploadingGeometry()
    {
        using NullDevice device = new();
        Terrain terrain = CreateTerrain();
        TerrainGeometry.BuildChunk(terrain, 0, 0, 0, out Vertex[] vertices, out uint[] indices);
        using Mesh full = new(device, vertices, indices, "terrain");
        using TerrainDetailGeometry detail = TerrainGeometry.BuildDetail(device, terrain, 0, 0, full, vertices);
        int uploads = device.BufferUploads.Count;
        Camera camera = new() { Position = new Vector3(8, 6, 20) };
        var near = detail.Select(camera, new Size2D(1920, 1080), Matrix4x4.Identity, 1);
        camera.Position = new Vector3(8, 6, 1000000);
        var far = detail.Select(camera, new Size2D(1920, 1080), Matrix4x4.Identity, 1);
        Assert.Same(full, near.Mesh);
        Assert.Same(detail.Levels[^1], far.Mesh);
        Assert.True(far.Mesh.IndexCount < near.Mesh.IndexCount);
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 10000; i++)
        {
            camera.Position = new Vector3(8, 6, 20 + i);
            var selected = detail.Select(camera, new Size2D(1920, 1080), Matrix4x4.Identity, 1);
            Assert.Contains(selected.Mesh, detail.Levels);
            Assert.InRange(selected.Morph, 0, 1);
        }
        Assert.Equal(uploads, device.BufferUploads.Count);
        output.WriteLine($"10000 prepared detail selections: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2} ms; GPU uploads: 0; triangles {near.Mesh.TriangleCount} -> {far.Mesh.TriangleCount}; Null CPU measurement");
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(13, 11)]
    public void EveryLevelKeepsOriginalBoundarySamplesAndPositiveTriangleArea(int spanX, int spanZ)
    {
        using NullDevice device = new();
        Terrain terrain = CreateTerrain(spanX * 2 + 1, spanZ + 1, spanX);
        for (int level = 1; level <= 4; level++)
        {
            TerrainGeometry.BuildDetailLevel(terrain, 0, 0, spanX, spanZ, level, true, out Vertex[] vertices, out uint[] indices);
            for (int z = 0; z <= spanZ; z++)
            {
                Assert.Contains(vertices, vertex => vertex.Position.X == spanX && vertex.Position.Z == z
                    && MathF.Abs(vertex.Position.Y - terrain.Data!.GetHeight(spanX, z)) < 0.00001f && MathF.Abs(vertex.Tangent.W) < 0.00001f);
            }
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = vertices[indices[i]].Position, b = vertices[indices[i + 1]].Position, c = vertices[indices[i + 2]].Position;
                Assert.True(Vector3.Cross(b - a, c - a).Y > 0);
            }
        }
    }

    [Fact]
    public void ProjectionErrorRespondsToViewportAndTransformScale()
    {
        Camera camera = new();
        float small = AdaptiveDetail.PixelsPerUnit(camera, new Size2D(640, 360));
        float large = AdaptiveDetail.PixelsPerUnit(camera, new Size2D(1280, 720));
        Assert.Equal(small * 2, large);
        Assert.Equal(3f, AdaptiveDetail.MaximumScale(Matrix4x4.CreateTRS(Vector3.Zero, Quaternion.Identity, new Vector3(1, 3, 2))));
        float near = AdaptiveDetail.ProjectedError(1, large, new Vector3(0, 0, 10), 1, Vector3.Zero, Vector3.UnitZ, 0.1f);
        float far = AdaptiveDetail.ProjectedError(1, large, new Vector3(0, 0, 100), 1, Vector3.Zero, Vector3.UnitZ, 0.1f);
        Assert.True(near > far);
    }

    private static Terrain CreateTerrain(int width = 33, int depth = 17, int span = 16)
    {
        Scene.Scene scene = new("Adaptive terrain");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(width, depth);
        terrain.SizeX = width - 1;
        terrain.SizeZ = depth - 1;
        terrain.ChunkResolution = span;
        for (int z = 0; z < depth; z++)
        for (int x = 0; x < width; x++)
            terrain.Data.SetHeight(x, z, MathF.Sin(x * 0.7f) * MathF.Cos(z * 0.8f) * 4);
        return terrain;
    }
}
