using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.Maths;
using D3D11Viewport = Silk.NET.Direct3D11.Viewport;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11CommandBuffer : ICommandBuffer, ID3D11BindingSink
{
    private const uint PushRingCapacity = 1024 * 1024;

    private readonly D3D11Device _device;
    private readonly List<Action> _commands = [];
    private readonly Dictionary<(ShaderStages Stages, ShaderRegisterClass Class, uint Index), long> _bound = [];
    private readonly List<(D3D11Texture Source, D3D11Texture Destination, bool Depth)> _pendingResolves = [];
    private ComPtr<ID3D11Buffer> _pushBuffer;
    private readonly byte[] _pushData = new byte[PushRingCapacity];
    private uint _pushOffset;
    private D3D11ShaderProgram? _recordedProgram;
    private uint _vertexStride;
    private uint _stencilReference;
    private D3D11GraphicsPipeline? _graphicsPipeline;
    private bool _disposed;

    public D3D11CommandBuffer(D3D11Device device)
    {
        _device = device;
    }

    private ID3D11DeviceContext1* Context => _device.ContextPointer;

    public void Begin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _commands.Clear();
        _pendingResolves.Clear();
        _pushOffset = 0;
        _recordedProgram = null;
    }

    internal void RecordClear(D3D11Texture target, in Vector4 color)
    {
        Vector4 captured = color;
        _commands.Add(() =>
        {
            float* clear = stackalloc float[4];
            clear[0] = captured.X;
            clear[1] = captured.Y;
            clear[2] = captured.Z;
            clear[3] = captured.W;
            _device.ContextPointer->ClearRenderTargetView(target.RenderTargetView, clear);
        });
    }

    public void End() { }

    internal void Execute()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _graphicsPipeline = null;
        _stencilReference = 0;
        _pendingResolves.Clear();
        UploadPushConstants();
        try
        {
            foreach (Action command in _commands)
                command();
        }
        finally
        {
            _commands.Clear();
            UnbindResources();
            Context->OMSetRenderTargets(0, (ID3D11RenderTargetView**)null, null);
        }
    }

    public void BeginRendering(in RenderPassInfo info)
    {
        RenderPassInfo captured = info with { ColorAttachments = (ColorAttachmentInfo[])info.ColorAttachments.Clone() };
        _commands.Add(() => ApplyRenderPass(captured));
        Rect area = info.RenderArea;
        SetViewport(new RHI.Viewport(area.X, area.Y, Math.Max(1, area.Width), Math.Max(1, area.Height), 0f, 1f));
        SetScissor(new Rect(area.X, area.Y, Math.Max(1, area.Width), Math.Max(1, area.Height)));
    }

    private void ApplyRenderPass(in RenderPassInfo info)
    {
        UnbindResources();
        int colorCount = info.ColorAttachments.Length;
        ID3D11RenderTargetView** views = stackalloc ID3D11RenderTargetView*[Math.Max(1, colorCount)];
        for (int index = 0; index < colorCount; index++)
        {
            ColorAttachmentInfo attachment = info.ColorAttachments[index];
            D3D11Texture texture = (D3D11Texture)attachment.Texture;
            views[index] = texture.RenderTargetView;
            if (attachment.ResolveTexture is D3D11Texture resolve)
                _pendingResolves.Add((texture, resolve, false));
        }
        ID3D11DepthStencilView* depth = null;
        if (info.DepthAttachment is { } depthAttachment)
        {
            D3D11Texture depthTexture = (D3D11Texture)depthAttachment.Texture;
            depth = depthAttachment.Layout is ImageLayout.DepthStencilReadOnlyOptimal or ImageLayout.DepthReadOnly
                ? depthTexture.ReadOnlyDepthStencilView : depthTexture.DepthStencilView;
            if (depthAttachment.ResolveTexture is D3D11Texture resolveDepth)
                _pendingResolves.Add((depthTexture, resolveDepth, true));
        }
        _device.ContextPointer->OMSetRenderTargets((uint)colorCount, views, depth);
        float* clear = stackalloc float[4];
        for (int index = 0; index < colorCount; index++)
        {
            ColorAttachmentInfo attachment = info.ColorAttachments[index];
            if (attachment.LoadOp != AttachmentLoadOp.Clear)
                continue;
            clear[0] = attachment.ClearColor.X;
            clear[1] = attachment.ClearColor.Y;
            clear[2] = attachment.ClearColor.Z;
            clear[3] = attachment.ClearColor.W;
            _device.ContextPointer->ClearRenderTargetView(views[index], clear);
        }
        if (info.DepthAttachment is { } attachment2 && attachment2.LoadOp == AttachmentLoadOp.Clear && depth is not null)
            Context->ClearDepthStencilView(depth, attachment2.Texture.Format is TextureFormat.D24UnormS8Uint or TextureFormat.D32FloatS8Uint ? 3u : 1u,
                attachment2.ClearDepth, (byte)attachment2.ClearStencil);
    }

    public void EndRendering()
    {
        _commands.Add(FlushResolves);
    }

    private void FlushResolves()
    {
        UnbindResources();
        Context->OMSetRenderTargets(0, (ID3D11RenderTargetView**)null, null);
        foreach ((D3D11Texture source, D3D11Texture destination, bool depth) in _pendingResolves)
        {
            if (!depth)
            {
                _device.ContextPointer->ResolveSubresource(destination.Resource, 0, source.Resource, 0, D3D11Map.Format(destination.Format));
                continue;
            }
            D3D11DepthResolve resolve = _device.DepthResolve;
            resolve.Resolve(source, destination);
        }
        _pendingResolves.Clear();
    }

    public void BeginTimestamp(string name)
    {
    }

    public void EndTimestamp()
    {
    }

    public void SetViewport(in RHI.Viewport viewport)
    {
        RHI.Viewport captured = viewport;
        _commands.Add(() =>
        {
            D3D11Viewport d3d = new()
            {
                TopLeftX = captured.X,
                TopLeftY = captured.Y,
                Width = captured.Width,
                Height = captured.Height,
                MinDepth = captured.MinDepth,
                MaxDepth = captured.MaxDepth,
            };
            _device.ContextPointer->RSSetViewports(1, &d3d);
        });
    }

    public void SetScissor(in Rect scissor)
    {
        Rect captured = scissor;
        _commands.Add(() =>
        {
            Box2D<int> box = new((int)captured.X, (int)captured.Y, (int)(captured.X + captured.Width), (int)(captured.Y + captured.Height));
            _device.ContextPointer->RSSetScissorRects(1, &box);
        });
    }

    public void BindGraphicsPipeline(IGraphicsPipeline pipeline)
    {
        if (pipeline is not D3D11GraphicsPipeline d3d11)
            throw new D3D11Exception("Graphics pipeline was created by another backend.");
        _recordedProgram = d3d11.Program;
        _commands.Add(() =>
        {
            _graphicsPipeline = d3d11;
            _vertexStride = d3d11.VertexStride;
            _device.ContextPointer->VSSetShader(d3d11.Program.VertexShader, (ID3D11ClassInstance**)null, 0);
            _device.ContextPointer->PSSetShader(d3d11.Program.PixelShader, (ID3D11ClassInstance**)null, 0);
            _device.ContextPointer->CSSetShader((ID3D11ComputeShader*)null, (ID3D11ClassInstance**)null, 0);
            _device.ContextPointer->IASetInputLayout(d3d11.InputLayout);
            _device.ContextPointer->IASetPrimitiveTopology(d3d11.Topology);
            _device.ContextPointer->RSSetState(d3d11.Rasterizer);
            _device.ContextPointer->OMSetDepthStencilState(d3d11.DepthStencil, _stencilReference);
            Context->OMSetBlendState(d3d11.Blend, (float*)null, uint.MaxValue);
        });
    }

    public void BindComputePipeline(IComputePipeline pipeline)
    {
        if (pipeline is not D3D11ComputePipeline d3d11)
            throw new D3D11Exception("Compute pipeline was created by another backend.");
        _recordedProgram = d3d11.Program;
        _commands.Add(() =>
        {
            UnbindResources();
            _graphicsPipeline = null;
            _device.ContextPointer->CSSetShader(d3d11.Program.ComputeShader, (ID3D11ClassInstance**)null, 0);
        });
    }

    public void SetStencilReference(uint reference)
    {
        _commands.Add(() =>
        {
            _stencilReference = reference;
            if (_graphicsPipeline is { } pipeline)
                _device.ContextPointer->OMSetDepthStencilState(pipeline.DepthStencil, reference);
        });
    }

    public void BindDescriptorSet(IDescriptorSet set, uint setIndex, ReadOnlySpan<uint> dynamicOffsets = default)
    {
        if (set is not D3D11DescriptorSet d3d11)
            throw new D3D11Exception("Descriptor set was created by another backend.");
        _commands.Add(() => d3d11.Apply(this));
    }

    public void BindVertexBuffer(uint slot, IBuffer buffer, ulong offset = 0)
    {
        D3D11Buffer d3d11 = (D3D11Buffer)buffer;
        _commands.Add(() =>
        {
            ID3D11Buffer* handle = d3d11.Handle;
            uint stride = _vertexStride;
            uint start = checked((uint)offset);
            _device.ContextPointer->IASetVertexBuffers(slot, 1, &handle, &stride, &start);
        });
    }

    public void BindIndexBuffer(IBuffer buffer, IndexType indexType)
    {
        D3D11Buffer d3d11 = (D3D11Buffer)buffer;
        _commands.Add(() => _device.ContextPointer->IASetIndexBuffer(d3d11.Handle,
            indexType == IndexType.UInt16 ? Silk.NET.DXGI.Format.FormatR16Uint : Silk.NET.DXGI.Format.FormatR32Uint, 0));
    }

    public void PushConstants(ReadOnlySpan<byte> data, ShaderStages stages, uint offset = 0)
    {
        if (data.Length == 0)
            return;
        if (_recordedProgram is not { } program)
            return;
        foreach (PushConstantRange range in program.Reflection.PushConstants)
        {
            ShaderStages activeStages = range.Stages & stages;
            if (activeStages == 0 || range.Register is not { } register)
                continue;
            if (offset > range.Size || (uint)data.Length > range.Size - offset)
                throw new D3D11Exception(
                    $"Push constants of '{program.Name}' overflow the {range.Size} byte range at offset {offset}.");
            uint size = (range.Size + 255) & ~255u;
            if (size > PushRingCapacity - _pushOffset)
                throw new D3D11Exception($"Push constant ring exceeds {PushRingCapacity} bytes.");
            uint start = _pushOffset;
            _pushOffset += size;
            _pushData.AsSpan((int)start, (int)size).Clear();
            data.CopyTo(_pushData.AsSpan((int)(start + offset), data.Length));
            _commands.Add(() => SetConstantBuffer(activeStages, register.Index, _pushBuffer.Handle, start / 16, size / 16));
        }
    }

    private void UploadPushConstants()
    {
        if (_pushOffset == 0)
            return;
        if (_pushBuffer.Handle is null)
        {
            BufferDesc description = new()
            {
                ByteWidth = PushRingCapacity,
                Usage = Usage.Dynamic,
                BindFlags = (uint)BindFlag.ConstantBuffer,
                CPUAccessFlags = (uint)CpuAccessFlag.Write,
                MiscFlags = 0,
                StructureByteStride = 0,
            };
            ID3D11Buffer* pointer = null;
            D3D11Map.Throw(_device.DevicePointer->CreateBuffer(&description, (SubresourceData*)null, &pointer), "CreateBuffer (push constants)");
            _pushBuffer.Handle = pointer;
        }
        MappedSubresource mapped = default;
        D3D11Map.Throw(Context->Map((ID3D11Resource*)_pushBuffer.Handle, 0, Silk.NET.Direct3D11.Map.WriteDiscard, 0, &mapped), "Map push ring");
        _pushData.AsSpan(0, (int)_pushOffset).CopyTo(new Span<byte>(mapped.PData, (int)_pushOffset));
        Context->Unmap((ID3D11Resource*)_pushBuffer.Handle, 0);
    }

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
    {
        if (instanceCount == 0 || vertexCount == 0)
            return;
        _commands.Add(() =>
        {
            if (instanceCount == 1 && firstInstance == 0)
                _device.ContextPointer->Draw(vertexCount, firstVertex);
            else
                _device.ContextPointer->DrawInstanced(vertexCount, instanceCount, firstVertex, firstInstance);
        });
    }

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0)
    {
        if (instanceCount == 0 || indexCount == 0)
            return;
        _commands.Add(() =>
        {
            if (instanceCount == 1 && firstInstance == 0)
                _device.ContextPointer->DrawIndexed(indexCount, firstIndex, vertexOffset);
            else
                _device.ContextPointer->DrawIndexedInstanced(indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
        });
    }

    public void Dispatch(uint groupCountX, uint groupCountY = 1, uint groupCountZ = 1)
    {
        if (groupCountX == 0 || groupCountY == 0 || groupCountZ == 0)
            return;
        _commands.Add(() => _device.ContextPointer->Dispatch(groupCountX, groupCountY, groupCountZ));
    }

    public void DrawIndirect(IBuffer arguments, ulong offset = 0, uint drawCount = 1) =>
        DrawIndirectCore(arguments, offset, drawCount, indexed: false);

    public void DrawIndexedIndirect(
        IBuffer arguments,
        ulong offset = 0,
        uint drawCount = 1,
        IBuffer? countBuffer = null,
        ulong countOffset = 0) =>
        DrawIndirectCore(arguments, offset, drawCount, indexed: true);

    public void DispatchIndirect(IBuffer arguments, ulong offset = 0)
    {
        if (arguments is not D3D11Buffer buffer)
            throw new ArgumentException("Indirect arguments were created by another backend.", nameof(arguments));
        _commands.Add(() =>
        {
            ID3D11Buffer* resource = buffer.Handle;
            _device.ContextPointer->DispatchIndirect(resource, (uint)offset);
        });
    }

    private void DrawIndirectCore(IBuffer arguments, ulong offset, uint drawCount, bool indexed)
    {
        if (drawCount == 0)
            return;
        if (arguments is not D3D11Buffer buffer)
            throw new ArgumentException("Indirect arguments were created by another backend.", nameof(arguments));
        uint stride = indexed ? DrawIndexedIndirectArguments.SizeInBytes : DrawIndirectArguments.SizeInBytes;
        _commands.Add(() =>
        {
            ID3D11Buffer* resource = buffer.Handle;
            for (uint draw = 0; draw < drawCount; draw++)
            {
                uint drawOffset = (uint)(offset + draw * stride);
                if (indexed)
                    _device.ContextPointer->DrawIndexedInstancedIndirect(resource, drawOffset);
                else
                    _device.ContextPointer->DrawInstancedIndirect(resource, drawOffset);
            }
        });
    }

    public void CopyBufferToBuffer(IBuffer source, IBuffer destination, ulong size, ulong sourceOffset = 0, ulong destinationOffset = 0)
    {
        D3D11Buffer sourceBuffer = (D3D11Buffer)source;
        D3D11Buffer destinationBuffer = (D3D11Buffer)destination;
        if (sourceBuffer.IsCpuUploadOnly)
        {
            _commands.Add(() => _device.UploadBufferData(destinationBuffer,
                sourceBuffer.UploadData.Slice(checked((int)sourceOffset), checked((int)size)), destinationOffset));
            return;
        }
        _commands.Add(() =>
        {
            Silk.NET.Direct3D11.Box box = new()
            {
                Left = checked((uint)sourceOffset),
                Right = checked((uint)(sourceOffset + size)),
                Top = 0,
                Bottom = 1,
                Front = 0,
                Back = 1,
            };
            _device.ContextPointer->CopySubresourceRegion(destinationBuffer.Resource, 0, checked((uint)destinationOffset), 0, 0,
                sourceBuffer.Resource, 0, in box);
        });
    }

    public void CopyBufferToImage(IBuffer source, ITexture destination, ulong sourceOffset = 0)
    {
        D3D11Buffer sourceBuffer = (D3D11Buffer)source;
        D3D11Texture destinationTexture = (D3D11Texture)destination;
        uint bytesPerPixel = D3D11Map.BytesPerPixel(destinationTexture.Format);
        uint pitch = TextureUploadValidation.AlignRowPitch(destinationTexture.Width, bytesPerPixel);
        _commands.Add(() =>
        {
            UnbindResources();
            ReadOnlySpan<byte> sourceData = sourceBuffer.UploadData;
            int size = checked((int)(pitch * destinationTexture.Height));
            fixed (byte* data = sourceData.Slice(checked((int)sourceOffset), size))
                Context->UpdateSubresource(destinationTexture.Resource, 0, (Box*)null, data, pitch, (uint)size);
        });
    }

    public void MemoryBarrier(PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess)
    {
    }

    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout)
    {
    }

    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout,
        PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess,
        TextureSubresourceRange subresources = default)
    {
    }

    public void BufferBarrier(IBuffer buffer, ulong size, ulong offset = 0)
    {
    }

    public void BufferBarrier(IBuffer buffer, ulong size, PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess, ulong offset = 0)
    {
        if (sourceAccess.HasFlag(ResourceAccess.ShaderWrite) && !destinationAccess.HasFlag(ResourceAccess.ShaderWrite))
            _commands.Add(UnbindResources);
    }

    public void CopyImage(ITexture source, ImageLayout sourceLayout, ITexture destination, ImageLayout destinationLayout)
    {
        D3D11Texture sourceTexture = (D3D11Texture)source;
        D3D11Texture destinationTexture = (D3D11Texture)destination;
        _commands.Add(() => _device.ContextPointer->CopyResource(destinationTexture.Resource, sourceTexture.Resource));
    }

    public void CopyImageSubresource(ITexture source, uint sourceMip, uint sourceLayer, ITexture destination, uint destinationMip, uint destinationLayer)
    {
        TextureCopyValidation.Validate(source, sourceMip, sourceLayer, destination, destinationMip, destinationLayer);
        D3D11Texture sourceTexture = (D3D11Texture)source;
        D3D11Texture destinationTexture = (D3D11Texture)destination;
        uint sourceIndex = sourceMip + sourceLayer * source.MipLevels;
        uint destinationIndex = destinationMip + destinationLayer * destination.MipLevels;
        _commands.Add(() => _device.ContextPointer->CopySubresourceRegion(destinationTexture.Resource, destinationIndex, 0, 0, 0,
            sourceTexture.Resource, sourceIndex, null));
    }

    public void SetConstantBuffer(ShaderStages stages, uint index, ID3D11Buffer* buffer, uint firstConstant, uint constantCount)
    {
        long key = unchecked((long)(ulong)buffer) ^ ((long)firstConstant << 40) ^ constantCount;
        if (!ShouldApply(stages, ShaderRegisterClass.ConstantBuffer, index, key))
            return;
        if (stages.HasFlag(ShaderStages.Vertex))
            SetVertexConstantBuffer(index, buffer, firstConstant, constantCount);
        if (stages.HasFlag(ShaderStages.Fragment))
            SetPixelConstantBuffer(index, buffer, firstConstant, constantCount);
        if (stages.HasFlag(ShaderStages.Compute))
            SetComputeConstantBuffer(index, buffer, firstConstant, constantCount);
    }

    public void SetShaderResource(ShaderStages stages, uint index, ID3D11ShaderResourceView* view)
    {
        if (!ShouldApply(stages, ShaderRegisterClass.ShaderResource, index, (long)(nint)view))
            return;
        if (stages.HasFlag(ShaderStages.Vertex))
            _device.ContextPointer->VSSetShaderResources(index, 1, &view);
        if (stages.HasFlag(ShaderStages.Fragment))
            _device.ContextPointer->PSSetShaderResources(index, 1, &view);
        if (stages.HasFlag(ShaderStages.Compute))
            _device.ContextPointer->CSSetShaderResources(index, 1, &view);
    }

    public void SetUnorderedAccess(ShaderStages stages, uint index, ID3D11UnorderedAccessView* view)
    {
        if (!ShouldApply(stages, ShaderRegisterClass.UnorderedAccess, index, (long)(nint)view))
            return;
        uint* counters = null;
        if (stages.HasFlag(ShaderStages.Compute))
            _device.ContextPointer->CSSetUnorderedAccessViews(index, 1, &view, counters);
        if (stages.HasFlag(ShaderStages.Fragment))
            _device.ContextPointer->OMSetRenderTargetsAndUnorderedAccessViews(uint.MaxValue, (ID3D11RenderTargetView**)null,
                (ID3D11DepthStencilView*)null, index, 1, &view, counters);
    }

    public void SetSampler(ShaderStages stages, uint index, ID3D11SamplerState* sampler)
    {
        if (!ShouldApply(stages, ShaderRegisterClass.Sampler, index, (long)(nint)sampler))
            return;
        if (stages.HasFlag(ShaderStages.Vertex))
            _device.ContextPointer->VSSetSamplers(index, 1, &sampler);
        if (stages.HasFlag(ShaderStages.Fragment))
            _device.ContextPointer->PSSetSamplers(index, 1, &sampler);
        if (stages.HasFlag(ShaderStages.Compute))
            _device.ContextPointer->CSSetSamplers(index, 1, &sampler);
    }

    private void SetVertexConstantBuffer(uint index, ID3D11Buffer* buffer, uint firstConstant, uint constantCount) =>
        _device.ContextPointer->VSSetConstantBuffers1(index, 1, &buffer, &firstConstant, &constantCount);

    private void SetPixelConstantBuffer(uint index, ID3D11Buffer* buffer, uint firstConstant, uint constantCount) =>
        _device.ContextPointer->PSSetConstantBuffers1(index, 1, &buffer, &firstConstant, &constantCount);

    private void SetComputeConstantBuffer(uint index, ID3D11Buffer* buffer, uint firstConstant, uint constantCount) =>
        _device.ContextPointer->CSSetConstantBuffers1(index, 1, &buffer, &firstConstant, &constantCount);

    private bool ShouldApply(ShaderStages stages, ShaderRegisterClass registerClass, uint index, long value)
    {
        (ShaderStages Stages, ShaderRegisterClass Class, uint Index) key = (stages, registerClass, index);
        if (_bound.TryGetValue(key, out long existing) && existing == value)
            return false;
        _bound[key] = value;
        return true;
    }

    private void UnbindResources()
    {
        if (_bound.Count == 0)
            return;
        foreach ((ShaderStages stages, ShaderRegisterClass registerClass, uint index) in _bound.Keys)
        {
            switch (registerClass)
            {
                case ShaderRegisterClass.ShaderResource:
                    ID3D11ShaderResourceView* nullView = null;
                    if (stages.HasFlag(ShaderStages.Vertex))
                        _device.ContextPointer->VSSetShaderResources(index, 1, &nullView);
                    if (stages.HasFlag(ShaderStages.Fragment))
                        _device.ContextPointer->PSSetShaderResources(index, 1, &nullView);
                    if (stages.HasFlag(ShaderStages.Compute))
                        _device.ContextPointer->CSSetShaderResources(index, 1, &nullView);
                    break;
                case ShaderRegisterClass.UnorderedAccess:
                    ID3D11UnorderedAccessView* nullUav = null;
                    if (stages.HasFlag(ShaderStages.Compute))
                        Context->CSSetUnorderedAccessViews(index, 1, &nullUav, (uint*)null);
                    if (stages.HasFlag(ShaderStages.Fragment))
                        Context->OMSetRenderTargetsAndUnorderedAccessViews(uint.MaxValue, (ID3D11RenderTargetView**)null,
                            null, index, 1, &nullUav, (uint*)null);
                    break;
            }
        }
        _bound.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _commands.Clear();
        _pushBuffer.Dispose();
    }
}
