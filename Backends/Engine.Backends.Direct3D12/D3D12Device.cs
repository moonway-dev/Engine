using System.Runtime.InteropServices;
using System.Text;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12Device : IDevice
{
    private readonly ILogger? _log;
    private readonly ComPtr<ID3D12Device> _device;
    private readonly ComPtr<ID3D12Device5> _device5;
    private readonly ComPtr<ID3D12CommandQueue> _queue;
    private readonly ComPtr<Silk.NET.DXGI.IDXGIAdapter3> _adapter;
    private ComPtr<ID3D12CommandAllocator> _uploadAllocator;
    private ComPtr<ID3D12GraphicsCommandList> _uploadList;
    private bool _uploadListCreated;
    private readonly ComPtr<ID3D12Fence> _uploadFence;
    private readonly List<ComPtr<ID3D12Resource>> _staging = [];
    private ulong _uploadFenceValue;
    private readonly ComPtr<ID3D12Fence> _submitFence;
    private readonly AutoResetEvent _fenceEvent = new(false);
    private ulong _submitFenceValue;
    private readonly List<(ComPtr<ID3D12GraphicsCommandList> List, ComPtr<ID3D12CommandAllocator> Allocator, ulong Fence)> _pendingCommandBuffers = [];
    private readonly List<(ComPtr<ID3D12Resource> Resource, ulong Fence, int RenderTarget, int DepthStencil, Action? Completion)> _pendingReleases = [];
    private bool _disposed;

    public D3D12Device(ILogger? log, ComPtr<ID3D12Device> device, ComPtr<ID3D12CommandQueue> queue,
        ComPtr<Silk.NET.DXGI.IDXGIAdapter1> adapter, FeatureInfo features)
    {
        _log = log;
        _device = device;
        _device5 = D3D12RayTracingOperations.QueryDevice5(device);
        _queue = queue;
        _adapter = adapter.Handle is null ? default : D3D12RayTracingOperations.QueryInterface<Silk.NET.DXGI.IDXGIAdapter3>(
            adapter.Handle, typeof(Silk.NET.DXGI.IDXGIAdapter3).GUID);
        Features = features;
        Descriptors = new D3D12DescriptorAllocator(device);
        D3D12Map.Throw(device.CreateFence(0, FenceFlags.None, out _uploadFence), "CreateFence (upload)");
        D3D12Map.Throw(device.CreateFence(0, FenceFlags.None, out _submitFence), "CreateFence (submit)");
    }

    public string Name => Features.DeviceName;

    internal ILogger? Logger => _log;

    public FeatureInfo Features { get; }

    public ShaderTargetInfo ShaderTarget => ShaderTargetInfo.Dxil;

    public IMemoryAllocator MemoryAllocator { get; } = new D3D12MemoryAllocator();

    internal ComPtr<ID3D12Device> Device => _device;

    internal ComPtr<ID3D12Device5> Device5 => _device5;

    private ComPtr<ID3D12CommandSignature> _drawSignature;
    private ComPtr<ID3D12CommandSignature> _drawIndexedSignature;
    private ComPtr<ID3D12CommandSignature> _dispatchSignature;

    internal ComPtr<ID3D12CommandSignature> DrawCommandSignature =>
        CommandSignature(ref _drawSignature, IndirectArgumentType.Draw, Engine.RHI.DrawIndirectArguments.SizeInBytes);

    internal ComPtr<ID3D12CommandSignature> DrawIndexedCommandSignature =>
        CommandSignature(ref _drawIndexedSignature, IndirectArgumentType.DrawIndexed,
            Engine.RHI.DrawIndexedIndirectArguments.SizeInBytes);

    internal ComPtr<ID3D12CommandSignature> DispatchCommandSignature =>
        CommandSignature(ref _dispatchSignature, IndirectArgumentType.Dispatch,
            Engine.RHI.DispatchIndirectArguments.SizeInBytes);

    private unsafe ComPtr<ID3D12CommandSignature> CommandSignature(
        ref ComPtr<ID3D12CommandSignature> signature,
        IndirectArgumentType type,
        uint stride)
    {
        if (signature.Handle is not null)
            return signature;
        using ComPtr<ID3D12Device10> device = D3D12RayTracingOperations.QueryInterface<ID3D12Device10>(_device.Handle,
            typeof(ID3D12Device10).GUID);
        if (device.Handle is null)
            throw new NotSupportedException("Indirect draws require the ID3D12Device10 interface.");
        IndirectArgumentDesc argument = new() { Type = type };
        CommandSignatureDesc description = new()
        {
            ByteStride = stride,
            NumArgumentDescs = 1,
            PArgumentDescs = &argument,
            NodeMask = 0,
        };
        Guid iid = typeof(ID3D12CommandSignature).GUID;
        void* created = null;
        D3D12Map.Throw(device.CreateCommandSignature(&description, (ID3D12RootSignature*)null, &iid, &created),
            "CreateCommandSignature");
        if (created is null)
            throw new D3D12Exception("CreateCommandSignature returned no signature.");
        ComPtr<ID3D12CommandSignature> wrapper = default;
        wrapper.Handle = (ID3D12CommandSignature*)created;
        signature = wrapper;
        return signature;
    }

    internal ulong CompletedSubmissions => _submitFence.GetCompletedValue();

    internal void DeferRelease(ComPtr<ID3D12Resource> resource, int renderTargetIndex = -1, int depthStencilIndex = -1, Action? completion = null) =>
        _pendingReleases.Add((resource, _submitFenceValue + 1, renderTargetIndex, depthStencilIndex, completion));

    internal void CollectReleases(ulong completed)
    {
        for (int index = _pendingReleases.Count - 1; index >= 0; index--)
        {
            if (_pendingReleases[index].Fence > completed)
                continue;
            ReleasePending(index);
            _pendingReleases.RemoveAt(index);
        }
    }

    internal void ReleasePendingResources()
    {
        WaitIdle();
        for (int index = _pendingReleases.Count - 1; index >= 0; index--)
            ReleasePending(index);
        _pendingReleases.Clear();
    }

    private void ReleasePending(int index)
    {
        _pendingReleases[index].Resource.Dispose();
        _pendingReleases[index].Completion?.Invoke();
        if (_pendingReleases[index].RenderTarget >= 0)
            Descriptors.FreeRenderTarget(_pendingReleases[index].RenderTarget);
        if (_pendingReleases[index].DepthStencil >= 0)
            Descriptors.FreeDepthStencil(_pendingReleases[index].DepthStencil);
    }

    internal D3D12DescriptorAllocator Descriptors { get; }

    internal ComPtr<ID3D12CommandQueue> Queue => _queue;

    public IReadOnlyList<GpuMemoryHeapBudget> QueryGpuMemoryBudget()
    {
        if (_adapter.Handle is null)
            return [];
        List<GpuMemoryHeapBudget> budgets = [];
        AddMemoryBudget(budgets, Silk.NET.DXGI.MemorySegmentGroup.Local, GpuMemoryHeapKind.Local, 0, requireUsage: false);
        AddMemoryBudget(budgets, Silk.NET.DXGI.MemorySegmentGroup.NonLocal, GpuMemoryHeapKind.NonLocal, 1, requireUsage: true);
        return budgets;
    }

    private void AddMemoryBudget(List<GpuMemoryHeapBudget> budgets, Silk.NET.DXGI.MemorySegmentGroup group,
        GpuMemoryHeapKind kind, int heapIndex, bool requireUsage)
    {
        Silk.NET.DXGI.QueryVideoMemoryInfo info = default;
        if (_adapter.Handle->QueryVideoMemoryInfo(0, group, &info) >= 0 && (!requireUsage || info.Budget != 0 || info.CurrentUsage != 0))
            budgets.Add(new GpuMemoryHeapBudget(heapIndex, kind, info.Budget, info.CurrentUsage));
    }

    public bool IsGpuMemoryAllocationFailure(Exception exception) =>
        exception is OutOfMemoryException || exception is D3D12Exception && exception.HResult == unchecked((int)0x8007000E);

    public IBuffer CreateBuffer(in BufferDescription description)
    {
        (HeapType heapType, ResourceStates initialState) = description.Memory switch
        {
            MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly => (HeapType.Upload, ResourceStates.GenericRead),
            MemoryUsage.GpuToCpu => (HeapType.Readback, ResourceStates.CopyDest),
            _ => (HeapType.Default, D3D12Map.BufferStates(description.Usage)),
        };
        HeapProperties properties = new() { Type = heapType };
        ulong bufferSize = (description.Usage & BufferUsage.Uniform) != 0 ? (description.Size + 255) & ~255ul : description.Size;
        ResourceDesc resourceDescription = D3D12Map.BufferDesc(bufferSize);
        ResourceFlags flags = ResourceFlags.None;
        if (heapType == HeapType.Default && (description.Usage & (BufferUsage.Storage | BufferUsage.AccelerationStructureStorage | BufferUsage.AccelerationStructureBuildInput | BufferUsage.ShaderBindingTable)) != 0)
            flags = ResourceFlags.AllowUnorderedAccess;
        resourceDescription.Flags = flags;
        int result = _device.CreateCommittedResource(ref properties, HeapFlags.None, ref resourceDescription,
            initialState, (ClearValue*)null, out ComPtr<ID3D12Resource> resource);
        if (result < 0)
        {
            D3D12Debug.Dump();
            int removedReason = _device.GetDeviceRemovedReason();
            string reason = removedReason < 0 ? $" Device removed reason: 0x{removedReason:X8}." : string.Empty;
            throw new D3D12Exception($"CreateCommittedResource (buffer) failed with HRESULT 0x{result:X8}.{reason} " +
                $"size={bufferSize} usage={description.Usage} memory={description.Memory} state={initialState} flags={resourceDescription.Flags}.", result);
        }
        return new D3D12Buffer(resource, description.Usage, description.Memory, bufferSize, (D3D12MemoryAllocator)MemoryAllocator, this)
        {
            State = initialState,
            InitialState = initialState,
        };
    }

    public ITexture CreateTexture(in TextureDescription description) =>
        TextureMemoryBudget.Create(this, description, CreateTextureCore);

    private ITexture CreateTextureCore(TextureDescription description)
    {
        ResourceDesc resourceDescription = D3D12Map.TextureDesc(description);
        bool depth = D3D12Map.IsDepthFormat(description.Format);
        ResourceStates initialState = ResourceStates.Common;
        if ((description.Usage & TextureUsage.ColorAttachment) != 0)
            initialState = ResourceStates.RenderTarget;
        else if (depth)
            initialState = ResourceStates.DepthWrite;
        HeapProperties properties = new() { Type = HeapType.Default };
        int textureResult = _device.CreateCommittedResource(ref properties, HeapFlags.None, ref resourceDescription,
            initialState, (ClearValue*)null, out ComPtr<ID3D12Resource> resource);
        if (textureResult < 0)
        {
            D3D12Debug.Dump();
            int removedReason = _device.GetDeviceRemovedReason();
            string reason = removedReason < 0 ? $" Device removed reason: 0x{removedReason:X8}." : string.Empty;
            throw new D3D12Exception($"CreateCommittedResource (texture) failed with HRESULT 0x{textureResult:X8}.{reason} " +
                $"{description.Dimension} {description.Extent.Width}x{description.Extent.Height}x{description.Depth} " +
                $"layers={description.ArrayLayers} mips={description.MipLevels} samples={description.SampleCount} " +
                $"format={description.Format} usage={description.Usage} " +
                $"d3d=[{resourceDescription.Dimension} {resourceDescription.Width}x{resourceDescription.Height} depth={resourceDescription.DepthOrArraySize} mips={resourceDescription.MipLevels} fmt={resourceDescription.Format} flags={resourceDescription.Flags} state={initialState}]", textureResult);
        }
        CpuDescriptorHandle? renderTarget = null;
        CpuDescriptorHandle? depthStencil = null;
        int renderTargetIndex = -1;
        int depthStencilIndex = -1;
        bool multisampled = description.SampleCount > 1;
        if ((description.Usage & TextureUsage.ColorAttachment) != 0 && Descriptors.AllocateRenderTarget() is { } view)
        {
            renderTarget = view;
            renderTargetIndex = Descriptors.RenderTargetIndexOf(view);
            RenderTargetViewDesc viewDescription = new()
            {
                Format = D3D12Map.Format(description.Format),
                ViewDimension = multisampled ? RtvDimension.Texture2Dms : RtvDimension.Texture2D,
            };
            _device.CreateRenderTargetView(resource, ref viewDescription, view);
        }
        if (depth && Descriptors.AllocateDepthStencil() is { } depthView)
        {
            depthStencil = depthView;
            depthStencilIndex = Descriptors.DepthStencilIndexOf(depthView);
            DepthStencilViewDesc viewDescription = new()
            {
                Format = D3D12Map.Format(description.Format),
                ViewDimension = multisampled ? DsvDimension.Texture2Dms : DsvDimension.Texture2D,
            };
            _device.CreateDepthStencilView(resource, ref viewDescription, depthView);
        }
        return new D3D12Texture(resource, description, (D3D12MemoryAllocator)MemoryAllocator, renderTarget, depthStencil, depth, initialState, this)
        {
            RenderTargetIndex = renderTargetIndex,
            DepthStencilIndex = depthStencilIndex,
        };
    }

    public ITextureView CreateTextureView(ITexture texture, TextureViewType type) =>
        CreateTextureView(texture, new TextureViewDescription { Type = type });

    public ITextureView CreateTextureView(ITexture texture, in TextureViewDescription description) =>
        new D3D12TextureView(texture, description);

    public ISampler CreateSampler(in SamplerDescription description)
    {
        Silk.NET.Direct3D12.SamplerDesc sampler = new()
        {
            Filter = D3D12Map.Filter(description.MinFilter, description.MagFilter, description.CompareEnabled, description.MaxAnisotropy),
            AddressU = D3D12Map.Address(description.AddressMode),
            AddressV = D3D12Map.Address(description.AddressMode),
            AddressW = D3D12Map.Address(description.AddressMode),
            MipLODBias = 0,
            MaxAnisotropy = Math.Clamp(description.MaxAnisotropy, 1u, 16u),
            ComparisonFunc = description.CompareEnabled ? D3D12Map.Comparison(description.CompareOp) : ComparisonFunc.Always,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        };
        return new D3D12Sampler(sampler);
    }

    public IShaderProgram CreateShaderProgram(in ShaderProgramDescription description) =>
        new D3D12ShaderProgram(this, description);

    public AccelerationStructureBuildSizes GetAccelerationStructureBuildSizes(AccelerationStructureBuildDescription description)
    {
        if (_device5.Handle is null)
            throw new NotSupportedException("Acceleration structures are unavailable on this device.");
        RayTracingValidation.ValidateBuild(description, Features.RayTracing);
        RaytracingGeometryDesc[] geometries = description.Type == AccelerationStructureType.BottomLevel
            ? D3D12RayTracingOperations.CreateGeometryDescs(description)
            : [];
        fixed (RaytracingGeometryDesc* geometryPointer = geometries)
        {
            BuildRaytracingAccelerationStructureInputs inputs = D3D12RayTracingOperations.CreateInputs(description, geometryPointer);
            RaytracingAccelerationStructurePrebuildInfo info = default;
            _device5.GetRaytracingAccelerationStructurePrebuildInfo(&inputs, &info);
            if (info.ResultDataMaxSizeInBytes == 0)
                throw new D3D12Exception($"GetRaytracingAccelerationStructurePrebuildInfo ('{description.Type}') returned zero storage size.");
            return new AccelerationStructureBuildSizes(info.ResultDataMaxSizeInBytes, info.ScratchDataSizeInBytes, info.UpdateScratchDataSizeInBytes);
        }
    }

    public IAccelerationStructure CreateAccelerationStructure(AccelerationStructureType type, ulong size)
    {
        if (_device5.Handle is null)
            throw new NotSupportedException("Acceleration structures are unavailable on this device.");
        if (size == 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Acceleration structure storage size must be non-zero.");
        ulong aligned = (size + 255) & ~255ul;
        HeapProperties properties = new() { Type = HeapType.Default };
        ResourceDesc resourceDescription = D3D12Map.BufferDesc(aligned);
        resourceDescription.Flags = ResourceFlags.AllowUnorderedAccess;
        D3D12Map.Throw(_device.CreateCommittedResource(ref properties, HeapFlags.None, ref resourceDescription,
            ResourceStates.RaytracingAccelerationStructure, (ClearValue*)null, out ComPtr<ID3D12Resource> resource),
            "CreateCommittedResource (acceleration structure)");
        return new D3D12AccelerationStructure(this, resource, type, aligned);
    }

    public IRayTracingPipeline CreateRayTracingPipeline(RayTracingPipelineDescription description)
    {
        if (_device5.Handle is null)
            throw new NotSupportedException("Ray tracing pipelines are unavailable on this device.");
        D3D12ShaderProgram program = description.ShaderProgram as D3D12ShaderProgram
            ?? throw new D3D12Exception("Shader program was created by another backend.");
        RayTracingValidation.ValidateGroups(description, program.Stages.Select(stage => stage.Stage).ToArray(), Features.RayTracing);
        (ComPtr<ID3D12StateObject> stateObject, string[] groupExports) = D3D12RayTracingOperations.CreateStateObject(_device5, description, program);
        return new D3D12RayTracingPipeline(stateObject, description, program, groupExports);
    }

    public bool SupportsMultisampling(TextureFormat format, uint sampleCount)
    {
        if (sampleCount <= 1)
            return true;
        FeatureDataMultisampleQualityLevels levels = new()
        {
            Format = D3D12Map.Format(format),
            SampleCount = sampleCount,
            Flags = MultisampleQualityLevelFlags.None,
        };
        return _device.CheckFeatureSupport(Feature.MultisampleQualityLevels, &levels,
            (uint)sizeof(FeatureDataMultisampleQualityLevels)) >= 0 && levels.NumQualityLevels > 0;
    }

    public IGraphicsPipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description)
    {
        D3D12ShaderProgram program = description.ShaderProgram as D3D12ShaderProgram
            ?? throw new D3D12Exception("Shader program was created by another backend.");
        ShaderStageCode? vertex = program.Stages.FirstOrDefault(stage => stage.Stage == ShaderStage.Vertex);
        ShaderStageCode? pixel = program.Stages.FirstOrDefault(stage => stage.Stage == ShaderStage.Fragment);
        GraphicsPipelineStateDesc pipeline = new()
        {
            PRootSignature = program.RootSignature.Handle,
            SampleMask = uint.MaxValue,
            NodeMask = 0,
            Flags = PipelineStateFlags.None,
            PrimitiveTopologyType = D3D12Map.TopologyType(description.Topology),
            SampleDesc = D3D12Map.SampleDesc(description.SampleCount),
            IBStripCutValue = IndexBufferStripCutValue.ValueDisabled,
            RasterizerState = new RasterizerDesc
            {
                FillMode = FillMode.Solid,
                CullMode = description.CullMode switch
                {
                    RHI.CullMode.None => Silk.NET.Direct3D12.CullMode.None,
                    RHI.CullMode.Front => Silk.NET.Direct3D12.CullMode.Front,
                    _ => Silk.NET.Direct3D12.CullMode.Back,
                },
                FrontCounterClockwise = description.FrontFace == RHI.FrontFace.CounterClockwise,
                DepthClipEnable = true,
                MultisampleEnable = description.SampleCount > 1,
                DepthBias = description.DepthBiasEnabled ? (int)description.DepthBiasConstant : 0,
                SlopeScaledDepthBias = description.DepthBiasSlope,
                DepthBiasClamp = 0,
                ForcedSampleCount = 0,
            },
            DepthStencilState = new DepthStencilDesc
            {
                DepthEnable = description.DepthTest,
                DepthWriteMask = description.DepthWrite ? DepthWriteMask.All : DepthWriteMask.Zero,
                DepthFunc = D3D12Map.Comparison(description.DepthCompare),
                StencilEnable = description.StencilTest,
                StencilReadMask = (byte)description.StencilFront.CompareMask,
                StencilWriteMask = (byte)description.StencilFront.WriteMask,
                FrontFace = new DepthStencilopDesc
                {
                    StencilFailOp = D3D12Map.Stencil(description.StencilFront.Fail),
                    StencilDepthFailOp = D3D12Map.Stencil(description.StencilFront.Fail),
                    StencilPassOp = D3D12Map.Stencil(description.StencilFront.Pass),
                    StencilFunc = D3D12Map.Comparison(description.StencilFront.Compare),
                },
                BackFace = new DepthStencilopDesc
                {
                    StencilFailOp = D3D12Map.Stencil(description.StencilBack.Fail),
                    StencilDepthFailOp = D3D12Map.Stencil(description.StencilBack.Fail),
                    StencilPassOp = D3D12Map.Stencil(description.StencilBack.Pass),
                    StencilFunc = D3D12Map.Comparison(description.StencilBack.Compare),
                },
            },
        };
        BlendDesc blend = new()
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false,
        };
        blend.RenderTarget[0] = new RenderTargetBlendDesc
        {
            BlendEnable = description.BlendMode != BlendMode.None,
            LogicOpEnable = false,
            SrcBlend = SourceBlend(description.BlendMode),
            DestBlend = DestinationBlend(description.BlendMode),
            BlendOp = BlendOp.Add,
            SrcBlendAlpha = SourceBlendAlpha(description.BlendMode),
            DestBlendAlpha = DestinationBlendAlpha(description.BlendMode),
            BlendOpAlpha = BlendOp.Add,
            LogicOp = LogicOp.Noop,
            RenderTargetWriteMask = 0xF,
        };
        pipeline.BlendState = blend;
        pipeline.NumRenderTargets = (uint)description.ColorAttachmentFormats.Count;
        for (int index = 0; index < description.ColorAttachmentFormats.Count && index < 8; index++)
            pipeline.RTVFormats[index] = D3D12Map.Format(description.ColorAttachmentFormats[index]);
        pipeline.DSVFormat = description.DepthAttachmentFormat is { } depthFormat
            ? D3D12Map.Format(depthFormat) : Silk.NET.DXGI.Format.FormatUnknown;
        List<GCHandle> handles = [];
        try
        {
            byte[]? vertexBytes = vertex?.Bytecode;
            byte[]? pixelBytes = pixel?.Bytecode;
            fixed (byte* vertexPointer = vertexBytes)
            fixed (byte* pixelPointer = pixelBytes)
            {
                pipeline.VS = vertexBytes is null ? default : new ShaderBytecode
                {
                    PShaderBytecode = vertexPointer,
                    BytecodeLength = (nuint)vertexBytes.Length,
                };
                pipeline.PS = pixelBytes is null ? default : new ShaderBytecode
                {
                    PShaderBytecode = pixelPointer,
                    BytecodeLength = (nuint)pixelBytes.Length,
                };
                pipeline.InputLayout = BuildInputLayout(program.Reflection, description.VertexLayouts, handles);
                int graphicsResult = _device.CreateGraphicsPipelineState(ref pipeline, out ComPtr<ID3D12PipelineState> state);
                if (graphicsResult < 0)
                    throw new D3D12Exception($"CreateGraphicsPipelineState failed with HRESULT 0x{graphicsResult:X8} for '{program.Name}' " +
                        $"stages={string.Join(",", program.Stages.Select(stage => stage.Stage + ":" + stage.Kind + ":" + stage.Bytecode.Length + ":" + stage.EntryPoint))} " +
                        $"rt={description.ColorAttachmentFormats.Count} depth={description.DepthAttachmentFormat} " +
                        $"inputs={program.Reflection.Inputs.Count} layouts={description.VertexLayouts.Count}", graphicsResult);
                return new D3D12GraphicsPipeline(program, state, description.VertexLayouts.Count > 0 ? description.VertexLayouts[0].Stride : 0, D3D12Map.Topology(description.Topology));
            }
        }
        finally
        {
            foreach (GCHandle handle in handles)
                handle.Free();
        }
    }

    public IComputePipeline CreateComputePipeline(in ComputePipelineDescription description)
    {
        D3D12ShaderProgram program = description.ShaderProgram as D3D12ShaderProgram
            ?? throw new D3D12Exception("Shader program was created by another backend.");
        ShaderStageCode? compute = program.Stages.FirstOrDefault(stage => stage.Stage == ShaderStage.Compute);
        byte[]? bytes = compute?.Bytecode;
        fixed (byte* pointer = bytes)
        {
            ComputePipelineStateDesc pipeline = new()
            {
                PRootSignature = program.RootSignature.Handle,
                CS = bytes is null ? default : new ShaderBytecode { PShaderBytecode = pointer, BytecodeLength = (nuint)bytes.Length },
                NodeMask = 0,
                Flags = PipelineStateFlags.None,
            };
            int computeResult = _device.CreateComputePipelineState(ref pipeline, out ComPtr<ID3D12PipelineState> state);
            if (computeResult < 0)
                throw new D3D12Exception($"CreateComputePipelineState failed with HRESULT 0x{computeResult:X8} for '{program.Name}' " +
                    $"stages={string.Join(",", program.Stages.Select(stage => stage.Stage + ":" + stage.Kind + ":" + stage.Bytecode.Length + ":" + stage.EntryPoint))} " +
                    $"push={program.Reflection.PushConstants.Count} sets={program.Reflection.DescriptorSets.Count} " +
                    string.Join("|", program.Sets.Values.Select(set => $"set{set.SetIndex} res={set.ResourceCount} smp={set.SamplerCount} " +
                        string.Join(",", set.Ranges.Select(pair => $"{pair.Key}:{pair.Value.Base}+{pair.Value.Count}@{pair.Value.Offset}")))) +
                    " pushReg=" + (program.Reflection.PushConstants.Count > 0 ? program.Reflection.PushConstants[0].Register?.ToString() ?? "null" : "none") +
                    " bindings=" + string.Join(",", program.Reflection.DescriptorSets.SelectMany(set => set.Bindings.Select(binding => $"{set.SetIndex}/{binding.Binding}:{binding.Name}:{binding.Register?.Class}{(binding.Register is null ? "" : "+" + binding.Register.Value.Index)}"))), computeResult);
            return new D3D12ComputePipeline(program, state);
        }
    }

    public ICommandBuffer CreateCommandBuffer()
    {
        D3D12Map.Throw(_device.CreateCommandAllocator(CommandListType.Direct, out ComPtr<ID3D12CommandAllocator> allocator), "CreateCommandAllocator");
        D3D12Map.Throw(_device.CreateCommandList(0, CommandListType.Direct, allocator,
            default(ComPtr<ID3D12PipelineState>), out ComPtr<ID3D12GraphicsCommandList> list), "CreateCommandList");
        D3D12Map.Throw(list.Close(), "Close command list");
        return new D3D12CommandBuffer(this, list, allocator);
    }

    public void UploadBufferData(IBuffer buffer, ReadOnlySpan<byte> data, ulong bufferOffset = 0)
    {
        D3D12Buffer destination = (D3D12Buffer)buffer;
        if (data.Length == 0)
            return;
        if (destination.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly)
        {
            void* mapped = (void*)destination.Map();
            try
            {
                data.CopyTo(new Span<byte>((byte*)mapped + bufferOffset, data.Length));
            }
            finally
            {
                destination.Unmap();
            }
            return;
        }
        ComPtr<ID3D12Resource> staging = CreateStaging((ulong)data.Length);
        void* pointer = null;
        D3D12Map.Throw(D3D12ResourceNative.Map(staging, 0, &pointer), "Map staging buffer");
        data.CopyTo(new Span<byte>(pointer, data.Length));
        D3D12ResourceNative.Unmap(staging, 0);
        _staging.Add(staging);
        BeginUploadList();
        Transition(destination, ResourceStates.CopyDest);
        _uploadList.CopyBufferRegion(destination.Resource, bufferOffset, staging, 0, (ulong)data.Length);
        Transition(destination, destination.InitialState);
    }

    public void UploadTextureData(ITexture texture, ReadOnlySpan<byte> data) =>
        UploadTextureSubresources(texture, [new TextureSubresourceData { MipLevel = 0, ArrayLayer = 0, Data = data.ToArray() }]);

    public void UploadTextureSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources)
    {
        D3D12Texture destination = (D3D12Texture)texture;
        if (subresources.Length == 0)
            return;
        TextureUploadValidation.ValidateSubresources(destination, subresources);
        BeginUploadList();
        Transition(destination, ResourceStates.CopyDest);
        foreach (TextureSubresourceData subresource in subresources)
        {
            uint width = Math.Max(1u, destination.Width >> (int)subresource.MipLevel);
            uint height = Math.Max(1u, destination.Height >> (int)subresource.MipLevel);
            bool volume = destination.Dimension == TextureDimension.Texture3D;
            uint depth = volume ? Math.Max(1u, destination.Depth >> (int)subresource.MipLevel) : 1u;
            uint rows = destination.Format.Rows(height);
            uint rowPitch = TextureUploadValidation.AlignRowPitch(destination.Format.RowBytes(width), 1);
            ulong size = (ulong)rowPitch * rows * depth;
            ComPtr<ID3D12Resource> staging = CreateStaging(size);
            void* pointer = null;
            D3D12Map.Throw(D3D12ResourceNative.Map(staging, 0, &pointer), "Map staging texture");
            ReadOnlySpan<byte> source = subresource.Data.Span;
            int sourceRow = checked((int)destination.Format.RowBytes(width));
            for (uint slice = 0; slice < depth; slice++)
            {
                for (uint row = 0; row < rows; row++)
                {
                    int offset = (int)(((ulong)slice * rows + row) * (uint)sourceRow);
                    source.Slice(offset, sourceRow).CopyTo(new Span<byte>((byte*)pointer + ((ulong)slice * rows + row) * rowPitch, sourceRow));
                }
            }
            D3D12ResourceNative.Unmap(staging, 0);
            _staging.Add(staging);
            TextureCopyLocation sourceLocation = new()
            {
                PResource = staging.Handle,
                Type = TextureCopyType.PlacedFootprint,
                Anonymous = new TextureCopyLocationUnion
                {
                    PlacedFootprint = new PlacedSubresourceFootprint
                    {
                        Offset = 0,
                        Footprint = new SubresourceFootprint
                        {
                            Format = D3D12Map.Format(destination.Format),
                            Width = width,
                            Height = height,
                            Depth = depth,
                            RowPitch = rowPitch,
                        },
                    },
                },
            };
            TextureCopyLocation destinationLocation = new()
            {
                PResource = destination.Resource.Handle,
                Type = TextureCopyType.SubresourceIndex,
                Anonymous = new TextureCopyLocationUnion
                {
                    SubresourceIndex = volume ? subresource.MipLevel : subresource.MipLevel + subresource.ArrayLayer * destination.MipLevels,
                },
            };
            _uploadList.CopyTextureRegion(ref destinationLocation, 0, 0, 0, ref sourceLocation, (Box*)null);
        }
        Transition(destination, ResourceStates.PixelShaderResource | ResourceStates.NonPixelShaderResource);
    }

    public void UploadTextureRegion(ITexture texture, uint mipLevel, uint arrayLayer, uint x, uint y, uint width, uint height, ReadOnlySpan<byte> data)
    {
        TextureUploadValidation.ValidateRegion(texture, mipLevel, arrayLayer, x, y, width, height, data);
        if (texture is not D3D12Texture destination || destination.Dimension == TextureDimension.Texture3D)
            throw new ArgumentException("A two-dimensional Direct3D 12 texture is required.", nameof(texture));
        if (destination.Description.SampleCount > 1)
            throw new NotSupportedException("Texture region uploads require a single-sample texture.");
        uint rows = destination.Format.Rows(height);
        uint sourceRowBytes = destination.Format.RowBytes(width);
        uint rowPitch = TextureUploadValidation.AlignRowPitch(sourceRowBytes, 1);
        ComPtr<ID3D12Resource> staging = CreateStaging((ulong)rowPitch * rows);
        void* pointer = null;
        D3D12Map.Throw(D3D12ResourceNative.Map(staging, 0, &pointer), "Map staging texture");
        int sourceRow = checked((int)sourceRowBytes);
        for (uint row = 0; row < rows; row++)
            data.Slice(checked((int)row * sourceRow), sourceRow).CopyTo(new Span<byte>((byte*)pointer + (ulong)row * rowPitch, sourceRow));
        D3D12ResourceNative.Unmap(staging, 0);
        BeginUploadList();
        _staging.Add(staging);
        Transition(destination, ResourceStates.CopyDest);
        TextureCopyLocation sourceLocation = new()
        {
            PResource = staging.Handle,
            Type = TextureCopyType.PlacedFootprint,
            Anonymous = new TextureCopyLocationUnion
            {
                PlacedFootprint = new PlacedSubresourceFootprint
                {
                    Offset = 0,
                    Footprint = new SubresourceFootprint
                    {
                        Format = D3D12Map.Format(destination.Format),
                        Width = width,
                        Height = height,
                        Depth = 1,
                        RowPitch = rowPitch,
                    },
                },
            },
        };
        TextureCopyLocation destinationLocation = new()
        {
            PResource = destination.Resource.Handle,
            Type = TextureCopyType.SubresourceIndex,
            Anonymous = new TextureCopyLocationUnion { SubresourceIndex = mipLevel + arrayLayer * destination.MipLevels },
        };
        _uploadList.CopyTextureRegion(ref destinationLocation, x, y, 0, ref sourceLocation, (Box*)null);
        Transition(destination, ResourceStates.PixelShaderResource | ResourceStates.NonPixelShaderResource);
    }

    public void FlushUploads()
    {
        if (_staging.Count == 0)
            return;
        D3D12Map.Throw(_uploadList.Close(), "Close upload list");
        ID3D12CommandList* uploadPointer = (ID3D12CommandList*)_uploadList.Handle;
        _queue.ExecuteCommandLists(1, &uploadPointer);
        _uploadFenceValue++;
        D3D12Map.Throw(_queue.Signal(_uploadFence, _uploadFenceValue), "Signal upload fence");
        WaitForFence(_uploadFence, _uploadFenceValue);
        _uploadList.Dispose();
        _uploadAllocator.Dispose();
        _uploadListCreated = false;
        foreach (ComPtr<ID3D12Resource> staging in _staging)
            staging.Dispose();
        _staging.Clear();
    }

    public void Submit(ICommandBuffer commandBuffer)
    {
        if (commandBuffer is not D3D12CommandBuffer d3d12)
            throw new D3D12Exception("Command buffer was created by another backend.");
        FlushUploads();
        d3d12.Close();
        ID3D12CommandList* listPointer = (ID3D12CommandList*)d3d12.List.Handle;
        _queue.ExecuteCommandLists(1, &listPointer);
        ulong value = ++_submitFenceValue;
        D3D12Map.Throw(_queue.Signal(_submitFence, value), "Signal submit fence");
        d3d12.MarkSubmitted(value);
        ReleaseCompletedCommandBuffers();
    }

    public void WaitIdle()
    {
        if (IsDeviceLost(_device.GetDeviceRemovedReason()))
        {
            ReleaseCompletedCommandBuffers();
            return;
        }
        try
        {
            FlushUploads();
        }
        catch (D3D12Exception exception) when (IsDeviceLost(exception.HResult))
        {
            ReleaseCompletedCommandBuffers();
            return;
        }
        int fenceResult = _device.CreateFence(0, FenceFlags.None, out ComPtr<ID3D12Fence> fence);
        if (fenceResult < 0)
        {
            if (IsDeviceLost(fenceResult))
            {
                ReleaseCompletedCommandBuffers();
                return;
            }
            D3D12Map.Throw(fenceResult, "CreateFence (idle)");
        }
        D3D12Map.Throw(_queue.Signal(fence, 1), "Signal idle fence");
        WaitForFence(fence, 1);
        fence.Dispose();
        ReleaseCompletedCommandBuffers();
    }

    private static bool IsDeviceLost(int result) => result is unchecked((int)0x887A0005)
        or unchecked((int)0x887A0006)
        or unchecked((int)0x887A0007);

    internal void DeferCommandBuffer(ComPtr<ID3D12GraphicsCommandList> list, ComPtr<ID3D12CommandAllocator> allocator, ulong fence)
    {
        if (fence == 0)
        {
            list.Dispose();
            allocator.Dispose();
            return;
        }
        _pendingCommandBuffers.Add((list, allocator, fence));
    }

    private void ReleaseCompletedCommandBuffers()
    {
        if (_pendingCommandBuffers.Count == 0)
            return;
        ulong completed = _submitFence.GetCompletedValue();
        for (int index = _pendingCommandBuffers.Count - 1; index >= 0; index--)
        {
            if (_pendingCommandBuffers[index].Fence > completed)
                continue;
            _pendingCommandBuffers[index].List.Dispose();
            _pendingCommandBuffers[index].Allocator.Dispose();
            _pendingCommandBuffers.RemoveAt(index);
        }
    }

    internal D3D12Texture WrapSwapchainTexture(ComPtr<ID3D12Resource> resource, Size2D extent, Silk.NET.DXGI.Format format)
    {
        TextureFormat engineFormat = format is Silk.NET.DXGI.Format.FormatR8G8B8A8Unorm or Silk.NET.DXGI.Format.FormatR8G8B8A8UnormSrgb
            ? TextureFormat.R8G8B8A8UNorm : TextureFormat.B8G8R8A8UNorm;
        TextureDescription description = new()
        {
            Extent = extent,
            Format = engineFormat,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource,
            MipLevels = 1,
            ArrayLayers = 1,
            Dimension = TextureDimension.Texture2D,
        };
        CpuDescriptorHandle? renderTarget = Descriptors.AllocateRenderTarget();
        int renderTargetIndex = -1;
        if (renderTarget is { } handle)
        {
            renderTargetIndex = Descriptors.RenderTargetIndexOf(handle);
            RenderTargetViewDesc view = new() { Format = format, ViewDimension = RtvDimension.Texture2D };
            _device.CreateRenderTargetView(resource, ref view, handle);
        }
        return new D3D12Texture(resource, description, (D3D12MemoryAllocator)MemoryAllocator, renderTarget, null, false, ResourceStates.Present, this)
        {
            RenderTargetIndex = renderTargetIndex,
        };
    }

    internal ComPtr<ID3D12Resource> CreateUploadBuffer(ulong size, out void* pointer)
    {
        HeapProperties properties = new() { Type = HeapType.Upload };
        ResourceDesc description = D3D12Map.BufferDesc(size);
        D3D12Map.Throw(_device.CreateCommittedResource(ref properties, HeapFlags.None, ref description,
            ResourceStates.GenericRead, (ClearValue*)null, out ComPtr<ID3D12Resource> resource), "CreateCommittedResource (upload)");
        void* mapped = null;
        D3D12Map.Throw(D3D12ResourceNative.Map(resource, 0, &mapped), "Map upload buffer");
        pointer = mapped;
        return resource;
    }

    internal void WaitForFence(ComPtr<ID3D12Fence> fence, ulong value)
    {
        if (fence.GetCompletedValue() >= value)
            return;
        lock (_fenceEvent)
        {
            if (fence.GetCompletedValue() >= value)
                return;
            D3D12FenceNative.SetEventOnCompletion(fence, value, _fenceEvent.SafeWaitHandle.DangerousGetHandle());
            do
            {
                if (!_fenceEvent.WaitOne(30000))
                    throw new D3D12Exception("Timed out waiting for the GPU fence.");
            } while (fence.GetCompletedValue() < value);
        }
    }

    private void BeginUploadList()
    {
        if (_uploadListCreated)
            return;
        D3D12Map.Throw(_device.CreateCommandAllocator(CommandListType.Direct, out _uploadAllocator), "CreateCommandAllocator (upload)");
        D3D12Map.Throw(_device.CreateCommandList(0, CommandListType.Direct, _uploadAllocator,
            default(ComPtr<ID3D12PipelineState>), out _uploadList), "CreateCommandList (upload)");
        _uploadListCreated = true;
    }

    private void Transition(D3D12Buffer buffer, ResourceStates state)
    {
        if (buffer.Memory is MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly or MemoryUsage.GpuToCpu)
            return;
        if (buffer.State == state)
            return;
        ResourceBarrier barrier = D3D12Map.Transition(buffer.Resource.Handle, 0, buffer.State, state);
        _uploadList.ResourceBarrier(1, ref barrier);
        buffer.State = state;
    }

    private void Transition(D3D12Texture texture, ResourceStates state)
    {
        if (texture.State == state)
            return;
        ResourceBarrier barrier = D3D12Map.Transition(texture.Resource.Handle, uint.MaxValue, texture.State, state);
        _uploadList.ResourceBarrier(1, ref barrier);
        texture.State = state;
    }

    private ComPtr<ID3D12Resource> CreateStaging(ulong size)
    {
        HeapProperties properties = new() { Type = HeapType.Upload };
        ResourceDesc description = D3D12Map.BufferDesc(size);
        D3D12Map.Throw(_device.CreateCommittedResource(ref properties, HeapFlags.None, ref description,
            ResourceStates.GenericRead, (ClearValue*)null, out ComPtr<ID3D12Resource> resource), "CreateCommittedResource (staging)");
        return resource;
    }

    private static InputLayoutDesc BuildInputLayout(PipelineReflection reflection, IReadOnlyList<VertexLayoutDescription> layouts, List<GCHandle> handles)
    {
        if (reflection.Inputs.Count == 0 || layouts.Count == 0)
            return new InputLayoutDesc { PInputElementDescs = null, NumElements = 0 };
        VertexLayoutDescription layout = layouts[0];
        List<InputElementDesc> elements = [];
        foreach (ShaderVertexInput input in reflection.Inputs.OrderBy(input => input.Location))
        {
            if (input.Location >= layout.Attributes.Count)
                break;
            VertexAttributeDescription attribute = layout.Attributes[(int)input.Location];
            byte[] name = Encoding.ASCII.GetBytes(input.Semantic + "\0");
            GCHandle nameHandle = GCHandle.Alloc(name, GCHandleType.Pinned);
            handles.Add(nameHandle);
            elements.Add(new InputElementDesc
            {
                SemanticName = (byte*)nameHandle.AddrOfPinnedObject(),
                SemanticIndex = input.SemanticIndex,
                Format = D3D12Map.VertexFormat(attribute.Format),
                InputSlot = 0,
                AlignedByteOffset = attribute.Offset,
                InputSlotClass = InputClassification.PerVertexData,
                InstanceDataStepRate = 0,
            });
        }
        InputElementDesc[] array = [.. elements];
        GCHandle arrayHandle = GCHandle.Alloc(array, GCHandleType.Pinned);
        handles.Add(arrayHandle);
        return new InputLayoutDesc
        {
            PInputElementDescs = (InputElementDesc*)arrayHandle.AddrOfPinnedObject(),
            NumElements = (uint)array.Length,
        };
    }

    private static Silk.NET.Direct3D12.Blend SourceBlend(BlendMode mode) => mode switch
    {
        BlendMode.Alpha => Silk.NET.Direct3D12.Blend.SrcAlpha,
        BlendMode.Premultiplied => Silk.NET.Direct3D12.Blend.One,
        BlendMode.Additive => Silk.NET.Direct3D12.Blend.One,
        BlendMode.Overwrite => Silk.NET.Direct3D12.Blend.One,
        BlendMode.Multiply => Silk.NET.Direct3D12.Blend.DestColor,
        BlendMode.Screen => Silk.NET.Direct3D12.Blend.InvDestColor,
        _ => Silk.NET.Direct3D12.Blend.One,
    };

    private static Silk.NET.Direct3D12.Blend DestinationBlend(BlendMode mode) => mode switch
    {
        BlendMode.Alpha or BlendMode.Premultiplied => Silk.NET.Direct3D12.Blend.InvSrcAlpha,
        BlendMode.Additive => Silk.NET.Direct3D12.Blend.One,
        BlendMode.Multiply => Silk.NET.Direct3D12.Blend.Zero,
        BlendMode.Screen => Silk.NET.Direct3D12.Blend.One,
        _ => Silk.NET.Direct3D12.Blend.Zero,
    };

    private static Silk.NET.Direct3D12.Blend SourceBlendAlpha(BlendMode mode) => mode switch
    {
        BlendMode.Alpha => Silk.NET.Direct3D12.Blend.SrcAlpha,
        BlendMode.Premultiplied => Silk.NET.Direct3D12.Blend.One,
        BlendMode.Additive or BlendMode.Overwrite => Silk.NET.Direct3D12.Blend.One,
        _ => Silk.NET.Direct3D12.Blend.One,
    };

    private static Silk.NET.Direct3D12.Blend DestinationBlendAlpha(BlendMode mode) => mode switch
    {
        BlendMode.Alpha or BlendMode.Premultiplied => Silk.NET.Direct3D12.Blend.InvSrcAlpha,
        BlendMode.Additive => Silk.NET.Direct3D12.Blend.One,
        _ => Silk.NET.Direct3D12.Blend.Zero,
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        FlushUploads();
        if (_submitFenceValue > 0)
            WaitForFence(_submitFence, _submitFenceValue);
        foreach ((ComPtr<ID3D12GraphicsCommandList> list, ComPtr<ID3D12CommandAllocator> allocator, ulong _) in _pendingCommandBuffers)
        {
            list.Dispose();
            allocator.Dispose();
        }
        _pendingCommandBuffers.Clear();
        foreach ((ComPtr<ID3D12Resource> resource, ulong _, int renderTarget, int depthStencil, Action? completion) in _pendingReleases)
        {
            resource.Dispose();
            completion?.Invoke();
            if (renderTarget >= 0)
                Descriptors.FreeRenderTarget(renderTarget);
            if (depthStencil >= 0)
                Descriptors.FreeDepthStencil(depthStencil);
        }
        _pendingReleases.Clear();
        _drawSignature.Dispose();
        _drawIndexedSignature.Dispose();
        _dispatchSignature.Dispose();
        Descriptors.Dispose();
        _device5.Dispose();
        _adapter.Dispose();
        _fenceEvent.Dispose();
        _uploadFence.Dispose();
        _submitFence.Dispose();
        if (_uploadListCreated)
        {
            _uploadList.Dispose();
            _uploadAllocator.Dispose();
        }
    }
}
