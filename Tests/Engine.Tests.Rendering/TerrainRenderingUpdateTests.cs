using System.Diagnostics;
using System.Reflection;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Tests.Rendering;

public sealed class TerrainRenderingUpdateTests(ITestOutputHelper output)
{
    [Fact]
    public async Task StreamedMaterialReplacesTerrainFallbackWithoutRebuildingGeometry()
    {
        using Fixture fixture = new(gpuMaterials: true);
        fixture.Terrain.TextureResolution = 64;
        fixture.Terrain.BaseMaterial = new AssetReference("ground.mat");
        fixture.Renderer.MaterialResolver = _ => new(new MaterialProperties { AlbedoTexture = new AssetReference("ground.png") }, 1);
        ITexture? resident = null;
        long revision = 0;
        fixture.Renderer.TextureResolver = (_, slot) => slot == MaterialTextureSlot.Albedo ? resident : null;
        fixture.Renderer.TextureRevisionResolver = (_, _) => revision;
        await fixture.Settle();
        TerrainMaterialResources fallback = Assert.IsType<TerrainMaterialResources>(fixture.Items[0].TerrainMaterials);
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        using ITexture source = fixture.Gpu.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(64, 64), Format = TextureFormat.R8G8B8A8Srgb,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource,
        });
        resident = source;
        revision++;
        fixture.Sync();
        TerrainMaterialResources loaded = Assert.IsType<TerrainMaterialResources>(fixture.Items[0].TerrainMaterials);
        Assert.NotSame(fallback, loaded);
        Assert.Contains(source, loaded.SourceTextures);
        Assert.Contains(loaded.Textures, texture => texture.Width == 64 && texture.Format == source.Format);
        Assert.All(fixture.Items, item => Assert.Same(loaded, item.TerrainMaterials));
        Assert.Equal(geometry, fixture.Renderer.TerrainGeometryUpdateCount);
    }

    [Fact]
    public async Task StreamedTileLoadsNearbyAndRetainsUnsavedChanges()
    {
        string root = Directory.CreateTempSubdirectory("terrain-residency-").FullName;
        try
        {
            using Fixture fixture = new(gpuMaterials: true, resolution: 8);
            fixture.Terrain.TextureResolution = 64;
            string path = Path.Combine(root, "tile.terrain");
            using (FileStream stream = File.Create(path)) fixture.Terrain.Data!.Save(stream);
            fixture.Terrain.HeightDataAsset = new AssetReference(path);
            fixture.Renderer.TerrainPathResolver = _ => path;
            fixture.Terrain.StreamingDistance = 50;
            fixture.Terrain.Transform.Position = new Vector3(10000, 0, 0);
            fixture.Sync();
            Assert.Null(fixture.Terrain.Data);
            Assert.Empty(fixture.Items);
            fixture.Renderer.Camera.Position = new Vector3(10000, 10, 0);
            for (int i = 0; i < 1000 && fixture.Items.Count == 0; i++)
            {
                fixture.Sync();
                await Task.Delay(2);
            }
            Assert.NotNull(fixture.Terrain.Data);
            Assert.NotEmpty(fixture.Items);
            fixture.Terrain.Data.SetHeight(2, 2, 7);
            fixture.Renderer.Camera.Position = Vector3.Zero;
            fixture.Sync();
            Assert.NotNull(fixture.Terrain.Data);
            Assert.Equal(7f, fixture.Terrain.Data.GetHeight(2, 2));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CameraMovementDoesNotRebuildTerrainOrItsDetailLevels()
    {
        using Fixture fixture = new(gpuMaterials: true, resolution: 16);
        fixture.Terrain.TextureResolution = 64;
        await fixture.Settle();
        Mesh[] meshes = fixture.Items.Select(item => item.Mesh).ToArray();
        TerrainDetailGeometry?[] details = fixture.Items.Select(item => item.TerrainDetail).ToArray();
        Assert.All(details, detail => Assert.NotNull(detail));
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        for (int i = 0; i < 50; i++)
        {
            fixture.Renderer.Camera.Position = new Vector3(0, 10, i * 1000);
            fixture.Renderer.EditorCamera.Position = new Vector3(i * 1000, 10, 0);
            fixture.Sync();
        }
        Assert.Equal(geometry, fixture.Renderer.TerrainGeometryUpdateCount);
        Assert.Equal(meshes, fixture.Items.Select(item => item.Mesh));
        Assert.Equal(details, fixture.Items.Select(item => item.TerrainDetail));
    }

    [Fact]
    public async Task HeightStrokesReuseGeometryAndMaterialsWithoutBakingTextures()
    {
        using Fixture fixture = new(resolution: 64);
        await fixture.Settle();
        RenderItem[] items = fixture.Items.ToArray();
        Mesh[] meshes = items.Select(item => item.Mesh).ToArray();
        Material[] materials = items.Select(item => item.Material).ToArray();
        int bakes = fixture.Renderer.TerrainTextureBakeCount;
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        int uploads = fixture.Device.BufferUploads.Count;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++)
        {
            fixture.Terrain.Data!.SetHeight(2, 2, (i + 1) * 0.01f);
            fixture.Sync();
        }
        double geometryTime = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        TerrainLayerSource[] layers = Enumerable.Range(0, TerrainData.LayerCount)
            .Select(_ => new TerrainLayerSource(null, null, null, null, null, null, null)).ToArray();
        started = Stopwatch.GetTimestamp();
        TerrainSurfaceBaker.Bake(fixture.Terrain, fixture.Terrain.Data!, 0, 0, fixture.Terrain.ChunkResolution, layers);
        double bakeTime = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        output.WriteLine($"100 local height updates: {geometryTime:F2} ms; one former synchronous surface bake: {bakeTime:F2} ms; texture bakes during updates: {fixture.Renderer.TerrainTextureBakeCount - bakes}; buffer uploads: {fixture.Device.BufferUploads.Count - uploads}");
        Assert.Equal(bakes, fixture.Renderer.TerrainTextureBakeCount);
        Assert.Equal(geometry + 100, fixture.Renderer.TerrainGeometryUpdateCount);
        Assert.Equal(uploads + 100, fixture.Device.BufferUploads.Count);
        Assert.Equal(meshes, items.Select(item => item.Mesh));
        Assert.Equal(materials, items.Select(item => item.Material));
        Assert.Equal(1f, items[0].Mesh.BoundsMax.Y, 5);
        Assert.Equal(0f, items[1].Mesh.BoundsMax.Y);
    }

    [Fact]
    public async Task PaintRebakesOnlyAffectedChunkWithoutChangingGeometry()
    {
        using Fixture fixture = new();
        await fixture.Settle();
        RenderItem[] items = fixture.Items.ToArray();
        Mesh[] meshes = items.Select(item => item.Mesh).ToArray();
        Material[] materials = items.Select(item => item.Material).ToArray();
        int bakes = fixture.Renderer.TerrainTextureBakeCount;
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        fixture.Terrain.Data!.SetPaint(2, 2, 0.5f);
        await fixture.Settle();
        Assert.Equal(geometry, fixture.Renderer.TerrainGeometryUpdateCount);
        Assert.Equal(bakes + 1, fixture.Renderer.TerrainTextureBakeCount);
        Assert.Equal(meshes, items.Select(item => item.Mesh));
        Assert.NotSame(materials[0], items[0].Material);
        Assert.Same(materials[1], items[1].Material);
    }

    [Fact]
    public async Task UniformSourceTextureSkipsBakeAndMixedWeightsUseBakePath()
    {
        using Fixture fixture = new(resolution: 4);
        fixture.Terrain.Data = new TerrainData(9, 5);
        fixture.Terrain.BaseMaterial = new AssetReference("terrain-uniform.mat");
        fixture.Terrain.TextureResolution = 64;
        string texturePath = FindRepositoryRoot().FullName;
        texturePath = Path.Combine(texturePath, "Projects", "SimpleVehicle", "Textures", "logo.png");
        ITexture sourceTexture = fixture.Device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(2, 2),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled,
        });
        fixture.Renderer.TerrainPathResolver = _ => texturePath;
        fixture.Renderer.MaterialResolver = _ => new(new MaterialProperties
        {
            AlbedoTexture = new AssetReference("terrain-image.png"),
            UvScale = Vector2.One,
        }, 1);
        fixture.Renderer.TextureResolver = (_, slot) => slot == MaterialTextureSlot.Albedo ? sourceTexture : null;

        await fixture.Settle();

        RenderItem[] items = fixture.Items.ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal(0, fixture.Renderer.TerrainTextureBakeCount);
        Assert.All(items, item => Assert.Same(sourceTexture, item.Material.AlbedoTexture));
        float leftSeam = items[0].Material.UvOffset.X + items[0].Material.UvScale.X * (127.5f / 128f);
        float rightSeam = items[1].Material.UvOffset.X + items[1].Material.UvScale.X * (0.5f / 128f);
        Assert.Equal(leftSeam, rightSeam, 5);

        fixture.Terrain.Data!.SetPaint(2, 2, 0.5f);
        await fixture.Settle();
        Assert.True(fixture.Renderer.TerrainTextureBakeCount > 0);
        Assert.Contains(fixture.Items, item => !ReferenceEquals(item.Material.AlbedoTexture, sourceTexture));
        sourceTexture.Dispose();
    }

    [Fact]
    public async Task ReplacingDataDiscardsPendingSurfaceAndCoalescesPaintRequests()
    {
        using Fixture fixture = new();
        fixture.Sync();
        Task pending = fixture.Pending!;
        RenderItem[] previous = fixture.Items.ToArray();
        fixture.Terrain.Data = new TerrainData(9, 5);
        fixture.Terrain.Data.SetPaint(2, 2, 1f);
        fixture.Sync();
        Assert.DoesNotContain(previous[0], fixture.Items);
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.Sync();
        Assert.All(previous, item => Assert.Null(item.Material.AlbedoTexture));
        await fixture.Settle();
        int bakes = fixture.Renderer.TerrainTextureBakeCount;
        for (int i = 0; i < 100; i++)
            fixture.Terrain.Data.SetPaint(2, 2, (i + 1) / 125f);
        await fixture.Settle();
        Assert.Equal(bakes + 1, fixture.Renderer.TerrainTextureBakeCount);
    }

    [Fact]
    public async Task EachFrameSlotKeepsItsOwnVertexBufferAndReceivesLatestHeight()
    {
        using Fixture fixture = new(2);
        await fixture.Settle();
        Mesh first = fixture.Items[0].Mesh;
        fixture.SetSlot(1);
        fixture.Sync();
        Mesh second = fixture.Items[0].Mesh;
        Assert.NotSame(first, second);
        fixture.Terrain.Data!.SetHeight(2, 2, 3f);
        fixture.Sync();
        Assert.Equal(0f, first.BoundsMax.Y);
        Assert.Equal(3f, second.BoundsMax.Y);
        fixture.SetSlot(0);
        fixture.Sync();
        Assert.Same(first, fixture.Items[0].Mesh);
        Assert.Equal(3f, first.BoundsMax.Y);
    }

    [Fact]
    public void SurfaceLoadingBenchmarkKeepsIdenticalPixelsWithLessWork()
    {
        using Fixture fixture = new(resolution: 64);
        fixture.Terrain.TextureResolution = 64;
        Terrain terrain = fixture.Terrain;
        TerrainLayerSource[] layers = Enumerable.Range(0, TerrainData.LayerCount)
            .Select(_ => new TerrainLayerSource(null, null, null, null, null, null, null)).ToArray();
        TerrainSurfaceSnapshot snapshot = TerrainSurfaceBaker.Capture(terrain, terrain.Data!, 0, 0, 64);
        var full = typeof(TerrainSurfaceBaker).GetMethod("Bake", BindingFlags.NonPublic | BindingFlags.Static)!;
        long started = Stopwatch.GetTimestamp();
        byte[][] expected = (byte[][])full.Invoke(null, [snapshot, layers, 64])!;
        double previous = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        byte[][] actual = TerrainSurfaceBaker.Bake(snapshot, layers);
        double current = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        for (int slot = 0; slot < TerrainSurfaceBaker.Slots; slot++)
            Assert.Equal(expected[slot], actual[slot]);
        output.WriteLine($"Default surface 512x512: full bake {previous:F2} ms, optimized bake {current:F2} ms; workers {RendererModule.TerrainBakeConcurrency}");
    }

    [Fact]
    public async Task RayTracingTerrainKeepsGeometryAcrossFrameSlotsAndRebuildsOnlyAfterHeightChanges()
    {
        using Fixture fixture = new(2, rayTracing: true);
        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(fixture.Gpu);
        using RayTracingScene scene = new(fixture.Gpu, 2, defaults, 48);
        scene.GeometryBuildBudgetMs = float.PositiveInfinity;
        await fixture.Settle();
        Mesh[] meshes = fixture.Items.Select(item => item.Mesh).ToArray();
        for (int i = 0; i < 12; i++)
        {
            fixture.SetSlot(i % 2);
            fixture.Sync();
            scene.Prepare(i % 2, fixture.Items, true);
            Assert.Equal(meshes, fixture.Items.Select(item => item.Mesh));
            Assert.Equal(0, scene.PendingGeometryBuilds);
        }
        Assert.Equal(2, scene.BottomLevelBuildCount);
        fixture.Terrain.Data!.SetHeight(2, 2, 3f);
        fixture.Sync();
        Assert.NotSame(meshes[0], fixture.Items[0].Mesh);
        Assert.Same(meshes[1], fixture.Items[1].Mesh);
        for (int i = 0; i < 6; i++)
        {
            fixture.SetSlot(i % 2);
            fixture.Sync();
            scene.Prepare(i % 2, fixture.Items, true);
            Assert.Equal(0, scene.PendingGeometryBuilds);
        }
        Assert.Equal(3, scene.BottomLevelBuildCount);
        Assert.Equal(3f, fixture.Items[0].Mesh.RayTracingVertices!.Max(vertex => vertex.Position.Y));
    }

    [Fact]
    public async Task EnablingRayTracingRebuildsSettledTerrainMeshes()
    {
        using Fixture fixture = new(rayTracing: true);
        fixture.Terrain.Data = new TerrainData(17, 9);
        fixture.Terrain.SizeX = 16;
        fixture.Terrain.SizeZ = 8;
        fixture.Terrain.ChunkResolution = 2;
        fixture.Terrain.TextureResolution = 64;
        fixture.Set("_lastRtMasterEnabled", false);
        await fixture.Settle();
        Mesh[] initialMeshes = fixture.Items.Select(item => item.Mesh).ToArray();
        Assert.True(initialMeshes.Length > 8);
        Assert.All(initialMeshes, mesh => Assert.Null(mesh.RayTracingVertices));

        fixture.Set("_lastRtMasterEnabled", true);
        fixture.Sync();
        Mesh[] partialMeshes = fixture.Items.Select(item => item.Mesh).ToArray();
        Assert.Contains(partialMeshes, mesh => mesh.RayTracingVertices is not null);
        Assert.Contains(partialMeshes, mesh => mesh.RayTracingVertices is null);
        Assert.NotEqual(initialMeshes, partialMeshes);
        for (int i = 0; i < 32 && fixture.Items.Any(item => item.Mesh.RayTracingVertices is null); i++)
            fixture.Sync();
        Mesh[] updatedMeshes = fixture.Items.Select(item => item.Mesh).ToArray();
        Assert.All(updatedMeshes, mesh =>
        {
            Assert.NotNull(mesh.RayTracingVertices);
            Assert.NotNull(mesh.RayTracingIndices);
        });

        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(fixture.Gpu);
        using RayTracingScene scene = new(fixture.Gpu, 1, defaults, 48);
        scene.GeometryBuildBudgetMs = float.PositiveInfinity;
        Assert.True(scene.Prepare(0, fixture.Items, true));
        Assert.Equal(0, scene.PendingGeometryBuilds);
    }

    [Fact]
    public async Task ContinuousPaintDisplaysCompletedSnapshotThenCatchesUpToLatestWeights()
    {
        using Fixture fixture = new();
        fixture.Terrain.BaseMaterial = new AssetReference("red.mat");
        fixture.Terrain.Layer1Material = new AssetReference("blue.mat");
        fixture.Renderer.MaterialResolver = reference => new(new MaterialProperties
        {
            AlbedoColor = reference.Key == "red.mat" ? new(1f, 0f, 0f) : new(0f, 0f, 1f),
        }, 1);
        await fixture.Settle();
        Material original = fixture.Items[0].Material;
        fixture.Terrain.Data!.SetPaint(2, 2, 0.5f);
        fixture.Sync();
        Task<byte[][]> snapshot = Assert.Single(fixture.Bakes);
        await snapshot;
        fixture.Terrain.Data.SetPaint(2, 2, 1f);
        fixture.Sync();
        Assert.NotSame(original, fixture.Items[0].Material);
        byte[] intermediate = (await snapshot)[0];
        int center = (1024 * 2048 + 1024) * 4;
        Assert.InRange(intermediate[center], (byte)125, (byte)130);
        Assert.InRange(intermediate[center + 2], (byte)125, (byte)130);
        Task<byte[][]> latest = Assert.Single(fixture.Bakes);
        byte[] painted = (await latest)[0];
        Assert.InRange(painted[center], (byte)0, (byte)3);
        Assert.InRange(painted[center + 2], (byte)252, (byte)255);
        await fixture.Settle();
        Material complete = fixture.Items[0].Material;
        Assert.NotNull(complete.AlbedoTexture);
        Assert.NotSame(original, complete);
        fixture.Terrain.Data.SetPaint(2, 2, 0f);
        int count = fixture.Renderer.TerrainTextureBakeCount;
        await fixture.Settle();
        Assert.Equal(count, fixture.Renderer.TerrainTextureBakeCount);
        Assert.NotSame(complete, fixture.Items[0].Material);
    }

    [Fact]
    public async Task MaterialChangeRejectsPendingSurfaceAndInvalidatesCachedPixels()
    {
        using Fixture fixture = new();
        fixture.Terrain.BaseMaterial = new AssetReference("material.mat");
        Vector3 color = new(1f, 0f, 0f);
        fixture.Renderer.MaterialResolver = _ => new(new MaterialProperties { AlbedoColor = color }, 1);
        fixture.Sync();
        await fixture.Pending!;
        color = new(0f, 0f, 1f);
        fixture.Sync();
        Assert.All(fixture.Items, item => Assert.Null(item.Material.AlbedoTexture));
        foreach (Task<byte[][]> task in fixture.Bakes)
        {
            byte[][] pixels = await task;
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[0][..4]);
        }
        await fixture.Settle();
        Assert.All(fixture.Items, item => Assert.NotNull(item.Material.AlbedoTexture));
    }

    [Fact]
    public async Task LoadingUsesBoundedParallelBakesAndReusesSurfaceCacheAfterDataReplacement()
    {
        using Fixture fixture = new();
        fixture.Sync();
        Assert.InRange(fixture.Bakes.Length, 2, RendererModule.TerrainBakeConcurrency);
        await fixture.Settle();
        int bakes = fixture.Renderer.TerrainTextureBakeCount;
        fixture.Terrain.Data = new TerrainData(9, 5);
        await fixture.Settle();
        Assert.Equal(bakes, fixture.Renderer.TerrainTextureBakeCount);
        Assert.All(fixture.Items, item => Assert.NotNull(item.Material.AlbedoTexture));
    }

    [Theory]
    [InlineData(8f)]
    [InlineData(12f)]
    public async Task PreparationKeepsActiveSceneAndTransfersReadySurfacesWithoutRebaking(float sizeX)
    {
        using Fixture fixture = new(rayTracing: true);
        await fixture.Settle();
        RenderItem[] active = fixture.Items.ToArray();
        Scene.Scene next = new("Prepared terrain");
        Terrain terrain = next.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(9, 5);
        terrain.ChunkResolution = 4;
        terrain.SizeX = sizeX;
        terrain.SizeZ = 4;
        int initialBakes = fixture.Renderer.TerrainTextureBakeCount;
        using RendererModule.TerrainPreparation preparation = fixture.Renderer.PrepareTerrain(terrain);
        for (int index = 0; index < 500 && !preparation.IsComplete; index++)
        {
            preparation.Pump();
            Assert.Equal(active, fixture.Items);
            await Task.Delay(5);
        }
        Assert.True(preparation.IsComplete);
        Assert.Equal(preparation.Total, preparation.Resolved);
        int bakes = fixture.Renderer.TerrainTextureBakeCount;
        Assert.Equal(initialBakes + (sizeX == 8f ? 0 : preparation.Total), bakes);
        fixture.Renderer.AttachScene(next);
        preparation.Dispose();
        fixture.Sync();
        Assert.Equal(2, fixture.Items.Count);
        Assert.DoesNotContain(active[0], fixture.Items);
        Assert.All(fixture.Items, item => Assert.NotNull(item.Material.AlbedoTexture));
        Assert.Equal(bakes, fixture.Renderer.TerrainTextureBakeCount);
        Assert.Empty(fixture.Bakes);
    }

    [Fact]
    public async Task DisposingPreparationLeavesActiveSceneAndAllowsAnotherPreparation()
    {
        using Fixture fixture = new();
        await fixture.Settle();
        RenderItem[] active = fixture.Items.ToArray();
        Scene.Scene next = new("Cancelled terrain");
        Terrain terrain = next.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(9, 5);
        terrain.ChunkResolution = 4;
        using RendererModule.TerrainPreparation preparation = fixture.Renderer.PrepareTerrain(terrain);
        preparation.Pump();
        preparation.Dispose();
        Assert.False(preparation.IsComplete);
        Assert.Throws<ObjectDisposedException>(preparation.Pump);
        Assert.Equal(active, fixture.Items);
        using RendererModule.TerrainPreparation retry = fixture.Renderer.PrepareTerrain(terrain);
        Assert.NotSame(preparation, retry);
        retry.Pump();
        terrain.Data.SetHeight(1, 1, 2f);
        Assert.False(retry.IsComplete);
        Assert.Throws<InvalidOperationException>(retry.Pump);
    }

    [Fact]
    public async Task LayeredTerrainUsesOriginalTexturesAndLocalUploadsWithRayTracingEnabled()
    {
        using Fixture fixture = new(rayTracing: true, gpuMaterials: true);
        fixture.Terrain.TextureResolution = 64;
        fixture.Terrain.AdditionalMaterials = Enumerable.Repeat(new AssetReference("layer.mat"), 44).ToList();
        fixture.Terrain.BaseMaterial = new AssetReference("layer.mat");
        fixture.Renderer.MaterialResolver = _ => new(new MaterialProperties { AlbedoTexture = new AssetReference("source.png") }, 1);
        using ITexture source = fixture.Gpu.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(2048, 2048), Format = TextureFormat.R8G8B8A8Srgb, MipLevels = 12, Usage = TextureUsage.Sampled,
        });
        fixture.Renderer.TextureResolver = (_, _) => source;
        fixture.Renderer.TerrainPathResolver = _ => throw new InvalidOperationException("GPU rendering must not decode source images on the CPU.");
        fixture.Renderer.TextureRevisionResolver = (_, _) => 1;
        typeof(RendererModule).GetField("_lastRtMasterEnabled", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(fixture.Renderer, true);
        await fixture.Settle();
        Assert.Equal(0, fixture.Renderer.TerrainTextureBakeCount);
        RenderItem[] items = fixture.Items.ToArray();
        TerrainMaterialResources resources = Assert.IsType<TerrainMaterialResources>(items[0].TerrainMaterials);
        Assert.All(items, item => Assert.Same(resources, item.TerrainMaterials));
        Assert.Equal(48, resources.LayerData.Length);
        Assert.Contains(resources.Textures, texture => texture.Width == 2048 && texture.MipLevels == 12);
        TestDevice device = (TestDevice)fixture.Gpu;
        int copies = device.CopiedSubresources;
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        device.TextureRegions.Clear();
        fixture.Terrain.Data!.SetLayerWeight(2, 2, 47, 1f);
        fixture.Sync();
        Assert.Equal(12, device.TextureRegions.Count);
        Assert.All(device.TextureRegions, upload => Assert.True(upload.Width < 64 && upload.Height < 64));
        Assert.Equal(copies, device.CopiedSubresources);
        Assert.Equal(geometry, fixture.Renderer.TerrainGeometryUpdateCount);
        Assert.Same(resources, items[0].TerrainMaterials);
        Assert.Equal(0, fixture.Renderer.TerrainTextureBakeCount);
        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(fixture.Gpu);
        using RayTracingScene scene = new(fixture.Gpu, 1, defaults, 48);
        scene.GeometryBuildBudgetMs = float.PositiveInfinity;
        Assert.True(scene.Prepare(0, items, true));
        RayTracingScene.FrameResources frame = scene.GetFrame(0);
        Assert.All(frame.SurfaceData, surface => Assert.Equal(1u, surface.Padding));
        Assert.Equal(48, frame.TerrainLayerBytes.Length / System.Runtime.InteropServices.Marshal.SizeOf<TerrainLayerData>());
        Assert.Contains(resources.Weights.Texture, frame.TerrainTextures);
        Assert.All(resources.Textures, texture => Assert.Contains(texture, frame.TerrainTextures));
    }

    [Fact]
    public async Task GpuTerrainBrushBenchmarkDoesNotRebuildTexturesOrGeometry()
    {
        using Fixture fixture = new(resolution: 64, gpuMaterials: true);
        fixture.Terrain.TextureResolution = 2048;
        await fixture.Settle();
        TestDevice device = (TestDevice)fixture.Gpu;
        device.TextureRegions.Clear();
        int copies = device.CopiedSubresources;
        int geometry = fixture.Renderer.TerrainGeometryUpdateCount;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++)
        {
            fixture.Terrain.Data!.SetPaint(32, 32, (i + 1) / 101f);
            fixture.Sync();
        }
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Assert.Equal(100, device.TextureRegions.Count);
        Assert.All(device.TextureRegions, upload => Assert.True(upload.Width < 100 && upload.Height < 100));
        Assert.Equal(copies, device.CopiedSubresources);
        Assert.Equal(geometry, fixture.Renderer.TerrainGeometryUpdateCount);
        Assert.Equal(0, fixture.Renderer.TerrainTextureBakeCount);
        output.WriteLine($"2048x2048 weights: 100 paint updates in {elapsed:F2} ms ({elapsed / 100:F3} ms/update); {device.TextureRegions.Sum(upload => upload.Data.Length)} bytes uploaded; no texture rebakes or geometry updates; Null device CPU measurement");
    }

    private sealed class Fixture : IDisposable
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        public readonly NullDevice Device = new();
        public readonly RendererModule Renderer;
        public readonly Terrain Terrain;
        private readonly MaterialDefaultTextures _defaults;
        private readonly IShaderProgram _program;
        private readonly ISampler _sampler;
        public List<RenderItem> Items => (List<RenderItem>)Get("_items")!;
        public Task<byte[][]>[] Bakes => ((System.Collections.IEnumerable)Get("_terrainBakes")!).Cast<object>()
            .Select(bake => (Task<byte[][]>)bake.GetType().GetProperty("Task")!.GetValue(bake)!).ToArray();
        public Task? Pending => Bakes is { Length: > 0 } tasks ? Task.WhenAll(tasks) : null;
        public readonly IDevice Gpu;

        public Fixture(int frameCount = 1, int resolution = 4, bool rayTracing = false, bool gpuMaterials = false)
        {
            Gpu = rayTracing || gpuMaterials ? new TestDevice(false) : Device;
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Samples", "Editor", "Shaders")))
                directory = directory.Parent;
            Renderer = new(new RhiModule(new NullRHIFactory()), Path.Combine(directory!.FullName, "Samples", "Editor", "Shaders"));
            _defaults = MaterialDefaultTextures.Create(Gpu);
            _program = Gpu.CreateShaderProgram(new ShaderProgramDescription { Name = "Terrain test", Stages = [] });
            _sampler = Gpu.CreateSampler(new SamplerDescription());
            Set("_device", Gpu);
            if (gpuMaterials)
                Set("_compiler", new Engine.Shaders.SlangShaderCompiler(target: Gpu.ShaderTarget));
            Set("_defaultMaterialTextures", _defaults);
            Set("_pbrProgram", _program);
            Set("_linearSampler", _sampler);
            Set("_frameSets", Enumerable.Range(0, frameCount).Select(_ => new List<IDescriptorSet>()).ToArray());
            Scene.Scene scene = new("Terrain updates");
            Terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
            Terrain.Data = new TerrainData(resolution * 2 + 1, resolution + 1);
            Terrain.SizeX = resolution * 2;
            Terrain.SizeZ = resolution;
            Terrain.ChunkResolution = resolution;
            Renderer.AttachScene(scene);
            if (rayTracing)
                Set("_lastRtMasterEnabled", true);
        }

        private object? Get(string name) => typeof(RendererModule).GetField(name, Flags)!.GetValue(Renderer);
        public void Set(string name, object value) => typeof(RendererModule).GetField(name, Flags)!.SetValue(Renderer, value);
        public void SetSlot(int slot) => Set("_activeFrameSlot", slot);
        public void Sync() => typeof(RendererModule).GetMethod("SyncTerrains", Flags)!.Invoke(Renderer, null);

        public async Task Settle()
        {
            for (int i = 0; i < 20; i++)
            {
                Sync();
                if (Pending is not { } pending)
                    return;
                await pending.WaitAsync(TimeSpan.FromSeconds(10));
            }
            Assert.Fail("Terrain surface did not settle.");
        }

        public void Dispose()
        {
            typeof(RendererModule).GetMethod("ClearTerrainMeshes", Flags)!.Invoke(Renderer, null);
            _program.Dispose();
            _sampler.Dispose();
            _defaults.Dispose();
            Gpu.Dispose();
            if (!ReferenceEquals(Gpu, Device))
                Device.Dispose();
        }
    }

    private static DirectoryInfo FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle", "Textures")))
            directory = directory.Parent;
        return directory ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
