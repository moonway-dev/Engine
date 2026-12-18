using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Backends.Direct3D11;
using Engine.Backends.Direct3D12;
using Engine.Backends.Vulkan;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.Rendering;
using Engine.RHI;
using Engine.Shaders;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Tests.Rendering;

public sealed class TerrainGpuTheoryAttribute : TheoryAttribute
{
    public TerrainGpuTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("ENGINE_GPU_TESTS") != "1")
            Skip = "Set ENGINE_GPU_TESTS=1 to run tests on the installed graphics device.";
    }
}

[CollectionDefinition("Terrain GPU", DisableParallelization = true)]
public sealed class TerrainGpuCollection;

[Collection("Terrain GPU")]
public sealed partial class TerrainGpuTests(ITestOutputHelper output)
{
    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX11)]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void GpuMemoryBudgetReportsLocalUsageAndVulkanTrimsEmptyBlocks(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        IReadOnlyList<GpuMemoryHeapBudget> budgets = device.QueryGpuMemoryBudget();
        if (budgets.Count != 0)
        {
            Assert.Contains(budgets, heap => heap.Kind == GpuMemoryHeapKind.Local && heap.BudgetBytes > 0);
            foreach (GpuMemoryHeapBudget heap in budgets)
                output.WriteLine($"{backend} heap {heap.HeapIndex} {heap.Kind}: {heap.UsedBytes} / {heap.BudgetBytes} bytes");
        }
        else
            output.WriteLine($"{backend} did not expose GPU memory budget telemetry");
        if (backend != GraphicsBackend.Vulkan)
            return;

        int heapIndex = Assert.IsType<int>(device.GetTextureMemoryHeapIndex());
        device.TrimGpuMemory(heapIndex);
        ulong initial = device.MemoryAllocator.AllocatedMemory;
        using (ITexture texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(32, 32), Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.Sampled,
        }))
        {
            ulong allocated = device.MemoryAllocator.AllocatedMemory;
            Assert.True(allocated > initial);
            device.TrimGpuMemory(heapIndex);
            Assert.Equal(allocated, device.MemoryAllocator.AllocatedMemory);
        }
        device.TrimGpuMemory(heapIndex);
        Assert.Equal(initial, device.MemoryAllocator.AllocatedMemory);
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void GpuSmoothMatchesCpuAtTerrainEdges(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IRhiFactory factory = backend == GraphicsBackend.DirectX12 ? new D3D12RHIFactory() : new VulkanRHIFactory();
        RendererModule renderer = new(new RhiModule(factory), gpu.ShaderDirectory);
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(RendererModule).GetField("_rhi", fields)!.SetValue(renderer, gpu.Rhi);
        typeof(RendererModule).GetField("_device", fields)!.SetValue(renderer, gpu.Rhi.Device);
        typeof(RendererModule).GetField("_compiler", fields)!.SetValue(renderer, gpu.Compiler);
        Scene.Scene scene = new("GPU smoothing");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(128, 128);
        terrain.Data.SetHeight(0, 0, 9f);
        terrain.Data.SetHeight(64, 64, 18f);
        try
        {
            float[] result = Assert.IsType<float[]>(renderer.AverageTerrainBrush(terrain, 0, 0, 128, 128));
            Assert.Equal(4f, result[0]);
            Assert.Equal(2f, result[64 + 64 * 128]);
            Assert.Equal(2f, result[65 + 65 * 128]);
            Assert.Equal(0f, result[^1]);
        }
        finally
        {
            (typeof(RendererModule).GetField("_terrainSmoothPipeline", fields)!.GetValue(renderer) as IDisposable)?.Dispose();
            (typeof(RendererModule).GetField("_terrainSmoothProgram", fields)!.GetValue(renderer) as IDisposable)?.Dispose();
        }
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX11)]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void TextureBanksPreserveOriginalPixelsAndEveryMip(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        using ITexture source = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(2048, 2048), Format = TextureFormat.R8G8B8A8UNorm, MipLevels = 12,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
        TextureSubresourceData[] data = Enumerable.Range(0, 12).Select(mip => new TextureSubresourceData
        {
            MipLevel = (uint)mip, ArrayLayer = 0,
            Data = Solid(Math.Max(1, 2048 >> mip), (byte)(mip * 19), (byte)(255 - mip * 17), 71),
        }).ToArray();
        device.UploadTextureSubresources(source, data);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var (banks, references) = TerrainMaterialResources.CreateTextureBanks(device, [source, source]);
        try
        {
            Assert.Single(banks);
            Assert.Equal(references[0], references[1]);
            Assert.Equal(2048u, banks[0].Width);
            Assert.Equal(12u, banks[0].MipLevels);
            for (uint mip = 0; mip < 12; mip++)
            {
                int size = Math.Max(1, 2048 >> (int)mip);
                using ITexture readback = device.CreateTexture(new TextureDescription
                {
                    Extent = new Size2D(size, size), Format = source.Format,
                    Usage = TextureUsage.TransferDestination | TextureUsage.TransferSource | TextureUsage.Sampled,
                });
                using ICommandBuffer commands = device.CreateCommandBuffer();
                commands.Begin();
                commands.ImageBarrier(banks[0], ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal);
                commands.ImageBarrier(readback, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                commands.CopyImageSubresource(banks[0], mip, 0, readback, 0, 0);
                commands.ImageBarrier(banks[0], ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);
                commands.ImageBarrier(readback, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
                commands.End();
                device.Submit(commands);
                byte[] pixels = Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(readback, ImageLayout.ShaderReadOnlyOptimal));
                Assert.Equal(data[mip].Data.ToArray(), pixels);
            }
            output.WriteLine($"{backend}: 2048x2048 source and all 12 mip levels preserved; copy and readback verification {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2} ms");
        }
        finally
        {
            device.WaitIdle();
            foreach (ITexture bank in banks)
                bank.Dispose();
        }
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX11, false)]
    [InlineData(GraphicsBackend.DirectX12, false)]
    [InlineData(GraphicsBackend.Vulkan, false)]
    [InlineData(GraphicsBackend.DirectX11, true)]
    [InlineData(GraphicsBackend.DirectX12, true)]
    [InlineData(GraphicsBackend.Vulkan, true)]
    [InlineData(GraphicsBackend.DirectX11, false, true)]
    [InlineData(GraphicsBackend.DirectX12, false, true)]
    [InlineData(GraphicsBackend.Vulkan, false, true)]
    public void FortyEightLayersBlendOnGpuAndPaintingUpdatesLocalWeights(GraphicsBackend backend, bool compressed, bool compact = false)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        using ITexture red = Source(device, 255, 0, 0);
        using ITexture blue = Source(device, 0, 0, 255, compressed);
        var (banks, references) = TerrainMaterialResources.CreateTextureBanks(device, [red, blue]);
        int resolution = compact ? 129 : 33;
        TerrainData data = new(resolution, resolution);
        data.ResizeLayers(48);
        float[,,] weights = new float[resolution, resolution, 48];
        for (int z = 0; z < resolution; z++)
        for (int x = 0; x < resolution; x++)
        {
            weights[z, x, 0] = 0.25f;
            weights[z, x, 47] = 0.75f;
        }
        data.SetAlphamaps(0, 0, weights);
        using TerrainWeightMap map = new(device, data, resolution, compact);
        Assert.Equal(compact, map.IsCompact);
        map.Update();
        TerrainLayerData[] layers = Enumerable.Range(0, 48).Select(index => new TerrainLayerData
        {
            AlbedoMetallic = new Vector4(1, 1, 1, 0), EmissionRoughness = new Vector4(0, 0, 0, 1),
            UvScaleOffset = new Vector4(index + 1, index + 2, 0, 0),
            NormalAoEmissionLegacy = new Vector4(0, 0, 0, 0),
            Albedo = references[index == 47 ? 1 : 0], Metallic = references[0], Roughness = references[0],
            Normal = references[0], AmbientOcclusion = references[0], Emission = references[0],
        }).ToArray();
        using IBuffer layerBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)(Marshal.SizeOf<TerrainLayerData>() * layers.Length),
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination, ElementStride = (uint)Marshal.SizeOf<TerrainLayerData>(),
        });
        device.UploadBufferData(layerBuffer, MemoryMarshal.AsBytes(layers.AsSpan()));
        TerrainLayerConstants parameters = new() { Size = new Vector2(32, 32), LayerCount = 48, WeightResolution = (uint)resolution,
            Surface = new Vector4(0, 0, 0, compact ? 1 : 0) };
        using IBuffer constants = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)Marshal.SizeOf<TerrainLayerConstants>(), Usage = BufferUsage.Uniform | BufferUsage.TransferDestination,
        });
        device.UploadBufferData(constants, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in parameters, 1)));
        using ISampler sampler = device.CreateSampler(new SamplerDescription());
        using IShaderProgram program = device.CreateShaderProgram(gpu.Compiler.CompileProgram(gpu.ShaderPath,
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            new Dictionary<string, string?> { ["TERRAIN_TEXTURE_COUNT"] = banks.Length.ToString() },
            options: new ShaderCompilationOptions { IncludeDirectories = [gpu.ShaderDirectory] }));
        using IGraphicsPipeline pipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "TerrainGpuTest", ShaderProgram = program, VertexLayouts = [], CullMode = CullMode.None,
            DepthTest = false, DepthWrite = false, ColorAttachmentFormats = [TextureFormat.R8G8B8A8UNorm],
        });
        using IDescriptorSet set = program.CreateDescriptorSet(2);
        set.WriteTexture(0, map.Texture);
        set.WriteStorageBuffer(1, layerBuffer);
        set.WriteTextureArray(2, banks);
        set.WriteSampler(3, sampler);
        set.WriteUniformBuffer(4, constants);
        using ITexture target = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(33, 33), Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource,
        });
        ImageLayout layout = ImageLayout.Undefined;
        byte[] Draw()
        {
            device.FlushUploads();
            using ICommandBuffer commands = device.CreateCommandBuffer();
            commands.Begin();
            commands.ImageBarrier(target, layout, ImageLayout.ColorAttachmentOptimal);
            commands.BeginRendering(new RenderPassInfo
            {
                RenderArea = new Rect(0, 0, 33, 33),
                ColorAttachments = [new ColorAttachmentInfo { Texture = target, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store }],
            });
            commands.BindGraphicsPipeline(pipeline);
            commands.SetViewport(new Viewport(0, 0, 33, 33, 0, 1));
            commands.SetScissor(new Rect(0, 0, 33, 33));
            commands.BindDescriptorSet(set, 2);
            commands.Draw(3);
            commands.EndRendering();
            commands.End();
            device.Submit(commands);
            layout = ImageLayout.ColorAttachmentOptimal;
            return Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(target, layout));
        }
        try
        {
            byte[] initial = Draw();
            object? debug = gpu.Rhi.GetType().GetField("_debug", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(gpu.Rhi);
            debug?.GetType().GetMethod("Dump")?.Invoke(debug, null);
            output.WriteLine($"{backend}: first pixel {string.Join(',', initial[..4])}; center {string.Join(',', initial[((16 * 33 + 16) * 4)..][..4])}");
            int center = (16 * 33 + 16) * 4;
            Assert.InRange(initial[center], (byte)62, (byte)66);
            Assert.InRange(initial[center + 2], (byte)189, (byte)193);
            int sample = resolution / 2;
            data.SetLayerWeight(sample, sample, 47, 1f);
            using TerrainWeightMap? replacement = compact ? new TerrainWeightMap(device, data, resolution, compact: true) : null;
            if (replacement is not null)
            {
                Assert.True(map.RequiresReplacement);
                Assert.True(replacement.IsCompact);
                set.WriteTexture(0, replacement.Texture);
            }
            else
                map.Update();
            byte[] painted = Draw();
            Assert.InRange(painted[center], (byte)0, (byte)2);
            Assert.InRange(painted[center + 2], (byte)253, (byte)255);
            Assert.Equal(initial[..4], painted[..4]);
            device.WaitIdle();
            output.WriteLine($"{backend}: 48 layers, weighted blend, layer 47 and local painting verified by GPU readback");
        }
        finally
        {
            device.WaitIdle();
            foreach (ITexture bank in banks)
                bank.Dispose();
        }
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX11)]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void HighResolutionPaintingUploadsLocalRegions(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        TerrainData data = new(33, 33);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        data.ResizeAlphamaps(2048, 2048);
        double resize = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        using TerrainWeightMap map = new(device, data, 2048);
        started = System.Diagnostics.Stopwatch.GetTimestamp();
        map.Update();
        device.FlushUploads();
        device.WaitIdle();
        double initial = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        float[,,] weights = new float[32, 32, data.WeightLayerCount];
        started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++)
        {
            float paint = (i + 1) / 100f;
            for (int z = 0; z < 32; z++)
            for (int x = 0; x < 32; x++)
            {
                weights[z, x, 0] = 1f - paint;
                weights[z, x, 1] = paint;
            }
            data.SetAlphamaps(1000, 1000, weights);
            map.Update();
            device.FlushUploads();
            device.WaitIdle();
        }
        double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        byte[] pixels = Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(map.Texture, ImageLayout.ShaderReadOnlyOptimal));
        int center = (1016 * 2048 + 1016) * 4;
        Assert.Equal((byte)0, pixels[center]);
        Assert.Equal((byte)255, pixels[center + 1]);
        Assert.Equal((byte)255, pixels[0]);
        Assert.Equal((byte)0, pixels[1]);
        output.WriteLine($"{backend}: alphamap resize {resize:F2} ms; initial 2048x2048 weight upload {initial:F2} ms; 100 updates of 32x32 weights {elapsed:F2} ms ({elapsed / 100:F3} ms/update), including CPU changes, staging, submission and GPU idle wait; changed and untouched pixels verified");
    }

    private static byte[] Solid(int size, byte red, byte green, byte blue)
    {
        byte[] pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = red;
            pixels[i + 1] = green;
            pixels[i + 2] = blue;
            pixels[i + 3] = 255;
        }
        return pixels;
    }

    private static ITexture Source(IDevice device, byte red, byte green, byte blue, bool compressed = false)
    {
        ITexture texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(8, 8), Format = compressed ? TextureFormat.BC7Unorm : TextureFormat.R8G8B8A8UNorm,
            MipLevels = compressed ? 4u : 1u,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
        byte[] pixels = Solid(8, red, green, blue);
        if (compressed)
        {
            BCnEncoder.Encoder.BcEncoder encoder = new(BCnEncoder.Shared.CompressionFormat.Bc7);
            encoder.OutputOptions.GenerateMipMaps = false;
            TextureSubresourceData[] mipmaps = Enumerable.Range(0, 4).Select(mip =>
            {
                int size = Math.Max(1, 8 >> mip);
                return new TextureSubresourceData
                {
                    MipLevel = (uint)mip,
                    ArrayLayer = 0,
                    Data = encoder.EncodeToRawBytes(Solid(size, red, green, blue), size, size,
                        BCnEncoder.Encoder.PixelFormat.Rgba32)[0],
                };
            }).ToArray();
            device.UploadTextureSubresources(texture, mipmaps);
        }
        else
            device.UploadTextureData(texture, pixels);
        return texture;
    }

    private sealed class GpuFixture : IDisposable
    {
        private readonly IPlatform _platform;
        private readonly string _temporary;
        public IRHI Rhi { get; }
        public SlangShaderCompiler Compiler { get; }
        public string ShaderPath { get; }
        public string ShaderDirectory { get; }

        public GpuFixture(GraphicsBackend backend)
        {
            ILogger log = new LoggerFactory(new MemoryLogSink()).CreateLogger("Terrain GPU test");
            Type platformType = typeof(PlatformModule).Assembly.GetType("Engine.Platform.GlfwPlatform", true)!;
            _platform = (IPlatform)Activator.CreateInstance(platformType, log)!;
            platformType.GetMethod("Initialize")!.Invoke(_platform, null);
            IWindow window = _platform.CreateWindow(new WindowDescription { Width = 64, Height = 64, Visible = false });
            Rhi = backend switch
            {
                GraphicsBackend.DirectX11 => new D3D11RHIFactory().Create(log),
                GraphicsBackend.DirectX12 => new D3D12RHIFactory().Create(log),
                _ => new VulkanRHIFactory().Create(log),
            };
            Rhi.Initialize(new RHIConfiguration { EnableValidation = true, VSync = false }, window.GetNativeWindow());
            _temporary = Path.Combine(Path.GetTempPath(), "TerrainGpuTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temporary);
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "Samples", "Editor", "Shaders")))
                root = root.Parent;
            ShaderDirectory = Path.Combine(root!.FullName, "Samples", "Editor", "Shaders");
            ShaderPath = Path.Combine(_temporary, "TerrainTest.slang");
            File.WriteAllText(ShaderPath, """
                import Common;
                #include "TerrainLayers.slang"
                struct Input
                {
                    float4 position : SV_Position;
                    float2 uv : TEXCOORD;
                };
                [shader("vertex")]
                Input vsMain(uint id : SV_VertexID)
                {
                    Input result;
                    result.uv = float2((id << 1u) & 2u, id & 2u);
                    result.position = float4(result.uv * 2.0 - 1.0, 0.0, 1.0);
                    return result;
                }
                [shader("fragment")]
                float4 psMain(Input input) : SV_Target
                {
                    return float4(sampleTerrain(float3(input.uv.x * 32.0, 0.0, input.uv.y * 32.0), float3(0.0, 1.0, 0.0)).albedo, 1.0);
                }
                """);
            Compiler = new SlangShaderCompiler(cacheDirectory: Path.Combine(_temporary, "Cache"), target: Rhi.Device.ShaderTarget);
        }

        public void Dispose()
        {
            Rhi.WaitIdle();
            Rhi.Dispose();
            _platform.Dispose();
            Directory.Delete(_temporary, true);
        }
    }
}
