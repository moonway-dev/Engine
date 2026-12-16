using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class DecalTrailTests
{
    private static Vector3 Point(float x, float z = 0.5f) => new(x, 0f, z);

    private static ParticleTrailVertex[] Vertices(NullBufferUpload upload) =>
        MemoryMarshal.Cast<byte, ParticleTrailVertex>(upload.Data.AsSpan()).ToArray();

    [Fact]
    public void SurfaceNormalsKeepVerticesOnBankedAndVerticalSurfaces()
    {
        using NullDevice device = new();
        using DecalTrailFrame frame = new();
        Vector3 normal = new Vector3(0f, 1f, 1f).Normalized;
        DecalTrail bank = new() { Width = 0.4f };
        bank.AddPoint(new Vector3(-0.5f, 0f, 0f), normal);
        bank.AddPoint(new Vector3(0.5f, 0f, 0f), normal);
        DecalTrail wall = new() { Width = 0.4f };
        wall.AddPoint(new Vector3(0f, -0.5f, 0.5f), Vector3.Right);
        wall.AddPoint(new Vector3(0f, 0.5f, 0.5f), Vector3.Right);
        frame.Prepare(device, [bank, wall], Matrix4x4.Identity, null);
        Assert.Equal(2, device.BufferUploads.Count);
        Assert.All(Vertices(device.BufferUploads[0]), vertex =>
            Assert.Equal(0.002f, Vector3.Dot(vertex.Position, normal), 5));
        Assert.All(Vertices(device.BufferUploads[1]), vertex => Assert.Equal(0.002f, vertex.Position.X, 5));
        Assert.Equal(0.4f, Vector3.Distance(Vertices(device.BufferUploads[0])[0].Position,
            Vertices(device.BufferUploads[0])[1].Position), 5);
    }

    [Fact]
    public void ChangingSurfaceNormalsKeepsSharedEdgesConnected()
    {
        using NullDevice device = new();
        using DecalTrailFrame frame = new();
        DecalTrail trail = new();
        trail.AddPoint(new Vector3(-0.5f, 0f, 0.5f), Vector3.Up);
        trail.AddPoint(new Vector3(0f, 0f, 0.5f), new Vector3(0f, 1f, 1f).Normalized);
        trail.AddPoint(new Vector3(0.5f, -0.2f, 0.7f), new Vector3(0f, 1f, 0.5f).Normalized);
        frame.Prepare(device, [trail], Matrix4x4.Identity, null);
        var vertices = Vertices(Assert.Single(device.BufferUploads));
        Assert.Equal(vertices[5].Position, vertices[6].Position);
        Assert.Equal(vertices[2].Position, vertices[7].Position);
        Assert.All(vertices, vertex => Assert.True(float.IsFinite(vertex.Position.LengthSquared)));
    }

    [Fact]
    public void EmptyTrailsWarmSharedMaterialOncePerScene()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Samples", "Editor", "Shaders", "PBR.slang")))
            root = root.Parent;
        Assert.NotNull(root);
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), Path.Combine(root.FullName, "Samples", "Editor", "Shaders"));
        MethodInfo sync = typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int resolutions = 0;
        int textures = 0;
        renderer.MaterialResolver = _ =>
        {
            resolutions++;
            return new ResolvedMaterial(new MaterialProperties { AlbedoTexture = new AssetReference("Tire.png") }, 1);
        };
        renderer.TextureResolver = (_, _) => { textures++; return null; };
        for (int i = 1; i <= 2; i++)
        {
            Engine.Scene.Scene scene = new("Tire warmup");
            for (int wheel = 0; wheel < 4; wheel++)
                scene.CreateObject().AddComponent<DecalTrail>().MaterialAsset = new AssetReference("Tire.mat");
            renderer.AttachScene(scene);
            sync.Invoke(renderer, null);
            sync.Invoke(renderer, null);
            Assert.Equal(i, resolutions);
            Assert.Equal(i, textures);
        }
    }

    [Fact]
    public void BreakAtCoincidentPointKeepsIndependentEdgesAndStrength()
    {
        using NullDevice device = new();
        using DecalTrailFrame frame = new();
        DecalTrail trail = new() { Width = 0.4f };
        trail.AddPoint(Point(-0.5f));
        trail.AddPoint(Point(0f), 0.3f);
        trail.Break();
        trail.AddPoint(Point(0f));
        trail.AddPoint(Point(0f, 0.9f), 0.8f);
        frame.Prepare(device, [trail], Matrix4x4.Identity, null);
        var vertices = Vertices(Assert.Single(device.BufferUploads));
        Assert.Equal(12, vertices.Length);
        Assert.Equal(0f, vertices[5].Position.X, 5);
        Assert.Equal(0.2f, vertices[6].Position.X, 5);
        Assert.All(vertices[..6], vertex => Assert.Equal(0.3f, vertex.Color.A));
        Assert.All(vertices[6..], vertex => Assert.Equal(0.8f, vertex.Color.A));
        trail.Opacity = 0.5f;
        trail.Color = Color.Red;
        frame.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Single(device.BufferUploads);
        Assert.Equal(new Color(1f, 0f, 0f, 0.5f), Assert.Single(frame.SceneDraws).Tint);
        trail.Clear();
        trail.AddPoint(Point(0.8f));
        Assert.Empty(trail.Segments);
        frame.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Empty(frame.SceneDraws);
        trail.AddPoint(Point(0.9f));
        frame.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(2, device.BufferUploads.Count);
        Assert.Equal(1f, Vertices(device.BufferUploads[^1])[0].Color.A);
    }

    [Fact]
    public void AppendingAcrossChunksPatchesOnlySharedJoinAndNewTailPerSlot()
    {
        using NullDevice device = new();
        using DecalTrailFrame first = new();
        using DecalTrailFrame second = new();
        DecalTrail trail = new();
        for (int i = 0; i <= DecalTrailChunk.Capacity; i++)
            trail.AddPoint(Point(i / (float)DecalTrailChunk.Capacity - 0.5f));
        first.Prepare(device, [trail], Matrix4x4.Identity, Matrix4x4.Identity);
        var original = Assert.Single(device.BufferUploads);
        Assert.True(original.Offset > 0);
        Assert.Equal(Assert.Single(first.SceneDraws), Assert.Single(first.GameDraws));
        second.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.NotSame(original.Buffer, device.BufferUploads[1].Buffer);
        trail.AddPoint(Point(0.5f, 0.6f));
        first.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(4, device.BufferUploads.Count);
        var join = device.BufferUploads[2];
        var tail = device.BufferUploads[3];
        Assert.Same(original.Buffer, join.Buffer);
        Assert.Equal(original.Offset + (ulong)(original.Data.Length - 6 * ParticleTrailVertex.SizeInBytes), join.Offset);
        Assert.Equal(6, Vertices(join).Length);
        Assert.Equal(Vertices(join)[5].Position, Vertices(tail)[0].Position);
        Assert.Equal(Vertices(join)[2].Position, Vertices(tail)[1].Position);
        Assert.Equal((DecalTrailChunk.Capacity + 1) * 6, Assert.Single(first.SceneDraws).Count);
        Assert.Empty(first.GameDraws);
        first.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(4, device.BufferUploads.Count);
        second.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(6, device.BufferUploads.Count);
        Assert.Same(device.BufferUploads[1].Buffer, device.BufferUploads[^1].Buffer);
        trail.AddPoint(Point(0.5f, 0.7f));
        first.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(7, device.BufferUploads.Count);
        Assert.Equal(12, Vertices(device.BufferUploads[^1]).Length);
        trail.Width *= 2f;
        first.Prepare(device, [trail], Matrix4x4.Identity, null);
        Assert.Equal(9, device.BufferUploads.Count);
        Assert.Equal(original.Data.Length, device.BufferUploads[^2].Data.Length);
    }

    [Fact]
    public void ViewsCullDistantChunksIndependentlyAndIncludeWidth()
    {
        using NullDevice device = new();
        using DecalTrailFrame frame = new();
        DecalTrail trail = new() { Width = 0.2f };
        trail.AddSegment(Point(1.05f), Point(1.05f, 0.8f));
        trail.AddSegment(Point(20f), Point(20.25f));
        trail.AddSegment(Point(50f), Point(50.25f));
        Matrix4x4 game = Matrix4x4.CreateTranslation(new Vector3(-20f, 0f, 0f));
        frame.Prepare(device, [trail], Matrix4x4.Identity, game);
        Assert.Equal(2, device.BufferUploads.Count);
        var sceneDraw = Assert.Single(frame.SceneDraws);
        var gameDraw = Assert.Single(frame.GameDraws);
        Assert.NotEqual(sceneDraw.First, gameDraw.First);
        Assert.Equal(6, gameDraw.Count);
        Assert.Equal(6, sceneDraw.Count);
        frame.Prepare(device, [trail], null, Matrix4x4.Identity);
        Assert.Empty(frame.SceneDraws);
        Assert.Equal(sceneDraw, Assert.Single(frame.GameDraws));
        Assert.Equal(2, device.BufferUploads.Count);
        frame.Prepare(device, [], null, null);
        Assert.Empty(frame.GameDraws);
        frame.Prepare(device, [trail], game, null);
        Assert.NotSame(gameDraw.Buffer, Assert.Single(frame.SceneDraws).Buffer);
    }

    [Fact]
    public void CachePressurePreservesVisibleHistoryAndReusesEvictedSlots()
    {
        using NullDevice device = new();
        using DecalTrailFrame frame = new();
        DecalTrail[] trails = new DecalTrail[DecalTrailFrame.CacheCapacity + 1];
        for (int i = 0; i < trails.Length; i++)
        {
            trails[i] = new DecalTrail();
            trails[i].AddSegment(Point(0f), Point(0.5f));
        }
        frame.Prepare(device, trails, Matrix4x4.Identity, Matrix4x4.Identity);
        Assert.Equal(trails.Length, device.BufferUploads.Count);
        Assert.Equal(trails.Length * 6, frame.SceneDraws.Sum(draw => draw.Count));
        Assert.Equal(trails.Length * 6, frame.GameDraws.Sum(draw => draw.Count));
        var first = device.BufferUploads[0];
        var overflow = device.BufferUploads[^1];
        Assert.NotSame(first.Buffer, overflow.Buffer);
        frame.Prepare(device, trails[1..], Matrix4x4.Identity, null);
        Assert.Equal(trails.Length + 1, device.BufferUploads.Count);
        Assert.Same(first.Buffer, device.BufferUploads[^1].Buffer);
        Assert.Equal(first.Offset, device.BufferUploads[^1].Offset);
        frame.Prepare(device, trails[1..], Matrix4x4.Identity, null);
        Assert.Equal(trails.Length + 1, device.BufferUploads.Count);
        frame.Prepare(device, [trails[0]], Matrix4x4.Identity, null);
        Assert.Equal(trails.Length + 2, device.BufferUploads.Count);
        Assert.Equal(6, Assert.Single(frame.SceneDraws).Count);
        Assert.Single(trails[0].Segments);
    }
}
