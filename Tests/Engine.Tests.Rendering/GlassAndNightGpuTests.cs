using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed partial class TerrainGpuTests
{
    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void GlassRemainsVisibleOverOpaquePixelsOfTransparentInteriorMaterials(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        using PbrRegressionFrame frame = new(gpu);
        MaterialData interior = new Material { Transparent = true, EmissionColor = new Vector3(1, 0, 0), EmissiveIntensity = 0.6f, LegacyEmission = false }.ToData();
        MaterialData glass = new Material { Transparent = true, Opacity = 0.35f, EmissionColor = new Vector3(0, 0, 1), EmissiveIntensity = 0.6f, LegacyEmission = false }.ToData();
        MethodInfo coverage = typeof(RendererModule).GetMethod("RendersOpaqueCoverage", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True((bool)coverage.Invoke(null, [new Material { Transparent = true, Opacity = 1 }])!);
        Assert.False((bool)coverage.Invoke(null, [new Material { Transparent = true, Opacity = 0.35f }])!);
        for (int view = 0; view < 6; view++)
        {
            float offset = (view - 2.5f) * 0.08f;
            byte[] reference = frame.Render([(interior, false, 0.7f, offset), (glass, true, 0.3f, offset)], 0, 0);
            byte[] first = frame.Render([(interior, false, 0.7f, offset), (glass, true, 0.3f, offset), (interior, true, 0.7f, offset)], 0, 0);
            byte[] last = frame.Render([(interior, false, 0.7f, offset), (interior, true, 0.7f, offset), (glass, true, 0.3f, offset)], 0, 0);
            Assert.Equal(reference, first);
            Assert.Equal(reference, last);
            int center = (16 * 32 + 16) * 4;
            Assert.InRange(first[center], (byte)50, (byte)150);
            Assert.InRange(first[center + 2], (byte)40, (byte)120);
        }
        output.WriteLine($"{backend}: glass remains present over opaque interior pixels in either transparent draw order over six view offsets.");
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void PbrEnvironmentFadesWithDirectionalIntensityWhileEmissionAndLocalLightsRemain(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        using PbrRegressionFrame frame = new(gpu);
        MaterialData surface = new Material { AlbedoColor = new Vector3(0.5f, 0.5f, 0.5f), Roughness = 0.8f, LegacyEmission = false }.ToData();
        byte[] absent = frame.Render([(surface, false, 0.5f, 0)], 0, 0);
        byte[] zero = frame.Render([(surface, false, 0.5f, 0)], 1, 0);
        byte[] dim = frame.Render([(surface, false, 0.5f, 0)], 1, 0.001f);
        byte[] day = frame.Render([(surface, false, 0.5f, 0)], 1, 1);
        int center = (16 * 32 + 16) * 4;
        Assert.Equal(0, absent[center]);
        Assert.Equal(absent, zero);
        Assert.InRange(dim[center], (byte)0, (byte)1);
        Assert.True(day[center] > 30);
        surface.EmissionColor = new Vector3(0.3f, 0, 0);
        surface.EmissiveIntensity = 1;
        byte[] emission = frame.Render([(surface, false, 0.5f, 0)], 0, 0);
        Assert.InRange(emission[center], (byte)75, (byte)78);
        surface.EmissiveIntensity = 0;
        byte[] local = frame.Render([(surface, false, 0.5f, 0)], 0, 0, true);
        Assert.True(local[center] > 20);
        output.WriteLine($"{backend}: absent/zero/dim/full sun RGB={absent[center]}/{zero[center]}/{dim[center]}/{day[center]}; emission={emission[center]}, local light={local[center]}.");
    }

    private sealed class PbrRegressionFrame : IDisposable
    {
        private readonly GpuFixture _gpu;
        private readonly MaterialDefaultTextures _defaults;
        private readonly IShaderProgram _opaque, _transparent;
        private readonly IGraphicsPipeline _opaquePipeline, _transparentPipeline;
        private readonly ISampler _sampler, _shadowSampler;
        private readonly ITexture _environment, _shadow;
        private readonly IBuffer _vertices, _camera, _shadowData, _lists;

        public PbrRegressionFrame(GpuFixture gpu)
        {
            _gpu = gpu;
            IDevice device = gpu.Rhi.Device;
            string shader = Path.Combine(gpu.ShaderDirectory, "PBR.slang");
            _opaque = device.CreateShaderProgram(gpu.Compiler.CompileProgram(shader, [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
            _transparent = device.CreateShaderProgram(gpu.Compiler.CompileProgram(shader, [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], new Dictionary<string, string?> { ["TRANSPARENT_PASS"] = "1" }));
            IGraphicsPipeline Pipeline(IShaderProgram program, bool transparent) => device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = "GlassAndNightRegression", ShaderProgram = program, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None,
                DepthTest = true, DepthWrite = !transparent, BlendMode = transparent ? BlendMode.Alpha : BlendMode.None,
                ColorAttachmentFormats = [TextureFormat.R8G8B8A8UNorm], DepthAttachmentFormat = TextureFormat.D32Float,
            });
            _opaquePipeline = Pipeline(_opaque, false);
            _transparentPipeline = Pipeline(_transparent, true);
            _defaults = MaterialDefaultTextures.Create(device);
            _sampler = device.CreateSampler(new SamplerDescription());
            _shadowSampler = device.CreateSampler(new SamplerDescription { CompareEnabled = true, CompareOp = CompareOp.LessOrEqual });
            _environment = device.CreateTexture(new TextureDescription { Extent = new Size2D(1, 1), Dimension = TextureDimension.Cube, Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.Sampled | TextureUsage.TransferDestination });
            device.UploadTextureSubresources(_environment, Enumerable.Range(0, 6).Select(face => new TextureSubresourceData { MipLevel = 0, ArrayLayer = (uint)face, Data = new byte[] { 255, 255, 255, 255 } }).ToArray());
            _shadow = device.CreateTexture(new TextureDescription { Extent = new Size2D(1, 1), Format = TextureFormat.D32Float, Usage = TextureUsage.Sampled | TextureUsage.DepthAttachment });
            Vertex V(float x, float y) => new() { Position = new Vector3(x, y, 0), Normal = new Vector3(0, 0, -1), Tangent = new Vector4(1, 0, 0, 1), UV = new Vector2(x * 0.5f + 0.5f, y * 0.5f + 0.5f) };
            _vertices = Upload<Vertex>(device, [V(-0.9f, -0.9f), V(0.9f, 0.9f), V(0.9f, -0.9f), V(-0.9f, -0.9f), V(-0.9f, 0.9f), V(0.9f, 0.9f)], BufferUsage.Vertex);
            _camera = Upload<CameraData>(device, [new CameraData { ViewProjection = Matrix4x4.Identity, PreviousViewProjection = Matrix4x4.Identity, CameraPosition = new Vector3(0, 0, -2) }], BufferUsage.Uniform);
            _shadowData = Upload<ShadowData>(device, [new ShadowData { LightIndex = -1 }], BufferUsage.Uniform);
            _lists = Upload<uint>(device, [0]);
            using ICommandBuffer commands = device.CreateCommandBuffer();
            commands.Begin();
            commands.ImageBarrier(_shadow, ImageLayout.Undefined, ImageLayout.DepthStencilReadOnlyOptimal);
            commands.End();
            device.Submit(commands);
            device.WaitIdle();
        }

        public byte[] Render((MaterialData Material, bool Transparent, float Depth, float Offset)[] draws, int directionalCount, float intensity, bool localLight = false)
        {
            IDevice device = _gpu.Rhi.Device;
            using ITexture target = device.CreateTexture(new TextureDescription { Extent = new Size2D(32, 32), Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource });
            using ITexture depth = device.CreateTexture(new TextureDescription { Extent = new Size2D(32, 32), Format = TextureFormat.D32Float, Usage = TextureUsage.DepthAttachment });
            GpuLight light = new() { DirectionOuterCos = new Vector4(0, -0.5f, -1, 0), ColorIntensity = new Vector4(1, 1, 1, intensity) };
            if (localLight)
                light = new GpuLight { PositionRange = new Vector4(0, 0, -0.5f, 10), ColorIntensity = new Vector4(1, 1, 1, 4), Parameters = new Vector4(0, 1, 0, 0) };
            using IBuffer lights = Upload<GpuLight>(device, [light]);
            using IBuffer grid = Upload<ClusteredLightConstants>(device, [new ClusteredLightConstants { CameraPositionNear = new Vector4(0, 0, -2, 0.1f), CameraForwardFar = new Vector4(0, 0, 1, 100), ExtentAndTileCounts = new Vector4(32, 32, 1, 1), Counts = new Vector4(localLight ? 1 : directionalCount, directionalCount, 32, 1), ViewProjection = Matrix4x4.Identity }], BufferUsage.Uniform);
            List<IDisposable> resources = [];
            using ICommandBuffer commands = device.CreateCommandBuffer();
            try
            {
                commands.Begin();
                commands.ImageBarrier(target, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                commands.ImageBarrier(depth, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal);
                commands.BeginRendering(new RenderPassInfo { RenderArea = new Rect(0, 0, 32, 32), ColorAttachments = [new ColorAttachmentInfo { Texture = target, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store }], DepthAttachment = new DepthAttachmentInfo { Texture = depth, Layout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearDepth = 1 } });
                commands.SetViewport(new Viewport(0, 0, 32, 32, 0, 1));
                commands.SetScissor(new Rect(0, 0, 32, 32));
                commands.BindVertexBuffer(0, _vertices);
                foreach (var draw in draws)
                {
                    IShaderProgram program = draw.Transparent ? _transparent : _opaque;
                    IDescriptorSet frame = program.CreateDescriptorSet(0), materialSet = program.CreateDescriptorSet(1);
                    resources.Add(frame); resources.Add(materialSet);
                    IBuffer material = Upload<MaterialData>(device, [draw.Material], BufferUsage.Uniform);
                    resources.Add(material);
                    frame.WriteUniformBuffer(0, _camera); frame.WriteUniformBuffer(1, _shadowData);
                    frame.WriteTexture(2, _shadow); frame.WriteSampler(3, _shadowSampler); frame.WriteStorageBuffer(4, lights);
                    frame.WriteTexture(5, _environment); frame.WriteTexture(6, _environment); frame.WriteTexture(7, _defaults.WhiteLinear); frame.WriteSampler(8, _sampler);
                    frame.WriteUniformBuffer(11, grid); frame.WriteStorageBuffer(12, _lists);
                    materialSet.WriteUniformBuffer(0, material);
                    materialSet.WriteTexture(1, _defaults.WhiteSrgb); materialSet.WriteTexture(2, _defaults.WhiteLinear); materialSet.WriteTexture(3, _defaults.WhiteLinear);
                    materialSet.WriteTexture(4, _defaults.FlatNormal); materialSet.WriteTexture(5, _defaults.WhiteLinear); materialSet.WriteSampler(6, _sampler); materialSet.WriteTexture(7, _defaults.WhiteSrgb);
                    commands.BindGraphicsPipeline(draw.Transparent ? _transparentPipeline : _opaquePipeline);
                    commands.BindDescriptorSet(frame, 0); commands.BindDescriptorSet(materialSet, 1);
                    ModelConstants model = ModelConstants.FromModel(Matrix4x4.CreateTranslation(new Vector3(draw.Offset, 0, draw.Depth)));
                    commands.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in model, 1)), ShaderStages.Vertex);
                    commands.Draw(6);
                }
                commands.EndRendering(); commands.End(); device.Submit(commands); device.WaitIdle();
                return Assert.IsType<byte[]>(_gpu.Rhi.ReadTexturePixels(target, ImageLayout.ColorAttachmentOptimal));
            }
            finally
            {
                foreach (IDisposable resource in resources) resource.Dispose();
            }
        }

        public void Dispose()
        {
            _gpu.Rhi.Device.WaitIdle();
            _lists.Dispose(); _shadowData.Dispose(); _camera.Dispose(); _vertices.Dispose();
            _shadow.Dispose(); _environment.Dispose(); _shadowSampler.Dispose(); _sampler.Dispose();
            _defaults.Dispose(); _transparentPipeline.Dispose(); _opaquePipeline.Dispose(); _transparent.Dispose(); _opaque.Dispose();
        }
    }
}
