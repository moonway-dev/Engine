using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed partial class TerrainGpuTests
{
    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void TerrainFoliage100kBatchesInstancesAndUploadsOnlyDirtyChunks(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(device);
        using ISampler sampler = device.CreateSampler(new SamplerDescription());
        using FrameUniformRing uniforms = new(device, 1);
        using Mesh mesh = new(device,
            [new Vertex { Position = new(-0.5f, 0f, 0f), Normal = Vector3.UnitZ },
                new Vertex { Position = new(0.5f, 0f, 0f), Normal = Vector3.UnitZ },
                new Vertex { Position = new(0f, 1f, 0f), Normal = Vector3.UnitZ }], [0, 1, 2],
            "Foliage perf mesh", rayTracing: false);
        using RenderGraph graph = new(device, new LoggerFactory(new MemoryLogSink()).CreateLogger("Terrain foliage"));
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), gpu.ShaderDirectory);
        Scene.Scene scene = new("100k Terrain Foliage");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        TerrainData data = terrain.Data = new TerrainData(129, 129);
        terrain.SizeX = terrain.SizeZ = 128f;
        TerrainFoliagePrototype cards = new(Guid.NewGuid(), TerrainFoliageKind.Texture, Texture: new AssetReference("grass.png"),
            Width: 0.2f, Height: 0.3f, DrawDistance: 512f);
        TerrainFoliagePrototype model = new(Guid.NewGuid(), TerrainFoliageKind.StaticMesh, new AssetReference("whole.obj"), DrawDistance: 512f);
        data.SetFoliagePrototype(cards);
        data.SetFoliagePrototype(model);
        const int blocks = 98;
        for (int i = 0; i < blocks; i++)
            data.SetFoliageDensityBlock(i % 2 == 0 ? cards.Id : model.Id, i % 16, i / 16,
                TerrainFoliageTests.DenseBlock(i == blocks - 1 ? 168 : 256));
        renderer.MeshRequestResolver = key => key == model.Mesh.Key ? mesh : null;
        renderer.TextureResolver = (reference, _) => reference == cards.Texture ? defaults.WhiteSrgb : null;
        List<IDescriptorSet> sets = [];
        Set("_device", device);
        Set("_compiler", gpu.Compiler);
        Set("_defaultMaterialTextures", defaults);
        Set("_linearSampler", sampler);
        Set("_uniformRing", uniforms);
        Set("_frameSets", new[] { sets });

        Size2D extent = new(64, 64);
        RenderGraphResource normals = graph.DeclareTransientTexture("Normals", TextureFormat.R16G16B16A16Float, 64, 64);
        RenderGraphResource motion = graph.DeclareTransientTexture("Motion", TextureFormat.R16G16B16A16Float, 64, 64);
        RenderGraphResource depth = graph.DeclareTransientTexture("Depth", TextureFormat.D32Float, 64, 64);
        FrameAllocation camera = default;
        RenderGraphPass pass = graph.AddGraphicsPass("Foliage prepass", (commands, _) =>
        {
            commands.SetViewport(new Viewport(0, 0, 64, 64, 0, 1));
            commands.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
            Invoke("DrawTerrainFoliagePrepass", commands, false, false, camera);
        });
        graph.WritesColor(pass, normals);
        graph.WritesColor(pass, motion);
        graph.WritesDepth(pass, depth);
        Matrix4x4 projection = Matrix4x4.CreateTranslation(new Vector3(-0.95f, -0.5f, 0.1f))
            * Matrix4x4.CreateScale(new Vector3(0.014f, 0.2f, 0.013f));
        try
        {
            double initial = Frame(Vector3.Zero);
            Assert.Equal(blocks, renderer.FoliageDrawCalls);
            Assert.Equal(100_000L, renderer.FoliageDrawnInstances);
            Assert.Equal(3_200_000L, renderer.FoliageInstanceUploadBytes);
            double steady = Frame(Vector3.Zero);
            Assert.Equal(blocks, renderer.FoliageDrawCalls);
            Assert.Equal(0L, renderer.FoliageInstanceUploadBytes);
            byte[] edit = TerrainFoliageTests.DenseBlock(256);
            edit[0] = 0;
            data.SetFoliageDensityBlock(cards.Id, 0, 0, edit);
            double dirty = Frame(Vector3.Zero);
            Assert.Equal(blocks, renderer.FoliageDrawCalls);
            Assert.Equal(99_996L, renderer.FoliageDrawnInstances);
            Assert.Equal(32_640L, renderer.FoliageInstanceUploadBytes);
            Frame(new Vector3(10000f, 0, 0));
            Assert.Equal(0, renderer.FoliageDrawCalls);
            Assert.Equal(0L, renderer.FoliageDrawnInstances);
            Assert.Equal(0L, renderer.FoliageInstanceUploadBytes);
            output.WriteLine($"{backend}: 100,000 instances in {blocks} draws, 3,200,000 initial / 0 steady / 32,640 dirty instance bytes. Frame with GPU wait: initial {initial:F2} ms, steady {steady:F2} ms, dirty {dirty:F2} ms.");
        }
        finally
        {
            device.WaitIdle();
            foreach (IDescriptorSet descriptor in sets) descriptor.Dispose();
            Invoke("ClearTerrainMeshes");
        }

        double Frame(Vector3 position)
        {
            long start = Stopwatch.GetTimestamp();
            foreach (IDescriptorSet descriptor in sets) descriptor.Dispose();
            sets.Clear();
            Invoke("BeginTerrainFoliageFrame");
            Invoke("SyncTerrainFoliage", terrain, data);
            Set("_sceneCurrentViewProjection", projection);
            Set("_sceneSkyCameraPosition", position);
            uniforms.BeginFrame(0);
            camera = uniforms.Allocate(CameraData.SizeInBytes);
            CameraData parameters = new() { ViewProjection = projection, PreviousViewProjection = projection, CameraPosition = position };
            uniforms.Write(camera, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in parameters, 1)));
            uniforms.FlushFrame();
            device.FlushUploads();
            using ICommandBuffer commands = device.CreateCommandBuffer();
            commands.Begin();
            graph.Execute(commands);
            commands.End();
            device.Submit(commands);
            device.WaitIdle();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        void Set(string name, object value) => typeof(RendererModule).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, value);
        void Invoke(string name, params object[] args) => typeof(RendererModule).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, args);
    }
}
