using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using System.Runtime.InteropServices;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed partial class TerrainGpuTests
{
    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void HiZIndirectFramesMatchRasterWithWallsDoorwaysAndMovingCameras(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        string path = Path.Combine(Path.GetDirectoryName(gpu.ShaderPath)!, "OcclusionFrame.slang");
        File.WriteAllText(path, """
            import Common;
            [[vk::push_constant]] ModelConstants transforms;
            struct Output { float4 position : SV_Position; float3 color : COLOR; };
            [shader("vertex")]
            Output vsMain(VertexInput input)
            {
                Output result;
                result.position = mul(transforms.model, float4(input.position, 1));
                result.color = input.normal;
                return result;
            }
            [shader("fragment")]
            float4 psMain(Output input) : SV_Target { return float4(input.color, 1); }
            """);
        using IShaderProgram raster = device.CreateShaderProgram(gpu.Compiler.CompileProgram(path, [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], options: new() { IncludeDirectories = [gpu.ShaderDirectory] }));
        using IShaderProgram shadow = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "Shadow.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
        using IGraphicsPipeline rasterPipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription { Name = "HiZFrameColor", ShaderProgram = raster, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None, DepthTest = true, DepthWrite = true, DepthAttachmentFormat = TextureFormat.D32Float, ColorAttachmentFormats = [TextureFormat.R8G8B8A8UNorm] });
        using IGraphicsPipeline shadowPipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription { Name = "HiZFrameDepth", ShaderProgram = shadow, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None, DepthTest = true, DepthWrite = true, DepthAttachmentFormat = TextureFormat.D32Float, ColorAttachmentFormats = [] });
        using IShaderProgram buildProgram = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csBuild")]));
        using IShaderProgram cullProgram = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csCull")], new Dictionary<string, string?> { ["HIZ_FLIP_Y"] = backend == GraphicsBackend.DirectX12 ? "1" : "0" }));
        using IComputePipeline buildPipeline = device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZFrameBuild", ShaderProgram = buildProgram });
        using IComputePipeline cullPipeline = device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZFrameCull", ShaderProgram = cullProgram });
        const int width = 127, height = 73;
        int pixels = 0;
        for (int w = width, h = height; ; w = (w + 1) / 2, h = (h + 1) / 2) { pixels += w * h; if (w == 1 && h == 1) break; }
        int culled = 0;
        using IBuffer indices = Upload<uint>(device, [0u, 1u, 2u, 2u, 3u, 0u], BufferUsage.Index);
        for (int layout = 0; layout < 3; layout++)
        for (int frame = 0; frame < 8; frame++)
        {
            List<(Vector3 Center, Vector2 HalfSize)> quads = layout switch
            {
                0 => [(new Vector3(0, 0, -5), new Vector2(2, 2))],
                1 => [(new Vector3(-1.6f, 0, -5), new Vector2(1, 2)), (new Vector3(1.6f, 0, -5), new Vector2(1, 2)), (new Vector3(0, 1.7f, -5), new Vector2(0.6f, 0.3f))],
                _ => Enumerable.Range(0, 5).Select(i => (new Vector3((i - 2) * 0.8f, 0, -5), new Vector2(0.2f, 2))).ToList(),
            };
            quads.Add((new Vector3(0, 0, -8), new Vector2(1.3f, 1.3f)));
            quads.Add((new Vector3(-0.8f, -0.5f, -8), new Vector2(0.12f, 0.12f)));
            quads.Add((new Vector3(0.8f + frame * 0.02f, 0.1f, -3), new Vector2(0.15f, 0.2f)));
            quads.Add((new Vector3(-0.1f, 0, 0.1f), new Vector2(0.02f, 0.02f)));
            Camera camera = new() { Position = new Vector3((frame - 3.5f) * 0.12f, (frame - 3.5f) * 0.06f, 0), AspectRatio = (float)width / height, NearPlane = 0.1f };
            camera.LookAt(new Vector3(0, 0, -6));
            Matrix4x4 clip = camera.ViewProjection;
            Vertex[] vertices = quads.SelectMany((q, i) => new[] { new Vector3(-q.HalfSize.X, -q.HalfSize.Y, 0), new Vector3(q.HalfSize.X, -q.HalfSize.Y, 0), new Vector3(q.HalfSize.X, q.HalfSize.Y, 0), new Vector3(-q.HalfSize.X, q.HalfSize.Y, 0) }.Select(p => new Vertex { Position = p + q.Center, Normal = new Vector3((i + 1f) / (quads.Count + 1), 0.7f, 0.2f), Tangent = new Vector4(1, 0, 0, 1) })).ToArray();
            TestBounds[] boxes = quads.Select(q => new TestBounds { Minimum = new Vector4(q.Center - new Vector3(q.HalfSize.X, q.HalfSize.Y, 0.001f), 0), Maximum = new Vector4(q.Center + new Vector3(q.HalfSize.X, q.HalfSize.Y, 0.001f), 0) }).ToArray();
            using IBuffer vertex = Upload<Vertex>(device, vertices, BufferUsage.Vertex);
            using IBuffer bounds = Upload<TestBounds>(device, boxes);
            using IBuffer args = Upload<DrawIndexedIndirectArguments>(device, Enumerable.Range(0, quads.Count).Select(i => new DrawIndexedIndirectArguments { IndexCount = 6, InstanceCount = 1, VertexOffset = i * 4 }).ToArray(), BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.TransferSource);
            using IBuffer pyramid = device.CreateBuffer(new BufferDescription { Size = (ulong)pixels * 4, ElementStride = 4, Usage = BufferUsage.Storage });
            using ITexture depth = device.CreateTexture(new TextureDescription { Extent = new Size2D(width, height), Format = TextureFormat.D32Float, Usage = TextureUsage.DepthAttachment | TextureUsage.Sampled });
            List<IDisposable> temporary = [];
            try
            {
                using ICommandBuffer commands = device.CreateCommandBuffer(); commands.Begin(); commands.ImageBarrier(depth, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal);
                commands.BeginRendering(new RenderPassInfo { RenderArea = new Rect(0, 0, width, height), ColorAttachments = [], DepthAttachment = new DepthAttachmentInfo { Texture = depth, Layout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearDepth = 1 } });
                commands.BindGraphicsPipeline(shadowPipeline); commands.SetViewport(new Viewport(0, 0, width, height, 0, 1)); commands.SetScissor(new Rect(0, 0, width, height)); commands.BindVertexBuffer(0, vertex); commands.BindIndexBuffer(indices, IndexType.UInt32);
                ShadowModelConstants shadowConstants = new() { ModelViewProjection = clip };
                commands.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in shadowConstants, 1)), shadow.Reflection.PushConstants[0].Stages);
                for (int i = 0; i < quads.Count; i++) commands.DrawIndexed(6, 1, 0, i * 4);
                commands.EndRendering(); commands.ImageBarrier(depth, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.DepthStencilReadOnlyOptimal); commands.BindComputePipeline(buildPipeline);
                uint source = uint.MaxValue, target = 0, sw = width, sh = height;
                for (uint w = width, h = height; ; w = (w + 1) / 2, h = (h + 1) / 2)
                {
                    IBuffer uniform = Upload<HiZData>(device, [new HiZData { Width = w, Height = h, Source = source, Target = target, SourceWidth = sw, SourceHeight = sh }], BufferUsage.Uniform); temporary.Add(uniform);
                    IDescriptorSet set = buildProgram.CreateDescriptorSet(0); temporary.Add(set); set.WriteUniformBuffer(0, uniform); set.WriteTexture(1, depth); set.WriteStorageBuffer(2, pyramid);
                    commands.BindDescriptorSet(set, 0); commands.Dispatch((w + 7) / 8, (h + 7) / 8); commands.BufferBarrier(pyramid, pyramid.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite);
                    if (w == 1 && h == 1) break;
                    source = target; target += w * h; sw = w; sh = h;
                }
                using IBuffer cullData = Upload<HiZData>(device, [new HiZData { Clip = clip, Width = width, Height = height, Count = (uint)quads.Count }], BufferUsage.Uniform);
                using IDescriptorSet cullSet = cullProgram.CreateDescriptorSet(0); cullSet.WriteUniformBuffer(0, cullData); cullSet.WriteStorageBuffer(2, pyramid); cullSet.WriteStorageBuffer(3, bounds); cullSet.WriteStorageBuffer(4, args);
                commands.BufferBarrier(args, args.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite);
                commands.BindComputePipeline(cullPipeline); commands.BindDescriptorSet(cullSet, 0); commands.Dispatch(1); commands.BufferBarrier(args, args.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite, PipelineStages.DrawIndirect, ResourceAccess.IndirectRead);
                commands.End(); device.Submit(commands); device.WaitIdle();
                var selected = ReadBuffer<DrawIndexedIndirectArguments>(device, args, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
                culled += selected.Count(a => a.InstanceCount == 0);
                byte[] Render(bool indirect)
                {
                    using ITexture color = device.CreateTexture(new TextureDescription { Extent = new Size2D(width, height), Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource });
                    using ITexture z = device.CreateTexture(new TextureDescription { Extent = new Size2D(width, height), Format = TextureFormat.D32Float, Usage = TextureUsage.DepthAttachment });
                    using ICommandBuffer draw = device.CreateCommandBuffer(); draw.Begin(); draw.ImageBarrier(color, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal); draw.ImageBarrier(z, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal);
                    draw.BeginRendering(new RenderPassInfo { RenderArea = new Rect(0, 0, width, height), ColorAttachments = [new ColorAttachmentInfo { Texture = color, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store }], DepthAttachment = new DepthAttachmentInfo { Texture = z, Layout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearDepth = 1 } });
                    draw.BindGraphicsPipeline(rasterPipeline); draw.SetViewport(new Viewport(0, 0, width, height, 0, 1)); draw.SetScissor(new Rect(0, 0, width, height)); draw.BindVertexBuffer(0, vertex); draw.BindIndexBuffer(indices, IndexType.UInt32);
                    ModelConstants model = ModelConstants.FromModel(clip); draw.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in model, 1)), raster.Reflection.PushConstants[0].Stages);
                    for (int i = 0; i < quads.Count; i++) { if (indirect) draw.DrawIndexedIndirect(args, (ulong)i * DrawIndexedIndirectArguments.SizeInBytes); else draw.DrawIndexed(6, 1, 0, i * 4); }
                    draw.EndRendering(); draw.End(); device.Submit(draw); device.WaitIdle();
                    return Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(color, ImageLayout.ColorAttachmentOptimal));
                }
                Assert.Equal(Render(false), Render(true));
            }
            finally { device.WaitIdle(); for (int i = temporary.Count - 1; i >= 0; i--) temporary[i].Dispose(); }
        }
        Assert.True(culled > 0);
        output.WriteLine($"{backend}: 24 full Hi-Z on/off frames match pixel-for-pixel across solid walls, doorways, narrow occluders, camera and object motion; {culled} draws culled.");
    }
}
