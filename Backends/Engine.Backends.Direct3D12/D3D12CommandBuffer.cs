using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using DxViewport = Silk.NET.Direct3D12.Viewport;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12CommandBuffer : ICommandBuffer
{
    private readonly D3D12Device _device;
    private readonly ComPtr<ID3D12GraphicsCommandList> _list;
    private readonly ComPtr<ID3D12CommandAllocator> _allocator;
    private readonly Dictionary<uint, (D3D12Buffer Buffer, ulong Offset)> _vertexBuffers = [];
    private readonly List<(D3D12Texture Source, D3D12Texture Destination)> _pendingResolves = [];
    private D3D12GraphicsPipeline? _graphicsPipeline;
    private D3D12ComputePipeline? _computePipeline;
    private D3D12RayTracingPipeline? _rayTracingPipeline;
    private ComPtr<ID3D12GraphicsCommandList4> _list4;
    private DxViewport _viewport;
    private Rect _scissor;
    private Rect _renderArea;
    private ulong _submittedFence;
    private bool _disposed;

    public D3D12CommandBuffer(D3D12Device device, ComPtr<ID3D12GraphicsCommandList> list, ComPtr<ID3D12CommandAllocator> allocator)
    {
        _device = device;
        _list = list;
        _allocator = allocator;
    }

    public ComPtr<ID3D12GraphicsCommandList> List => _list;

    internal D3D12Timestamps? Timestamps { get; set; }

    private readonly List<(ComPtr<ID3D12Resource> Buffer, nint Pointer, ulong Capacity)> _pushBuffers = [];
    private int _pushPage;
    private ulong _pushOffset;
    private bool _heapsSet;
    private bool _open;
    private bool _rendering;
    private const ulong PushCapacity = 256 * 1024;

    internal bool CanRecordTemporal => _open && !_rendering;

    internal void RestoreAfterTemporal()
    {
        _graphicsPipeline = null;
        _computePipeline = null;
        _rayTracingPipeline = null;
        _heapsSet = false;
        EnsureDescriptorHeaps();
    }

    internal void Reset()
    {
        Timestamps?.Reset();
        _pushPage = 0;
        _pushOffset = 0;
        _rendering = false;
        _heapsSet = false;
        _vertexBuffers.Clear();
        _graphicsPipeline = null;
        _computePipeline = null;
        _rayTracingPipeline = null;
        _pendingResolves.Clear();
    }

    internal void MarkSubmitted(ulong fence) => _submittedFence = fence;

    internal void Close()
    {
        if (!_open)
            return;
        Timestamps?.Resolve(_list);
        D3D12Map.Throw(_list.Close(), "Close command list");
        _open = false;
    }

    private void EnsureDescriptorHeaps()
    {
        if (_heapsSet)
            return;
        ID3D12DescriptorHeap** heaps = stackalloc ID3D12DescriptorHeap*[2];
        heaps[0] = _device.Descriptors.ResourceHeap.Handle;
        heaps[1] = _device.Descriptors.SamplerHeap.Handle;
        _list.SetDescriptorHeaps(2, heaps);
        _heapsSet = true;
    }

    internal void ResetForFrame()
    {
        if (_open)
            return;
        D3D12Map.Throw(_allocator.Reset(), "Reset command allocator");
        D3D12Map.Throw(_list.Reset(_allocator, default(ComPtr<ID3D12PipelineState>)), "Reset command list");
        _open = true;
        Reset();
    }

    internal void ReleaseRecordedReferences()
    {
        Close();
        D3D12Map.Throw(_allocator.Reset(), "Reset command allocator (release)");
        D3D12Map.Throw(_list.Reset(_allocator, default(ComPtr<ID3D12PipelineState>)), "Reset command list (release)");
        _open = true;
        Reset();
    }

    internal void TransitionToPresent(D3D12Texture texture) => Transition(texture, ResourceStates.Present);

    internal void CopyTextureToBuffer(D3D12Texture texture, ComPtr<ID3D12Resource> buffer, Size2D extent, uint rowPitch)
    {
        Transition(texture, ResourceStates.CopySource);
        TextureCopyLocation destination = new()
        {
            PResource = buffer.Handle,
            Type = TextureCopyType.PlacedFootprint,
            Anonymous = new TextureCopyLocationUnion
            {
                PlacedFootprint = new PlacedSubresourceFootprint
                {
                    Offset = 0,
                    Footprint = new SubresourceFootprint
                    {
                        Format = D3D12Map.Format(texture.Format),
                        Width = (uint)extent.Width,
                        Height = (uint)extent.Height,
                        Depth = 1,
                        RowPitch = rowPitch,
                    },
                },
            },
        };
        TextureCopyLocation source = new()
        {
            PResource = texture.Resource.Handle,
            Type = TextureCopyType.SubresourceIndex,
            Anonymous = new TextureCopyLocationUnion { SubresourceIndex = 0 },
        };
        _list.CopyTextureRegion(ref destination, 0, 0, 0, ref source, (Box*)null);
    }

    public void Begin()
    {
        if (_open)
            return;
        D3D12Map.Throw(_allocator.Reset(), "Reset command allocator (begin)");
        D3D12Map.Throw(_list.Reset(_allocator, default(ComPtr<ID3D12PipelineState>)), "Reset command list (begin)");
        _open = true;
        Reset();
    }

    public void End() => Close();

    public void BeginRendering(in RenderPassInfo info)
    {
        _renderArea = info.RenderArea;
        int colorCount = info.ColorAttachments.Length;
        CpuDescriptorHandle* handles = stackalloc CpuDescriptorHandle[Math.Max(1, colorCount)];
        List<D3D12Texture> textures = [];
        for (int index = 0; index < colorCount; index++)
        {
            D3D12Texture texture = (D3D12Texture)info.ColorAttachments[index].Texture;
            Transition(texture, ResourceStates.RenderTarget);
            handles[index] = texture.RenderTargetView ?? throw new D3D12Exception("Color attachment has no render target view.");
            textures.Add(texture);
        }
        CpuDescriptorHandle depth = default;
        bool hasDepth = false;
        if (info.DepthAttachment is { } depthAttachment)
        {
            D3D12Texture texture = (D3D12Texture)depthAttachment.Texture;
            Transition(texture, ResourceStates.DepthWrite);
            depth = texture.DepthStencilView ?? throw new D3D12Exception("Depth attachment has no depth stencil view.");
            hasDepth = true;
        }
        if (colorCount == 1)
        {
            CpuDescriptorHandle single = handles[0];
            if (hasDepth)
                _list.OMSetRenderTargets(1, ref single, new Bool32(true), ref depth);
            else
                _list.OMSetRenderTargets(1, ref single, new Bool32(true), (CpuDescriptorHandle*)null);
        }
        else if (hasDepth)
        {
            _list.OMSetRenderTargets((uint)colorCount, handles, new Bool32(false), &depth);
        }
        else
        {
            _list.OMSetRenderTargets((uint)colorCount, handles, new Bool32(false), (CpuDescriptorHandle*)null);
        }
        ApplyViewport(info.RenderArea.X, info.RenderArea.Y, info.RenderArea.Width, info.RenderArea.Height, 0f, 1f);
        Box2D<int> scissor = new(
            (int)info.RenderArea.X,
            (int)info.RenderArea.Y,
            (int)(info.RenderArea.X + info.RenderArea.Width),
            (int)(info.RenderArea.Y + info.RenderArea.Height));
        _list.RSSetScissorRects(1, ref scissor);
        _scissor = info.RenderArea;
        float* color = stackalloc float[4];
        for (int index = 0; index < colorCount; index++)
        {
            ColorAttachmentInfo attachment = info.ColorAttachments[index];
            if (attachment.ResolveTexture is D3D12Texture resolveTarget && attachment.Texture is D3D12Texture resolveSource)
                _pendingResolves.Add((resolveSource, resolveTarget));
            if (attachment.LoadOp == AttachmentLoadOp.Clear && attachment.Texture is D3D12Texture texture && texture.RenderTargetView is { } view)
            {
                color[0] = attachment.ClearColor.X;
                color[1] = attachment.ClearColor.Y;
                color[2] = attachment.ClearColor.Z;
                color[3] = attachment.ClearColor.W;
                _list.ClearRenderTargetView(view, color, 0, (Box2D<int>*)null);
            }
        }
        if (info.DepthAttachment is { } clearDepth && clearDepth.LoadOp == AttachmentLoadOp.Clear && clearDepth.Texture is D3D12Texture depthTexture && depthTexture.DepthStencilView is { } depthView)
        {
            ClearFlags flags = D3D12Map.HasStencil(depthTexture.Format) ? ClearFlags.Depth | ClearFlags.Stencil : ClearFlags.Depth;
            _list.ClearDepthStencilView(depthView, flags, clearDepth.ClearDepth, (byte)clearDepth.ClearStencil, 0, (Box2D<int>*)null);
        }
        if (info.DepthAttachment is { ResolveTexture: D3D12Texture resolvedDepth, Texture: D3D12Texture depthSource })
            _pendingResolves.Add((depthSource, resolvedDepth));
        _rendering = true;
    }

    public void EndRendering()
    {
        _rendering = false;
        foreach ((D3D12Texture source, D3D12Texture destination) in _pendingResolves)
        {
            Transition(source, ResourceStates.ResolveSource);
            Transition(destination, ResourceStates.ResolveDest);
            _list.ResolveSubresource(destination.Resource, 0, source.Resource, 0, ResolveFormat(destination));
        }
        _pendingResolves.Clear();
    }

    private static Silk.NET.DXGI.Format ResolveFormat(D3D12Texture destination) => D3D12Map.IsDepthFormat(destination.Format)
        ? D3D12Map.ShaderResourceFormat(destination.Format)
        : D3D12Map.Format(destination.Format);

    public void BeginTimestamp(string name) => Timestamps?.Begin(_list, name);

    public void EndTimestamp() => Timestamps?.End(_list);

    public void SetViewport(in Engine.RHI.Viewport viewport) =>
        ApplyViewport(viewport.X, viewport.Y, viewport.Width, viewport.Height, viewport.MinDepth, viewport.MaxDepth);

    private void ApplyViewport(float x, float y, float width, float height, float minDepth, float maxDepth)
    {
        DxViewport value = new(x, y + height, width, -height, minDepth, maxDepth);
        _viewport = value;
        _list.RSSetViewports(1, ref value);
    }

    public void SetScissor(in Rect scissor)
    {
        _scissor = scissor;
        Box2D<int> box = new(
            (int)scissor.X,
            (int)scissor.Y,
            (int)(scissor.X + scissor.Width),
            (int)(scissor.Y + scissor.Height));
        _list.RSSetScissorRects(1, ref box);
    }

    public void BindGraphicsPipeline(IGraphicsPipeline pipeline)
    {
        _graphicsPipeline = (D3D12GraphicsPipeline)pipeline;
        _computePipeline = null;
        _rayTracingPipeline = null;
        _list.SetPipelineState(_graphicsPipeline.Pipeline);
        _list.IASetPrimitiveTopology(_graphicsPipeline.Topology);
        _list.SetGraphicsRootSignature(_graphicsPipeline.Program.RootSignature);
    }

    public void BindComputePipeline(IComputePipeline pipeline)
    {
        _computePipeline = (D3D12ComputePipeline)pipeline;
        _graphicsPipeline = null;
        _rayTracingPipeline = null;
        _list.SetPipelineState(_computePipeline.Pipeline);
        _list.SetComputeRootSignature(_computePipeline.Program.RootSignature);
    }

    internal ComPtr<ID3D12GraphicsCommandList4> List4
    {
        get
        {
            if (_list4.Handle is null)
            {
                _list4 = D3D12RayTracingOperations.QueryInterface<ID3D12GraphicsCommandList4>(_list.Handle, typeof(ID3D12GraphicsCommandList4).GUID);
                if (_list4.Handle is null)
                    throw new NotSupportedException("Ray tracing command lists are unavailable on this device.");
            }
            return _list4;
        }
    }

    public void BindRayTracingPipeline(IRayTracingPipeline pipeline)
    {
        if (pipeline is not D3D12RayTracingPipeline d3d12)
            throw new D3D12Exception("Ray tracing pipeline was created by another backend.");
        _graphicsPipeline = null;
        _computePipeline = null;
        _rayTracingPipeline = d3d12;
        List4.SetPipelineState1(d3d12.StateObject.Handle);
        _list.SetComputeRootSignature(((D3D12ShaderProgram)d3d12.ShaderProgram).RootSignature.Handle);
    }

    public void BuildAccelerationStructure(IAccelerationStructure destination, AccelerationStructureBuildDescription description,
        IBuffer scratch, ulong scratchOffset = 0, bool update = false)
    {
        if (destination is not D3D12AccelerationStructure d3d12Destination)
            throw new D3D12Exception("Acceleration structure was created by another backend.");
        if (scratch is not D3D12Buffer d3d12Scratch)
            throw new D3D12Exception("Scratch buffer was created by another backend.");
        ArgumentNullException.ThrowIfNull(description);
        RayTracingValidation.ValidateBuild(description, _device.Features.RayTracing);
        if (update)
            RayTracingValidation.ValidateUpdate(d3d12Destination.BuildDescription
                ?? throw new D3D12Exception("Acceleration structure update requires a completed build."), description);
        if (description.Type != d3d12Destination.Type)
            throw new D3D12Exception("Build description type does not match the acceleration structure.");
        if (d3d12Scratch.DeviceAddress == 0 || !d3d12Scratch.Usage.HasFlag(BufferUsage.Storage))
            throw new D3D12Exception("Acceleration structure scratch requires a storage buffer with a device address.");
        ulong scratchAddress = d3d12Scratch.DeviceAddress + scratchOffset;
        if (scratchAddress % D3D12RayTracingOperations.Limits.MinScratchAlignment != 0)
            throw new D3D12Exception($"Acceleration structure scratch address must be aligned to {D3D12RayTracingOperations.Limits.MinScratchAlignment} bytes.");

        RaytracingGeometryDesc[] geometries = description.Type == AccelerationStructureType.BottomLevel
            ? D3D12RayTracingOperations.CreateGeometryDescs(description)
            : [];
        List<D3D12Buffer> inputs = [];
        foreach (AccelerationStructureGeometry geometry in description.Geometries)
        {
            switch (geometry)
            {
                case TriangleGeometry triangles:
                    inputs.Add((D3D12Buffer)triangles.VertexBuffer);
                    if (triangles.IndexBuffer is not null)
                        inputs.Add((D3D12Buffer)triangles.IndexBuffer);
                    break;
                case AabbGeometry aabbs:
                    inputs.Add((D3D12Buffer)aabbs.Buffer);
                    break;
                case InstanceGeometry instances:
                    inputs.Add((D3D12Buffer)instances.Buffer);
                    break;
            }
        }
        List<(D3D12Buffer Buffer, ResourceStates State)> savedStates = [];
        foreach (D3D12Buffer input in inputs.Distinct())
        {
            savedStates.Add((input, input.State));
            Transition(input, ResourceStates.NonPixelShaderResource);
        }
        Transition(d3d12Scratch, ResourceStates.UnorderedAccess);
        fixed (RaytracingGeometryDesc* geometryPointer = geometries)
        {
            BuildRaytracingAccelerationStructureInputs inputs12 = D3D12RayTracingOperations.CreateInputs(description, geometryPointer);
            inputs12.Flags = D3D12RayTracingOperations.ToBuildFlags(description.Flags, update);
            BuildRaytracingAccelerationStructureDesc build = new()
            {
                DestAccelerationStructureData = d3d12Destination.DeviceAddress,
                Inputs = inputs12,
                SourceAccelerationStructureData = update ? d3d12Destination.DeviceAddress : 0,
                ScratchAccelerationStructureData = scratchAddress,
            };
            List4.BuildRaytracingAccelerationStructure(&build, 0, (RaytracingAccelerationStructurePostbuildInfoDesc*)null);
        }
        foreach ((D3D12Buffer buffer, ResourceStates state) in savedStates)
            Transition(buffer, state);
        ResourceBarrier accelerationBarrier = new()
        {
            Type = ResourceBarrierType.Uav,
            Anonymous = new ResourceBarrierUnion
            {
                UAV = new ResourceUavBarrier { PResource = d3d12Destination.Resource.Handle },
            },
        };
        _list.ResourceBarrier(1, ref accelerationBarrier);
        d3d12Destination.IsBuilt = true;
        d3d12Destination.BuildDescription = description;
    }

    public void TraceRays(ShaderBindingTable table, uint width, uint height = 1, uint depth = 1)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Buffer is D3D12Buffer shaderBindingTable)
            Transition(shaderBindingTable, ResourceStates.NonPixelShaderResource);
        DispatchRaysDesc desc = new()
        {
            RayGenerationShaderRecord = new GpuVirtualAddressRange
            {
                StartAddress = table.RayGeneration.DeviceAddress,
                SizeInBytes = table.RayGeneration.Size,
            },
            MissShaderTable = Region(table.Miss, table.Miss.DeviceAddress != 0),
            HitGroupTable = Region(table.Hit, table.Hit.DeviceAddress != 0),
            CallableShaderTable = Region(table.Callable, table.Callable.DeviceAddress != 0),
            Width = width,
            Height = height,
            Depth = depth,
        };
        List4.DispatchRays(&desc);
    }

    private static GpuVirtualAddressRangeAndStride Region(ShaderBindingRegion region, bool present) => present
        ? new GpuVirtualAddressRangeAndStride
        {
            StartAddress = region.DeviceAddress,
            SizeInBytes = region.Size,
            StrideInBytes = region.Stride,
        }
        : default;

    public void BindDescriptorSet(IDescriptorSet set, uint setIndex, ReadOnlySpan<uint> dynamicOffsets = default)
    {
        EnsureDescriptorHeaps();
        if (set is not D3D12DescriptorSet d3d12)
            throw new D3D12Exception("Descriptor set was created by another backend.");
        bool computePath = _rayTracingPipeline is not null || _computePipeline is not null && _graphicsPipeline is null;
        ResourceStates sampledState = ResourceStates.NonPixelShaderResource;
        if (!computePath)
            sampledState |= ResourceStates.PixelShaderResource;
        foreach (D3D12Texture sampled in d3d12.SampledImages)
            Transition(sampled, sampledState);
        foreach (D3D12Buffer uniform in d3d12.UniformBuffers)
            Transition(uniform, ResourceStates.VertexAndConstantBuffer);
        foreach (D3D12Buffer shaderRead in d3d12.ShaderReadBuffers)
            Transition(shaderRead, sampledState);
        foreach (D3D12Buffer storage in d3d12.StorageBuffers)
            Transition(storage, ResourceStates.UnorderedAccess);
        foreach (D3D12Texture storage in d3d12.StorageImages)
            Transition(storage, ResourceStates.UnorderedAccess);
        if (d3d12.ResourceRootIndex >= 0 && d3d12.ResourceStart >= 0)
        {
            GpuDescriptorHandle handle = _device.Descriptors.ResourceGpu(d3d12.ResourceStart);
            if (computePath)
                _list.SetComputeRootDescriptorTable((uint)d3d12.ResourceRootIndex, handle);
            else
                _list.SetGraphicsRootDescriptorTable((uint)d3d12.ResourceRootIndex, handle);
        }
        if (d3d12.SamplerRootIndex >= 0 && d3d12.SamplerStart >= 0)
        {
            GpuDescriptorHandle handle = _device.Descriptors.SamplerGpu(d3d12.SamplerStart);
            if (computePath)
                _list.SetComputeRootDescriptorTable((uint)d3d12.SamplerRootIndex, handle);
            else
                _list.SetGraphicsRootDescriptorTable((uint)d3d12.SamplerRootIndex, handle);
        }
    }

    public void BindVertexBuffer(uint slot, IBuffer buffer, ulong offset = 0)
    {
        D3D12Buffer d3d12 = (D3D12Buffer)buffer;
        Transition(d3d12, ResourceStates.VertexAndConstantBuffer);
        _vertexBuffers[slot] = (d3d12, offset);
    }

    public void BindIndexBuffer(IBuffer buffer, IndexType indexType)
    {
        D3D12Buffer d3d12 = (D3D12Buffer)buffer;
        Transition(d3d12, ResourceStates.IndexBuffer);
        IndexBufferView view = new()
        {
            BufferLocation = d3d12.DeviceAddress,
            Format = indexType == IndexType.UInt16 ? Silk.NET.DXGI.Format.FormatR16Uint : Silk.NET.DXGI.Format.FormatR32Uint,
            SizeInBytes = (uint)d3d12.Size,
        };
        _list.IASetIndexBuffer(ref view);
    }

    public void PushConstants(ReadOnlySpan<byte> data, ShaderStages stages, uint offset = 0)
    {
        EnsureDescriptorHeaps();
        D3D12ShaderProgram? program = _graphicsPipeline?.Program ?? _computePipeline?.Program;
        if (program is null)
            return;
        int rootIndex = program.PushRootIndex;
        if (rootIndex < 0 || data.Length == 0)
            return;
        ulong target = PushConstantsData(data);
        if (_computePipeline is not null && _graphicsPipeline is null)
            _list.SetComputeRootConstantBufferView((uint)rootIndex, target);
        else
            _list.SetGraphicsRootConstantBufferView((uint)rootIndex, target);
    }

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
    {
        EnsureDescriptorHeaps();
        ApplyVertexBuffers();
        _list.DrawInstanced(vertexCount, instanceCount, firstVertex, firstInstance);
    }

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0)
    {
        EnsureDescriptorHeaps();
        ApplyVertexBuffers();
        _list.DrawIndexedInstanced(indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
    }

    public void Dispatch(uint groupCountX, uint groupCountY = 1, uint groupCountZ = 1)
    {
        EnsureDescriptorHeaps();
        _list.Dispatch(groupCountX, groupCountY, groupCountZ);
    }

    public void DrawIndirect(IBuffer arguments, ulong offset = 0, uint drawCount = 1)
    {
        if (drawCount == 0)
            return;
        EnsureDescriptorHeaps();
        ApplyVertexBuffers();
        ExecuteIndirect(_device.DrawCommandSignature, arguments, offset, drawCount, null, 0);
    }

    public void DrawIndexedIndirect(
        IBuffer arguments,
        ulong offset = 0,
        uint drawCount = 1,
        IBuffer? countBuffer = null,
        ulong countOffset = 0)
    {
        if (drawCount == 0)
            return;
        EnsureDescriptorHeaps();
        ApplyVertexBuffers();
        ExecuteIndirect(_device.DrawIndexedCommandSignature, arguments, offset, drawCount, countBuffer, countOffset);
    }

    public void DispatchIndirect(IBuffer arguments, ulong offset = 0)
    {
        EnsureDescriptorHeaps();
        ExecuteIndirect(_device.DispatchCommandSignature, arguments, offset, 1, null, 0);
    }

    private void ExecuteIndirect(
        ComPtr<ID3D12CommandSignature> signature,
        IBuffer arguments,
        ulong offset,
        uint drawCount,
        IBuffer? countBuffer,
        ulong countOffset)
    {
        if (arguments is not D3D12Buffer argumentBuffer)
            throw new D3D12Exception("Indirect arguments were created by another backend.");
        Transition(argumentBuffer, ResourceStates.IndirectArgument);
        ID3D12Resource* count = null;
        ulong countBufferOffset = 0;
        if (countBuffer is { } counted)
        {
            if (counted is not D3D12Buffer countResource)
                throw new D3D12Exception("Indirect draw counts were created by another backend.");
            Transition(countResource, ResourceStates.IndirectArgument);
            count = countResource.Resource;
            countBufferOffset = countOffset;
        }
        _list.ExecuteIndirect(signature, drawCount, argumentBuffer.Resource, offset, count, countBufferOffset);
    }

    public void CopyBufferToBuffer(IBuffer source, IBuffer destination, ulong size, ulong sourceOffset = 0, ulong destinationOffset = 0)
    {
        D3D12Buffer sourceBuffer = (D3D12Buffer)source;
        D3D12Buffer destinationBuffer = (D3D12Buffer)destination;
        if (destinationBuffer.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly)
        {
            CopyViaCpu(sourceBuffer, destinationBuffer, size, sourceOffset, destinationOffset);
            return;
        }
        Transition(destinationBuffer, ResourceStates.CopyDest);
        Transition(sourceBuffer, ResourceStates.CopySource);
        _list.CopyBufferRegion(destinationBuffer.Resource, destinationOffset, sourceBuffer.Resource, sourceOffset, size);
    }

    private static void CopyViaCpu(D3D12Buffer source, D3D12Buffer destination, ulong size, ulong sourceOffset, ulong destinationOffset)
    {
        if (source.Memory is not (MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly))
            throw new NotSupportedException("Copying from a GPU-only buffer into a CPU-visible buffer is not supported.");
        void* sourcePointer = (void*)source.Map();
        void* destinationPointer = (void*)destination.Map();
        try
        {
            Buffer.MemoryCopy((byte*)sourcePointer + sourceOffset, (byte*)destinationPointer + destinationOffset, (long)size, (long)size);
        }
        finally
        {
            source.Unmap();
            destination.Unmap();
        }
    }

    public void CopyBufferToImage(IBuffer source, ITexture destination, ulong sourceOffset = 0)
    {
        D3D12Buffer sourceBuffer = (D3D12Buffer)source;
        D3D12Texture texture = (D3D12Texture)destination;
        uint rowPitch = TextureUploadValidation.AlignRowPitch(texture);
        ulong required = (ulong)rowPitch * texture.Format.Rows(texture.Height);
        if (sourceBuffer.Size < sourceOffset + required)
        {
            throw new D3D12Exception(
                $"Buffer to image copy needs {sourceOffset + required} bytes for a {texture.Width}x{texture.Height} {texture.Format} texture " +
                $"with {TextureUploadValidation.RowPitchAlignment}-byte aligned rows, but the source buffer holds {sourceBuffer.Size} bytes. " +
                $"Allocate the source with TextureUploadValidation.PaddedBufferSize and write rows at the aligned pitch.");
        }
        Transition(sourceBuffer, ResourceStates.CopySource);
        Transition(texture, ResourceStates.CopyDest);
        TextureCopyLocation sourceLocation = new()
        {
            PResource = sourceBuffer.Resource.Handle,
            Type = TextureCopyType.PlacedFootprint,
            Anonymous = new TextureCopyLocationUnion
            {
                PlacedFootprint = new PlacedSubresourceFootprint
                {
                    Offset = sourceOffset,
                    Footprint = new SubresourceFootprint
                    {
                        Format = D3D12Map.Format(texture.Format),
                        Width = texture.Width,
                        Height = texture.Height,
                        Depth = 1,
                        RowPitch = rowPitch,
                    },
                },
            },
        };
        TextureCopyLocation destinationLocation = new()
        {
            PResource = texture.Resource.Handle,
            Type = TextureCopyType.SubresourceIndex,
            Anonymous = new TextureCopyLocationUnion { SubresourceIndex = 0 },
        };
        _list.CopyTextureRegion(ref destinationLocation, 0, 0, 0, ref sourceLocation, (Box*)null);
    }

    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout)
    {
        Transition((D3D12Texture)texture, D3D12Map.LayoutStates(newLayout, ((D3D12Texture)texture).IsDepth));
    }

    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout,
        PipelineStages sourceStages, ResourceAccess sourceAccess, PipelineStages destinationStages, ResourceAccess destinationAccess,
        TextureSubresourceRange subresources = default) =>
        ImageBarrier(texture, oldLayout, newLayout);

    public void CopyImage(ITexture source, ImageLayout sourceLayout, ITexture destination, ImageLayout destinationLayout)
    {
        D3D12Texture sourceTexture = (D3D12Texture)source;
        D3D12Texture destinationTexture = (D3D12Texture)destination;
        Transition(sourceTexture, ResourceStates.CopySource);
        Transition(destinationTexture, ResourceStates.CopyDest);
        _list.CopyResource(destinationTexture.Resource, sourceTexture.Resource);
    }

    public void CopyImageSubresource(ITexture source, uint sourceMip, uint sourceLayer, ITexture destination, uint destinationMip, uint destinationLayer)
    {
        TextureCopyValidation.Validate(source, sourceMip, sourceLayer, destination, destinationMip, destinationLayer);
        D3D12Texture sourceTexture = (D3D12Texture)source;
        D3D12Texture destinationTexture = (D3D12Texture)destination;
        Transition(sourceTexture, ResourceStates.CopySource);
        Transition(destinationTexture, ResourceStates.CopyDest);
        TextureCopyLocation sourceLocation = new()
        {
            PResource = sourceTexture.Resource.Handle,
            Type = TextureCopyType.SubresourceIndex,
            Anonymous = new TextureCopyLocationUnion { SubresourceIndex = sourceMip + sourceLayer * source.MipLevels },
        };
        TextureCopyLocation destinationLocation = new()
        {
            PResource = destinationTexture.Resource.Handle,
            Type = TextureCopyType.SubresourceIndex,
            Anonymous = new TextureCopyLocationUnion { SubresourceIndex = destinationMip + destinationLayer * destination.MipLevels },
        };
        _list.CopyTextureRegion(ref destinationLocation, 0, 0, 0, ref sourceLocation, (Box*)null);
    }

    public void BufferBarrier(IBuffer buffer, ulong size, ulong offset = 0)
    {
        D3D12Buffer d3d12 = (D3D12Buffer)buffer;
        if (d3d12.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly or MemoryUsage.GpuToCpu)
            return;
        ResourceBarrier barrier = new()
        {
            Type = ResourceBarrierType.Uav,
            Anonymous = new ResourceBarrierUnion
            {
                UAV = new ResourceUavBarrier { PResource = d3d12.Resource.Handle },
            },
        };
        _list.ResourceBarrier(1, ref barrier);
    }

    public void BufferBarrier(IBuffer buffer, ulong size, PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess, ulong offset = 0)
    {
        D3D12Buffer d3d12 = (D3D12Buffer)buffer;
        if (d3d12.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly or MemoryUsage.GpuToCpu)
            return;

        ResourceStates state = ResourceStates.Common;
        if (destinationAccess.HasFlag(ResourceAccess.ShaderWrite) || destinationAccess.HasFlag(ResourceAccess.AccelerationStructureWrite))
            state = ResourceStates.UnorderedAccess;
        else if (destinationAccess.HasFlag(ResourceAccess.TransferWrite))
            state = ResourceStates.CopyDest;
        else
        {
            if ((destinationAccess & (ResourceAccess.ShaderRead | ResourceAccess.AccelerationStructureRead)) != 0)
                state |= ResourceStates.NonPixelShaderResource | ResourceStates.PixelShaderResource;
            if ((destinationAccess & (ResourceAccess.VertexRead | ResourceAccess.UniformRead)) != 0)
                state |= ResourceStates.VertexAndConstantBuffer;
            if (destinationAccess.HasFlag(ResourceAccess.IndexRead))
                state |= ResourceStates.IndexBuffer;
            if (destinationAccess.HasFlag(ResourceAccess.IndirectRead))
                state |= ResourceStates.IndirectArgument;
            if (destinationAccess.HasFlag(ResourceAccess.TransferRead))
                state |= ResourceStates.CopySource;
        }

        if (d3d12.State != state)
            Transition(d3d12, state);
        else if (state == ResourceStates.UnorderedAccess && (sourceAccess & (ResourceAccess.ShaderWrite | ResourceAccess.AccelerationStructureWrite)) != 0)
            BufferBarrier(buffer, size, offset);
    }

    public void MemoryBarrier(PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess)
    {
        ResourceBarrier barrier = new()
        {
            Type = ResourceBarrierType.Uav,
            Anonymous = new ResourceBarrierUnion { UAV = new ResourceUavBarrier { PResource = null } },
        };
        _list.ResourceBarrier(1, ref barrier);
    }

    private ulong PushConstantsData(ReadOnlySpan<byte> data)
    {
        ulong size = (ulong)data.Length;
        ulong offset = (_pushOffset + 255) & ~255ul;
        while (_pushPage < _pushBuffers.Count && (offset > _pushBuffers[_pushPage].Capacity || size > _pushBuffers[_pushPage].Capacity - offset))
        {
            _pushPage++;
            offset = 0;
        }
        if (_pushPage == _pushBuffers.Count)
        {
            ulong capacity = Math.Max(PushCapacity, (size + 255) & ~255ul);
            ComPtr<ID3D12Resource> buffer = _device.CreateUploadBuffer(capacity, out void* pointer);
            _pushBuffers.Add((buffer, (nint)pointer, capacity));
        }
        var page = _pushBuffers[_pushPage];
        data.CopyTo(new Span<byte>((byte*)page.Pointer + offset, data.Length));
        _pushOffset = offset + size;
        return page.Buffer.GetGPUVirtualAddress() + offset;
    }

    private void ApplyVertexBuffers()    {
        foreach (KeyValuePair<uint, (D3D12Buffer Buffer, ulong Offset)> pair in _vertexBuffers)
        {
            D3D12Buffer buffer = pair.Value.Buffer;
            uint stride = _graphicsPipeline?.Stride ?? 0;
            VertexBufferView view = new()
            {
                BufferLocation = buffer.DeviceAddress + pair.Value.Offset,
                SizeInBytes = (uint)(buffer.Size - pair.Value.Offset),
                StrideInBytes = stride,
            };
            _list.IASetVertexBuffers(pair.Key, 1, ref view);
        }
    }

    private void Transition(D3D12Buffer buffer, ResourceStates state)
    {
        if (buffer.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly or MemoryUsage.GpuToCpu)
            return;
        if (buffer.State == state)
            return;
        ResourceBarrier barrier = new()
        {
            Type = ResourceBarrierType.Transition,
            Anonymous = new ResourceBarrierUnion
            {
                Transition = new ResourceTransitionBarrier
                {
                    PResource = buffer.Resource.Handle,
                    Subresource = 0,
                    StateBefore = buffer.State,
                    StateAfter = state,
                },
            },
        };
        _list.ResourceBarrier(1, ref barrier);
        buffer.State = state;
    }

    private void Transition(D3D12Texture texture, ResourceStates state)
    {
        if (texture.State == state)
            return;
        ResourceBarrier barrier = new()
        {
            Type = ResourceBarrierType.Transition,
            Anonymous = new ResourceBarrierUnion
            {
                Transition = new ResourceTransitionBarrier
                {
                    PResource = texture.Resource.Handle,
                    Subresource = uint.MaxValue,
                    StateBefore = texture.State,
                    StateAfter = state,
                },
            },
        };
        _list.ResourceBarrier(1, ref barrier);
        texture.State = state;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Timestamps?.Dispose();
        _list4.Dispose();
        foreach (var page in _pushBuffers)
            _device.DeferRelease(page.Buffer);
        _pushBuffers.Clear();
        _device.DeferCommandBuffer(_list, _allocator, _submittedFence);
    }
}