using System.Runtime.InteropServices;
using System.Text;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11Device : IDevice
{
    private readonly ILogger? _log;

    internal ILogger? Logger => _log;
    private readonly ComPtr<ID3D11Device1> _device;
    private readonly ComPtr<ID3D11DeviceContext1> _context;
    private readonly ComPtr<IDXGIAdapter3> _adapter;
    private readonly ID3D11Device1 _api;
    private readonly ID3D11DeviceContext1* _contextPointer;
    private ComPtr<ID3D11Query> _idleQuery;
    private D3D11DepthResolve? _depthResolve;
    private bool _disposed;

    public D3D11Device(ILogger? log, ComPtr<ID3D11Device1> device, ComPtr<ID3D11DeviceContext1> context, FeatureInfo features)
    {
        _log = log;
        _device = device;
        _context = context;
        _adapter = QueryAdapter(device);
        _api = *device.Handle;
        _contextPointer = context.Handle;
        Features = features;
    }

    public string Name => Features.DeviceName;

    public FeatureInfo Features { get; }

    public ShaderTargetInfo ShaderTarget => ShaderTargetInfo.Dxbc;

    public IMemoryAllocator MemoryAllocator { get; } = new D3D11MemoryAllocator();

    internal ComPtr<ID3D11Device1> Device => _device;

    internal ID3D11Device1* DevicePointer => _device.Handle;

    internal ID3D11DeviceContext1* ContextPointer => _contextPointer;

    internal D3D11DepthResolve DepthResolve => _depthResolve ??= new D3D11DepthResolve(this);

    public IReadOnlyList<GpuMemoryHeapBudget> QueryGpuMemoryBudget()
    {
        if (_adapter.Handle is null)
            return [];
        List<GpuMemoryHeapBudget> budgets = [];
        AddMemoryBudget(budgets, MemorySegmentGroup.Local, GpuMemoryHeapKind.Local, 0, requireUsage: false);
        AddMemoryBudget(budgets, MemorySegmentGroup.NonLocal, GpuMemoryHeapKind.NonLocal, 1, requireUsage: true);
        return budgets;
    }

    private void AddMemoryBudget(List<GpuMemoryHeapBudget> budgets, MemorySegmentGroup group, GpuMemoryHeapKind kind,
        int heapIndex, bool requireUsage)
    {
        Silk.NET.DXGI.QueryVideoMemoryInfo info = default;
        if (_adapter.Handle->QueryVideoMemoryInfo(0, group, &info) >= 0 && (!requireUsage || info.Budget != 0 || info.CurrentUsage != 0))
            budgets.Add(new GpuMemoryHeapBudget(heapIndex, kind, info.Budget, info.CurrentUsage));
    }

    public bool IsGpuMemoryAllocationFailure(Exception exception) =>
        exception is OutOfMemoryException || exception is D3D11Exception && exception.HResult == unchecked((int)0x8007000E);

    private static ComPtr<IDXGIAdapter3> QueryAdapter(ComPtr<ID3D11Device1> device)
    {
        Guid deviceIdentifier = typeof(IDXGIDevice).GUID;
        void* deviceResult = null;
        void** deviceTable = *(void***)device.Handle;
        delegate* unmanaged[Stdcall]<void*, Guid*, void**, int> queryDevice =
            (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)deviceTable[0];
        if (queryDevice(device.Handle, &deviceIdentifier, &deviceResult) < 0 || deviceResult is null)
            return default;
        ComPtr<IDXGIDevice> dxgiDevice = default;
        dxgiDevice.Handle = (IDXGIDevice*)deviceResult;
        ComPtr<IDXGIAdapter> actualAdapter = default;
        IDXGIAdapter* adapterPointer = null;
        try
        {
            if (dxgiDevice.GetAdapter(&adapterPointer) < 0 || adapterPointer is null)
                return default;
            actualAdapter.Handle = adapterPointer;
            Guid adapterIdentifier = typeof(IDXGIAdapter3).GUID;
            void* adapterResult = null;
            void** adapterTable = *(void***)adapterPointer;
            delegate* unmanaged[Stdcall]<void*, Guid*, void**, int> queryAdapter =
                (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)adapterTable[0];
            if (queryAdapter(adapterPointer, &adapterIdentifier, &adapterResult) < 0 || adapterResult is null)
                return default;
            ComPtr<IDXGIAdapter3> queried = default;
            queried.Handle = (IDXGIAdapter3*)adapterResult;
            return queried;
        }
        finally
        {
            actualAdapter.Dispose();
            dxgiDevice.Dispose();
        }
    }

    internal D3D11Texture WrapSwapchainTexture(ID3D11Texture2D* buffer, Size2D extent)
    {
        ComPtr<ID3D11Resource> resource = default;
        resource.Handle = (ID3D11Resource*)buffer;
        TextureDescription description = new()
        {
            Extent = extent,
            Format = TextureFormat.B8G8R8A8UNorm,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource,
            MipLevels = 1,
            ArrayLayers = 1,
            Dimension = TextureDimension.Texture2D,
        };
        return new D3D11Texture(this, resource, description, 1);
    }

    public IBuffer CreateBuffer(in BufferDescription description)
    {
        if ((description.Usage & (BufferUsage.DeviceAddress | BufferUsage.AccelerationStructureBuildInput | BufferUsage.AccelerationStructureStorage | BufferUsage.ShaderBindingTable)) != 0)
            throw new NotSupportedException("Direct3D 11 does not support acceleration structures.");
        MemoryUsage memory = description.Memory == MemoryUsage.Unknown ? MemoryUsage.GpuOnly : description.Memory;
        if (memory == MemoryUsage.CpuToGpu && description.Usage.HasFlag(BufferUsage.Storage))
            memory = MemoryUsage.GpuOnly;
        ulong size = description.Usage.HasFlag(BufferUsage.Uniform)
            ? (description.Size + 255) & ~255ul
            : Math.Max(description.Size, 1);
        uint stride = description.ElementStride;
        if (stride != 0)
            size = checked((size + stride - 1) / stride * stride);
        else if (description.Usage.HasFlag(BufferUsage.Storage))
            size = checked((size + 3) & ~3ul);
        if (size > uint.MaxValue)
            throw new D3D11Exception($"Buffer of {size} bytes exceeds the Direct3D 11 limit.");
        if (memory == MemoryUsage.CpuToGpu && description.Usage == BufferUsage.TransferSource)
            return new D3D11Buffer(this, default, description, size);
        BufferDesc bufferDescription = new()
        {
            ByteWidth = (uint)size,
            Usage = D3D11Map.BufferUsageOf(memory),
            BindFlags = D3D11Map.BufferBindFlags(description.Usage),
            CPUAccessFlags = D3D11Map.CpuAccessFlags(memory),
            MiscFlags = D3D11Map.BufferMiscFlags(description.Usage, description.ElementStride),
            StructureByteStride = description.ElementStride,
        };
        ID3D11Buffer* pointer = null;
        D3D11Map.Throw(DevicePointer->CreateBuffer(&bufferDescription, (SubresourceData*)null, &pointer),
            $"CreateBuffer ({size} bytes, {description.Usage}, stride {description.ElementStride})");
        ComPtr<ID3D11Buffer> buffer = default;
        buffer.Handle = pointer;
        return new D3D11Buffer(this, buffer, description with { Memory = memory }, size);
    }

    public ITexture CreateTexture(in TextureDescription description) =>
        TextureMemoryBudget.Create(this, description, CreateTextureCore);

    private ITexture CreateTextureCore(TextureDescription description)
    {
        TextureUsage usage = description.Usage == TextureUsage.None ? TextureUsage.Sampled | TextureUsage.TransferDestination : description.Usage;
        if (description.Extent.Width <= 0 || description.Extent.Height <= 0)
            throw new D3D11Exception($"Invalid texture extent {description.Extent}.");
        if (description.Dimension == TextureDimension.Texture3D)
            return CreateVolumeTexture(description with { Usage = usage });
        uint arrayLayers = description.Dimension == TextureDimension.Cube
            ? 6u
            : Math.Max(1u, description.ArrayLayers);
        uint sampleCount = description.SampleCount;
        if (sampleCount > 1 && !SupportsMultisampling(description.Format, sampleCount))
            throw new D3D11Exception($"The {description.Format} format does not support {sampleCount}x multisampling on this device.");
        Texture2DDesc textureDescription = new()
        {
            Width = (uint)description.Extent.Width,
            Height = (uint)description.Extent.Height,
            MipLevels = Math.Max(1u, description.MipLevels),
            ArraySize = arrayLayers,
            Format = D3D11Map.ResourceFormat(description.Format),
            SampleDesc = new Silk.NET.DXGI.SampleDesc { Count = sampleCount, Quality = 0 },
            Usage = Usage.Default,
            BindFlags = D3D11Map.TextureBindFlags(usage, D3D11Map.IsDepth(description.Format)),
            CPUAccessFlags = 0,
            MiscFlags = description.Dimension == TextureDimension.Cube ? (uint)ResourceMiscFlag.Texturecube : 0u,
        };
        ID3D11Texture2D* pointer = null;
        int result = DevicePointer->CreateTexture2D(&textureDescription, (SubresourceData*)null, &pointer);
        if (result < 0)
            throw new D3D11Exception($"CreateTexture2D failed with HRESULT 0x{result:X8}: {description.Format} " +
                $"{description.Extent.Width}x{description.Extent.Height} layers={arrayLayers} mips={textureDescription.MipLevels} " +
                $"samples={sampleCount} usage={description.Usage}", result);
        ComPtr<ID3D11Resource> texture = default;
        texture.Handle = (ID3D11Resource*)pointer;
        return new D3D11Texture(this, texture, description with { Usage = usage }, arrayLayers);
    }

    private ITexture CreateVolumeTexture(in TextureDescription description)
    {
        if (description.SampleCount != 1 || description.ArrayLayers > 1 || description.Format.IsDepth())
            throw new D3D11Exception("Direct3D 11 volume textures cannot be multisampled, layered, or use depth formats.");
        Texture3DDesc nativeDescription = new()
        {
            Width = (uint)description.Extent.Width,
            Height = (uint)description.Extent.Height,
            Depth = Math.Max(1u, description.Depth),
            MipLevels = Math.Max(1u, description.MipLevels),
            Format = D3D11Map.ResourceFormat(description.Format),
            Usage = Usage.Default,
            BindFlags = D3D11Map.TextureBindFlags(description.Usage, false),
        };
        ID3D11Texture3D* pointer = null;
        D3D11Map.Throw(DevicePointer->CreateTexture3D(&nativeDescription, (SubresourceData*)null, &pointer), "CreateTexture3D");
        ComPtr<ID3D11Resource> texture = default;
        texture.Handle = (ID3D11Resource*)pointer;
        return new D3D11Texture(this, texture, description, 1);
    }

    public bool SupportsMultisampling(TextureFormat format, uint sampleCount)
    {
        if (sampleCount <= 1)
            return true;
        if (sampleCount is not (2 or 4 or 8 or 16))
            return false;
        uint qualityLevels = 0;
        if (DevicePointer->CheckMultisampleQualityLevels(D3D11Map.Format(format), sampleCount, &qualityLevels) >= 0)
            return qualityLevels > 0;
        return false;
    }

    public ITextureView CreateTextureView(ITexture texture, TextureViewType type) =>
        CreateTextureView(texture, new TextureViewDescription { Type = type });

    public ITextureView CreateTextureView(ITexture texture, in TextureViewDescription description) =>
        texture is D3D11Texture d3d11
            ? new D3D11TextureView(this, d3d11, description)
            : throw new D3D11Exception("Texture was created by another backend.");

    public ISampler CreateSampler(in SamplerDescription description)
    {
        SamplerDesc samplerDescription = new()
        {
            Filter = D3D11Map.SamplerFilter(description.MagFilter, description.MinFilter, description.CompareEnabled, description.MaxAnisotropy),
            AddressU = D3D11Map.Address(description.AddressMode),
            AddressV = D3D11Map.Address(description.AddressMode),
            AddressW = D3D11Map.Address(description.AddressMode),
            MipLODBias = 0,
            MaxAnisotropy = Math.Max(1u, description.MaxAnisotropy),
            ComparisonFunc = description.CompareEnabled ? D3D11Map.Comparison(description.CompareOp) : ComparisonFunc.Never,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* pointer = null;
        D3D11Map.Throw(DevicePointer->CreateSamplerState(&samplerDescription, &pointer), "CreateSamplerState");
        ComPtr<ID3D11SamplerState> sampler = default;
        sampler.Handle = pointer;
        return new D3D11Sampler(sampler, description);
    }

    public IShaderProgram CreateShaderProgram(in ShaderProgramDescription description) => new D3D11ShaderProgram(this, description);

    public IGraphicsPipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description)
    {
        D3D11ShaderProgram program = description.ShaderProgram as D3D11ShaderProgram
            ?? throw new D3D11Exception("Shader program was created by another backend.");
        if (program.VertexShader is null || program.PixelShader is null)
            throw new D3D11Exception($"Graphics pipeline '{description.Name}' requires vertex and fragment stages.");
        ComPtr<ID3D11InputLayout> inputLayout = BuildInputLayout(program, description.VertexLayouts);
        RasterizerDesc rasterizerDescription = new()
        {
            FillMode = D3D11Map.Fill(description.PolygonMode),
            CullMode = D3D11Map.Cull(description.CullMode),
            FrontCounterClockwise = description.FrontFace == FrontFace.CounterClockwise,
            DepthBias = description.DepthBiasEnabled ? (int)description.DepthBiasConstant : 0,
            DepthBiasClamp = 0,
            SlopeScaledDepthBias = description.DepthBiasSlope,
            DepthClipEnable = true,
            ScissorEnable = true,
            MultisampleEnable = description.SampleCount > 1,
            AntialiasedLineEnable = false,
        };
        ID3D11RasterizerState* rasterizerPointer = null;
        D3D11Map.Throw(DevicePointer->CreateRasterizerState(&rasterizerDescription, &rasterizerPointer),
            $"CreateRasterizerState '{description.Name}'");
        ComPtr<ID3D11RasterizerState> rasterizer = default;
        rasterizer.Handle = rasterizerPointer;
        DepthStencilDesc depthDescription = new()
        {
            DepthEnable = description.DepthTest,
            DepthWriteMask = description.DepthWrite ? DepthWriteMask.All : DepthWriteMask.Zero,
            DepthFunc = D3D11Map.Comparison(description.DepthCompare),
            StencilEnable = description.StencilTest,
            StencilReadMask = (byte)description.StencilFront.CompareMask,
            StencilWriteMask = (byte)description.StencilFront.WriteMask,
            FrontFace = StencilFace(description.StencilFront),
            BackFace = StencilFace(description.StencilBack),
        };
        ID3D11DepthStencilState* depthPointer = null;
        D3D11Map.Throw(DevicePointer->CreateDepthStencilState(&depthDescription, &depthPointer),
            $"CreateDepthStencilState '{description.Name}'");
        ComPtr<ID3D11DepthStencilState> depthStencil = default;
        depthStencil.Handle = depthPointer;
        BlendDesc blendDescription = new()
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false,
        };
        RenderTargetBlendDesc blend = new()
        {
            BlendEnable = description.BlendMode != BlendMode.None,
            SrcBlend = D3D11Map.SourceBlend(description.BlendMode),
            DestBlend = D3D11Map.DestinationBlend(description.BlendMode),
            BlendOp = BlendOp.Add,
            SrcBlendAlpha = D3D11Map.SourceBlendAlpha(description.BlendMode),
            DestBlendAlpha = D3D11Map.DestinationBlendAlpha(description.BlendMode),
            BlendOpAlpha = BlendOp.Add,
            RenderTargetWriteMask = (byte)ColorWriteEnable.All,
        };
        for (int index = 0; index < 8; index++)
            blendDescription.RenderTarget[index] = blend;
        ID3D11BlendState* blendPointer = null;
        D3D11Map.Throw(DevicePointer->CreateBlendState(&blendDescription, &blendPointer),
            $"CreateBlendState '{description.Name}'");
        ComPtr<ID3D11BlendState> blendState = default;
        blendState.Handle = blendPointer;
        return new D3D11GraphicsPipeline(program, inputLayout, rasterizer, depthStencil, blendState, description.Topology,
            description.VertexLayouts.Count > 0 ? description.VertexLayouts[0].Stride : 0, description.DepthWrite);
    }

    public IComputePipeline CreateComputePipeline(in ComputePipelineDescription description)
    {
        D3D11ShaderProgram program = description.ShaderProgram as D3D11ShaderProgram
            ?? throw new D3D11Exception("Shader program was created by another backend.");
        if (program.ComputeShader is null)
            throw new D3D11Exception($"Compute pipeline '{description.Name}' requires a compute stage.");
        return new D3D11ComputePipeline(program);
    }

    public ICommandBuffer CreateCommandBuffer() => new D3D11CommandBuffer(this);

    public void UploadBufferData(IBuffer buffer, ReadOnlySpan<byte> data, ulong bufferOffset = 0)
    {
        D3D11Buffer destination = (D3D11Buffer)buffer;
        if (data.Length == 0)
            return;
        if (bufferOffset > destination.Size || (ulong)data.Length > destination.Size - bufferOffset)
            throw new ArgumentOutOfRangeException(nameof(bufferOffset));
        if (destination.IsCpuUploadOnly)
        {
            destination.WriteUploadData(data, bufferOffset);
            return;
        }
        if (destination.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly)
        {
            MappedSubresource mapped = default;
            Silk.NET.Direct3D11.Map mapType = bufferOffset == 0 ? Silk.NET.Direct3D11.Map.WriteDiscard : Silk.NET.Direct3D11.Map.WriteNoOverwrite;
            D3D11Map.Throw(_contextPointer->Map(destination.Resource, 0, mapType, 0, &mapped), "Map buffer");
            try
            {
                data.CopyTo(new Span<byte>((byte*)mapped.PData + bufferOffset, data.Length));
            }
            finally
            {
                _contextPointer->Unmap(destination.Resource, 0);
            }
            return;
        }
        if (destination.Memory == MemoryUsage.GpuToCpu)
            throw new D3D11Exception("Readback buffers cannot be uploaded.");
        UploadDefaultBuffer(destination, data, bufferOffset);
    }

    private void UploadDefaultBuffer(D3D11Buffer destination, ReadOnlySpan<byte> data, ulong bufferOffset)
    {
        if (destination.UniformData is { } uniformData)
        {
            data.CopyTo(uniformData.AsSpan(checked((int)bufferOffset)));
            fixed (byte* source = uniformData)
                _contextPointer->UpdateSubresource(destination.Resource, 0, null, source, 0, 0);
            return;
        }
        Box box = new()
        {
            Left = checked((uint)bufferOffset),
            Right = checked((uint)(bufferOffset + (ulong)data.Length)),
            Top = 0,
            Bottom = 1,
            Front = 0,
            Back = 1,
        };
        fixed (byte* source = data)
            _contextPointer->UpdateSubresource(destination.Resource, 0, &box, source, 0, 0);
    }

    public void UploadTextureData(ITexture texture, ReadOnlySpan<byte> data) =>
        UploadTextureSubresources(texture, [new TextureSubresourceData { MipLevel = 0, ArrayLayer = 0, Data = data.ToArray() }]);

    public void UploadTextureSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources)
    {
        D3D11Texture destination = texture as D3D11Texture ?? throw new D3D11Exception("Texture was created by another backend.");
        if (destination.IsMultisampled)
            throw new NotSupportedException("Direct3D 11 cannot upload pixel data to a multisampled texture.");
        TextureUploadValidation.ValidateSubresources(destination, subresources);
        foreach (TextureSubresourceData subresource in subresources)
        {
            uint width = Math.Max(1u, destination.Width >> (int)subresource.MipLevel);
            uint height = Math.Max(1u, destination.Height >> (int)subresource.MipLevel);
            ReadOnlySpan<byte> source = subresource.Data.Span;
            uint rowPitch = destination.Format.RowBytes(width);
            uint subresourceIndex = destination.SubresourceIndex(subresource.MipLevel, subresource.ArrayLayer);
            fixed (byte* pointer = source)
            {
                _contextPointer->UpdateSubresource(destination.Resource, subresourceIndex, (Box*)null, pointer, rowPitch, rowPitch * height);
            }
        }
    }

    public void UploadTextureRegion(ITexture texture, uint mipLevel, uint arrayLayer, uint x, uint y, uint width, uint height, ReadOnlySpan<byte> data)
    {
        D3D11Texture destination = texture as D3D11Texture ?? throw new D3D11Exception("Texture was created by another backend.");
        if (destination.IsMultisampled)
            throw new NotSupportedException("Direct3D 11 cannot upload pixel data to a multisampled texture.");
        TextureUploadValidation.ValidateRegion(destination, mipLevel, arrayLayer, x, y, width, height, data);
        uint rowPitch = destination.Format.RowBytes(width);
        Box box = new() { Left = x, Top = y, Front = 0, Right = checked(x + width), Bottom = checked(y + height), Back = 1 };
        uint subresourceIndex = destination.SubresourceIndex(mipLevel, arrayLayer);
        fixed (byte* pointer = data)
            _contextPointer->UpdateSubresource(destination.Resource, subresourceIndex, &box, pointer, rowPitch, checked(rowPitch * height));
    }

    public void FlushUploads() => _contextPointer->Flush();

    public void Submit(ICommandBuffer commandBuffer) => ((D3D11CommandBuffer)commandBuffer).Execute();

    public void WaitIdle()
    {
        if (_idleQuery.Handle is null)
        {
            QueryDesc description = new() { Query = Query.Event, MiscFlags = 0 };
            _idleQuery = CreateQuery(&description);
        }
        _contextPointer->End((ID3D11Asynchronous*)_idleQuery.Handle);
        _contextPointer->Flush();
        WaitForQuery(_idleQuery);
    }

    internal void WaitForQuery(ComPtr<ID3D11Query> query)
    {
        SpinWait wait = new();
        int result;
        while ((result = _contextPointer->GetData((ID3D11Asynchronous*)query.Handle, (void*)null, 0, 0)) == 1)
            wait.SpinOnce();
        D3D11Map.Throw(result, "GetData");
    }

    internal ComPtr<ID3D11Query> CreateEventQuery(string operation)
    {
        QueryDesc description = new() { Query = Query.Event, MiscFlags = 0 };
        try
        {
            return CreateQuery(&description);
        }
        catch (Exception exception)
        {
            throw new D3D11Exception($"{operation} failed: {exception.Message}", exception.HResult);
        }
    }

    private ComPtr<ID3D11Query> CreateQuery(QueryDesc* description)
    {
        ID3D11Query* pointer = null;
        D3D11Map.Throw(DevicePointer->CreateQuery(description, &pointer), "CreateQuery");
        ComPtr<ID3D11Query> query = default;
        query.Handle = pointer;
        return query;
    }

    private static DepthStencilopDesc StencilFace(StencilFaceState state) => new()
    {
        StencilFailOp = D3D11Map.Stencil(state.Fail),
        StencilDepthFailOp = D3D11Map.Stencil(state.Fail),
        StencilPassOp = D3D11Map.Stencil(state.Pass),
        StencilFunc = D3D11Map.Comparison(state.Compare),
    };

    private ComPtr<ID3D11InputLayout> BuildInputLayout(D3D11ShaderProgram program, IReadOnlyList<VertexLayoutDescription> layouts)
    {
        ComPtr<ID3D11InputLayout> layout = default;
        ShaderStageCode? vertex = program.FindStage(ShaderStage.Vertex);
        if (vertex is null || layouts.Count == 0 || program.Reflection.Inputs.Count == 0)
            return layout;
        VertexLayoutDescription vertexLayout = layouts[0];
        List<byte[]> names = [];
        List<InputElementDesc> elements = [];
        foreach (ShaderVertexInput input in program.Reflection.Inputs.OrderBy(candidate => candidate.Location))
        {
            if (input.Location >= vertexLayout.Attributes.Count)
                break;
            VertexAttributeDescription attribute = vertexLayout.Attributes[(int)input.Location];
            names.Add(Encoding.ASCII.GetBytes(input.Semantic + "\0"));
            elements.Add(new InputElementDesc
            {
                SemanticName = null,
                SemanticIndex = input.SemanticIndex,
                Format = D3D11Map.VertexFormat(attribute.Format),
                InputSlot = 0,
                AlignedByteOffset = attribute.Offset,
                InputSlotClass = InputClassification.PerVertexData,
                InstanceDataStepRate = 0,
            });
        }
        if (elements.Count == 0)
            return layout;
        List<GCHandle> handles = [];
        try
        {
            InputElementDesc[] array = [.. elements];
            for (int index = 0; index < array.Length; index++)
            {
                GCHandle handle = GCHandle.Alloc(names[index], GCHandleType.Pinned);
                handles.Add(handle);
                array[index].SemanticName = (byte*)handle.AddrOfPinnedObject();
            }
            byte[] bytecode = vertex.Bytecode;
            fixed (InputElementDesc* elementPointer = array)
            fixed (byte* bytecodePointer = bytecode)
            {
                ID3D11InputLayout* pointer = null;
                D3D11Map.Throw(DevicePointer->CreateInputLayout(elementPointer, (uint)array.Length, bytecodePointer, (nuint)bytecode.Length, &pointer),
                    $"CreateInputLayout '{program.Name}'");
                layout.Handle = pointer;
            }
        }
        finally
        {
            foreach (GCHandle handle in handles)
                handle.Free();
        }
        return layout;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _depthResolve?.Dispose();
        _idleQuery.Dispose();
        _adapter.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}

internal sealed class D3D11MemoryAllocator : IMemoryAllocator
{
    private ulong _allocated;

    public ulong UsedMemory => _allocated;

    public ulong AllocatedMemory => _allocated;

    internal void Note(ulong bytes) => _allocated += bytes;

    internal void Release(ulong bytes) => _allocated -= Math.Min(_allocated, bytes);

    public void Dispose()
    {
    }
}
