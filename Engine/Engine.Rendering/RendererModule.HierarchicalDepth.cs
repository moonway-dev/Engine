using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    [StructLayout(LayoutKind.Sequential)]
    private struct OcclusionConstants
    {
        public Matrix4x4 Clip;
        public uint Width, Height, SourceOffset, TargetOffset;
        public uint SourceWidth, SourceHeight, Count, Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OcclusionBounds
    {
        public Vector4 Minimum, Maximum;
    }

    private sealed class OcclusionFrame : IDisposable
    {
        public required ITexture Depth;
        public required IBuffer Pyramid;
        public required IBuffer Bounds;
        public required IBuffer Arguments;
        public required Size2D Extent;
        public ImageLayout Layout;
        public Matrix4x4 Clip;
        public readonly Dictionary<RenderItem, uint> Lookup = [];
        public readonly List<RayTracingDrawItem> Occluders = [];
        public readonly List<(IDescriptorSet Set, uint X, uint Y)> Builds = [];
        public IDescriptorSet? Cull;
        public int Count;
        public void Dispose()
        {
            Depth.Dispose(); Pyramid.Dispose(); Bounds.Dispose(); Arguments.Dispose();
        }
    }

    private OcclusionFrame?[] _occlusionFrames = [];
    private IShaderProgram? _hiZBuildProgram, _hiZCullProgram;
    private IComputePipeline? _hiZBuildPipeline, _hiZCullPipeline;
    private IGraphicsPipeline? _occluderPipeline;
    public bool HierarchicalDepthEnabled { get; set; } = Environment.GetEnvironmentVariable("ENGINE_HIERARCHICAL_DEPTH") == "1";

    private void ResetHiZFrame()
    {
        if (_occlusionFrames.Length == 0) return;
        for (int view = 0; view < 2; view++)
            if (_occlusionFrames[_activeFrameSlot * 2 + view] is { } frame) frame.Cull = null;
    }

    private OcclusionFrame? OcclusionFor(bool gameView) => _occlusionFrames.Length == 0 ? null
        : _occlusionFrames[_activeFrameSlot * 2 + (gameView ? 1 : 0)];

    private void InitializeHiZ()
    {
        if (_hiZBuildPipeline is not null)
            return;
        _hiZBuildProgram = _device!.CreateShaderProgram(_compiler!.CompileProgram(Path.Combine(_shaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csBuild")]));
        _hiZCullProgram = _device.CreateShaderProgram(_compiler.CompileProgram(Path.Combine(_shaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csCull")],
            new Dictionary<string, string?> { ["HIZ_FLIP_Y"] = _rhi?.Backend == GraphicsBackend.DirectX12 ? "1" : "0" }));
        _hiZBuildPipeline = _device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZBuild", ShaderProgram = _hiZBuildProgram });
        _hiZCullPipeline = _device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZCull", ShaderProgram = _hiZCullProgram });
        _occluderPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "OccluderDepth", ShaderProgram = _shadowProgram!, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None,
            DepthTest = true, DepthWrite = true, ColorAttachmentFormats = [], DepthAttachmentFormat = TextureFormat.D32Float,
        });
        _occlusionFrames = new OcclusionFrame?[_frameSets.Length * 2];
    }

    private unsafe void PrepareHiZ(Camera camera, Size2D extent, IReadOnlyList<RayTracingDrawItem> draws, bool gameView)
    {
        if (!HierarchicalDepthEnabled || _device?.Features.SupportsCompute != true || !_device.Features.SupportsIndirectDraw
            || _compiler is null || _shadowProgram is null || draws.Count == 0
            || _rhi?.Backend is not (GraphicsBackend.DirectX12 or GraphicsBackend.Vulkan))
            return;
        InitializeHiZ();
        int slot = _activeFrameSlot * 2 + (gameView ? 1 : 0);
        OcclusionFrame? frame = _occlusionFrames[slot];
        if (frame is null || frame.Extent != extent || frame.Bounds.Size < (ulong)(draws.Count * Marshal.SizeOf<OcclusionBounds>()))
        {
            ulong pixels = 0;
            for (int w = extent.Width, h = extent.Height; ; w = (w + 1) / 2, h = (h + 1) / 2)
            {
                pixels += (ulong)w * (uint)h;
                if (w == 1 && h == 1) break;
            }
            List<IDisposable> created = [];
            try
            {
                ITexture depth = _device.CreateTexture(new TextureDescription
                {
                    Extent = extent, Format = TextureFormat.D32Float, Usage = TextureUsage.DepthAttachment | TextureUsage.Sampled,
                });
                created.Add(depth);
                IBuffer pyramid = _device.CreateBuffer(new BufferDescription { Size = pixels * sizeof(float), Usage = BufferUsage.Storage, ElementStride = sizeof(float), Memory = MemoryUsage.GpuOnly });
                created.Add(pyramid);
                IBuffer bounds = _device.CreateBuffer(new BufferDescription { Size = (ulong)(draws.Count * Marshal.SizeOf<OcclusionBounds>()), Usage = BufferUsage.Storage, ElementStride = (uint)Marshal.SizeOf<OcclusionBounds>(), Memory = MemoryUsage.CpuToGpu });
                created.Add(bounds);
                IBuffer arguments = _device.CreateBuffer(new BufferDescription { Size = (ulong)draws.Count * DrawIndexedIndirectArguments.SizeInBytes, Usage = BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.TransferDestination, ElementStride = sizeof(uint), Memory = MemoryUsage.GpuOnly });
                created.Add(arguments);
                frame?.Dispose();
                _occlusionFrames[slot] = frame = new OcclusionFrame { Depth = depth, Pyramid = pyramid, Bounds = bounds, Arguments = arguments, Extent = extent };
            }
            catch { foreach (IDisposable resource in created) resource.Dispose(); throw; }
        }
        frame.Lookup.Clear(); frame.Occluders.Clear(); frame.Builds.Clear(); frame.Cull = null;
        frame.Clip = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        List<OcclusionBounds> boxes = [];
        List<DrawIndexedIndirectArguments> argumentsData = [];
        Dictionary<(Mesh Mesh, Material Material), uint> groups = [];
        foreach (RayTracingDrawItem draw in draws)
        {
            RenderItem item = draw.Item;
            if (draw.Mesh.IsSkinned || IsTransparentMaterial(item.Material) || _terrainMaterialItems.ContainsKey(item) || VirtualGeometryDrawsFor(gameView, item, out _))
                continue;
            Vector3 padding = Vector3.One * VirtualGeometryBoundsExpansion(VirtualizedGeometry, item.Material);
            ShadowCasterBounds box = CascadedShadows.TransformBounds(draw.Mesh.BoundsMin - padding, draw.Mesh.BoundsMax + padding, item.ModelMatrix);
            uint index;
            if (MeshInstancingEnabled && groups.TryGetValue((draw.Mesh, item.Material), out index))
            {
                OcclusionBounds previous = boxes[(int)index];
                boxes[(int)index] = new OcclusionBounds { Minimum = new Vector4(Vector3.Min(previous.Minimum.XYZ, box.Minimum), 0), Maximum = new Vector4(Vector3.Max(previous.Maximum.XYZ, box.Maximum), 0) };
                var command = argumentsData[(int)index]; command.InstanceCount++; argumentsData[(int)index] = command;
            }
            else
            {
                index = (uint)boxes.Count;
                groups[(draw.Mesh, item.Material)] = index;
                boxes.Add(new OcclusionBounds { Minimum = new Vector4(box.Minimum, 0), Maximum = new Vector4(box.Maximum, 0) });
                argumentsData.Add(new DrawIndexedIndirectArguments { IndexCount = draw.Mesh.IndexCount, InstanceCount = 1 });
            }
            frame.Lookup[item] = index;
            if (!draw.Mesh.IsSkinned && VirtualGeometryBoundsExpansion(VirtualizedGeometry, item.Material) <= 0f)
                frame.Occluders.Add(draw);
        }
        frame.Count = boxes.Count;
        if (frame.Count == 0) return;
        IntPtr mapped = frame.Bounds.Map();
        try { MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(boxes)).CopyTo(new Span<byte>((void*)mapped, boxes.Count * Marshal.SizeOf<OcclusionBounds>())); }
        finally { frame.Bounds.Unmap(); }
        _device.UploadBufferData(frame.Arguments, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(argumentsData)));
        uint source = uint.MaxValue, target = 0, sourceWidth = (uint)extent.Width, sourceHeight = (uint)extent.Height;
        for (uint width = (uint)extent.Width, height = (uint)extent.Height; ; width = (width + 1) / 2, height = (height + 1) / 2)
        {
            OcclusionConstants data = new() { Width = width, Height = height, SourceOffset = source, TargetOffset = target, SourceWidth = sourceWidth, SourceHeight = sourceHeight };
            FrameAllocation allocation = _uniformRing!.Allocate(Marshal.SizeOf<OcclusionConstants>());
            _uniformRing.Write(allocation, StructuredSpan(in data));
            IDescriptorSet set = _hiZBuildProgram!.CreateDescriptorSet(0);
            set.WriteUniformBuffer(0, _uniformRing.Buffer, allocation.Offset, (ulong)Marshal.SizeOf<OcclusionConstants>());
            set.WriteTexture(1, frame.Depth); set.WriteStorageBuffer(2, frame.Pyramid);
            _frameSets[_activeFrameSlot].Add(set); frame.Builds.Add((set, (width + 7) / 8, (height + 7) / 8));
            if (width == 1 && height == 1) break;
            source = target; target += width * height; sourceWidth = width; sourceHeight = height;
        }
        OcclusionConstants cull = new() { Clip = frame.Clip, Width = (uint)extent.Width, Height = (uint)extent.Height, Count = (uint)frame.Count };
        FrameAllocation cullAllocation = _uniformRing!.Allocate(Marshal.SizeOf<OcclusionConstants>());
        _uniformRing.Write(cullAllocation, StructuredSpan(in cull));
        frame.Cull = _hiZCullProgram!.CreateDescriptorSet(0);
        frame.Cull.WriteUniformBuffer(0, _uniformRing.Buffer, cullAllocation.Offset, (ulong)Marshal.SizeOf<OcclusionConstants>());
        frame.Cull.WriteStorageBuffer(2, frame.Pyramid); frame.Cull.WriteStorageBuffer(3, frame.Bounds); frame.Cull.WriteStorageBuffer(4, frame.Arguments);
        _frameSets[_activeFrameSlot].Add(frame.Cull);
    }

    private void ExecuteHiZ(ICommandBuffer commands, bool gameView)
    {
        OcclusionFrame? frame = OcclusionFor(gameView);
        if (!HierarchicalDepthEnabled || frame?.Cull is null) return;
        commands.ImageBarrier(frame.Depth, frame.Layout, ImageLayout.DepthStencilAttachmentOptimal);
        frame.Layout = ImageLayout.DepthStencilReadOnlyOptimal;
        commands.BeginRendering(new RenderPassInfo
        {
            RenderArea = new Rect(0, 0, frame.Extent.Width, frame.Extent.Height), ColorAttachments = [],
            DepthAttachment = new DepthAttachmentInfo { Texture = frame.Depth, Layout = ImageLayout.DepthStencilAttachmentOptimal, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearDepth = 1f },
        });
        commands.BindGraphicsPipeline(_occluderPipeline!);
        commands.SetViewport(new Viewport(0, 0, frame.Extent.Width, frame.Extent.Height, 0, 1));
        commands.SetScissor(new Rect(0, 0, frame.Extent.Width, frame.Extent.Height));
        foreach (RayTracingDrawItem draw in frame.Occluders)
        {
            ShadowModelConstants model = new() { ModelViewProjection = frame.Clip * draw.Item.ModelMatrix };
            commands.PushConstants(StructuredSpan(in model), _shadowPushStages);
            draw.Mesh.Draw(commands);
        }
        commands.EndRendering();
        commands.ImageBarrier(frame.Depth, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.DepthStencilReadOnlyOptimal);
        commands.BufferBarrier(frame.Pyramid, frame.Pyramid.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        commands.BindComputePipeline(_hiZBuildPipeline!);
        foreach (var build in frame.Builds)
        {
            commands.BindDescriptorSet(build.Set, 0); commands.Dispatch(build.X, build.Y);
            commands.BufferBarrier(frame.Pyramid, frame.Pyramid.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite);
        }
        commands.BufferBarrier(frame.Arguments, frame.Arguments.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        commands.BufferBarrier(frame.Bounds, frame.Bounds.Size, PipelineStages.Host, ResourceAccess.HostWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead);
        commands.BindComputePipeline(_hiZCullPipeline!); commands.BindDescriptorSet(frame.Cull, 0); commands.Dispatch(((uint)frame.Count + 63) / 64);
        commands.BufferBarrier(frame.Arguments, frame.Arguments.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite, PipelineStages.DrawIndirect, ResourceAccess.IndirectRead);
    }

    private bool DrawWithOcclusion(ICommandBuffer commands, RenderItem item, Mesh mesh, bool gameView)
    {
        OcclusionFrame? frame = OcclusionFor(gameView);
        if (!HierarchicalDepthEnabled || frame?.Cull is null || !frame.Lookup.TryGetValue(item, out uint index)) return false;
        commands.BindVertexBuffer(0, mesh.VertexBuffer); commands.BindIndexBuffer(mesh.IndexBuffer, IndexType.UInt32);
        commands.DrawIndexedIndirect(frame.Arguments, (ulong)index * DrawIndexedIndirectArguments.SizeInBytes);
        return true;
    }

    private void DisposeHiZ()
    {
        foreach (OcclusionFrame? frame in _occlusionFrames) frame?.Dispose();
        _occlusionFrames = [];
        _occluderPipeline?.Dispose(); _hiZBuildPipeline?.Dispose(); _hiZCullPipeline?.Dispose();
        _hiZBuildProgram?.Dispose(); _hiZCullProgram?.Dispose();
    }
}
