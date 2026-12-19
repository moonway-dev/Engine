using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12RHI : IRHI
{
    private static readonly Lazy<D3D12> D3D12Api = new(D3D12.GetApi);
    private static readonly Lazy<DXGI> DxgiApi = new(() => DXGI.GetApi(window: null));

    private readonly ILogger _log;
    private TemporalNativeSession? _temporal;
    private D3D12Device? _device;
    private D3D12Swapchain? _swapchain;
    private ComPtr<ID3D12Device> _nativeDevice;
    private ComPtr<ID3D12CommandQueue> _queue;
    private readonly List<Frame> _frames = [];
    private readonly List<D3D12CommandBuffer> _presentCommands = [];
    private D3D12Texture? _capture;
    private int _frameIndex;
    private ulong _timestampFrequency;
    private long _frameNumber;
    private bool _frameActive;
    private bool _disposed;
    private Size2D _extent;

    public D3D12RHI(ILogger log)
    {
        _log = log;
    }

    public string Name => "Direct3D 12 Renderer";

    public GraphicsBackend Backend => GraphicsBackend.DirectX12;

    public IDevice Device => _device ?? throw new InvalidOperationException("D3D12 RHI is not initialized.");

    public ISwapchain Swapchain => _swapchain ?? throw new InvalidOperationException("D3D12 RHI is not initialized.");

    public ITemporalGraphics? Temporal => _temporal;

    public bool? LastFramePresented { get; private set; } = false;

    public uint CurrentImageIndex => _swapchain?.CurrentIndex ?? 0;

    public uint CurrentFrameSlot => (uint)_frameIndex;

    public uint FramesInFlight => (uint)_frames.Count;

    public bool SupportsGpuTimestamps => _timestampFrequency != 0;

    public GpuFrameTiming? LatestGpuFrameTiming { get; private set; }

    public uint SwapchainImageCount => _swapchain?.ImageCount ?? 1;

    public bool VSync
    {
        get => _swapchain?.VSync ?? true;
        set
        {
            if (_swapchain is not null)
            {
                _temporal?.SetVSync(value);
                _swapchain.VSync = value;
            }
        }
    }

    public void Initialize(RHIConfiguration configuration, NativeWindowDescription? window)
    {
        if (window is not { Handle.Win32Hwnd: not 0 } description)
            throw new D3D12Exception("The Direct3D 12 backend requires a window with a Win32 handle; use the Null backend for headless mode.");

        _temporal = TemporalNativeSession.TryCreate(Backend, configuration.Temporal.Normalized().FrameGeneration, configuration.VSync,
            _log, GetTemporalCommand, GetTemporalTexture, static command => ((D3D12CommandBuffer)command).RestoreAfterTemporal());
        try
        {
            InitializeGraphics(configuration, description);
            uint framesInFlight = Math.Max(1u, configuration.FramesInFlight);
            for (uint index = 0; index < framesInFlight; index++)
            {
                D3D12CommandBuffer commandBuffer = (D3D12CommandBuffer)_device!.CreateCommandBuffer();
                D3D12Map.Throw(_nativeDevice.CreateFence(0, FenceFlags.None, out ComPtr<ID3D12Fence> fence), "CreateFence");
                _frames.Add(new Frame(commandBuffer, fence));
                if (SupportsGpuTimestamps)
                    commandBuffer.Timestamps = new D3D12Timestamps(_device);
                _presentCommands.Add((D3D12CommandBuffer)_device.CreateCommandBuffer());
            }
            _log.Information($"Direct3D 12 initialized: {_extent.Width}x{_extent.Height}, frames in flight {_frames.Count}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void InitializeGraphics(RHIConfiguration configuration, NativeWindowDescription description)
    {
        if (configuration.EnableValidation)
            D3D12Debug.Enable();
        D3D12Map.Throw(DxgiApi.Value.CreateDXGIFactory2(0, out ComPtr<IDXGIFactory2> factory), "CreateDXGIFactory2");
        try
        {
            CreateDeviceAndSwapchain(configuration, description, ref factory);
        }
        finally
        {
            factory.Dispose();
        }
    }

    private void CreateDeviceAndSwapchain(RHIConfiguration configuration, NativeWindowDescription description, ref ComPtr<IDXGIFactory2> factory)
    {
        using ComPtr<IDXGIAdapter1> adapter = SelectAdapter(factory);
        AdapterDesc1 adapterDescription = default;
        if (adapter.Handle is not null)
            D3D12Map.Throw(adapter.GetDesc1(&adapterDescription), "IDXGIAdapter1::GetDesc1");
        ComPtr<IUnknown> adapterUnknown = default;
        adapterUnknown.Handle = (IUnknown*)adapter.Handle;
        D3D12Map.Throw(D3D12Api.Value.CreateDevice(adapterUnknown, D3DFeatureLevel.Level120, out _nativeDevice), "CreateDevice");
        if (configuration.EnableValidation)
            D3D12Debug.Attach((IntPtr)_nativeDevice.Handle);
        Luid luid = _nativeDevice.GetAdapterLuid();
        using ComPtr<IDXGIAdapter1> actualAdapter = FindAdapter(factory, luid);
        ulong adapterLuid = *(ulong*)&luid;
        if (_temporal?.GetDxDeviceInterface((nuint)_nativeDevice.Handle) is { } deviceProxy && deviceProxy != 0)
            _nativeDevice.Handle = (ID3D12Device*)deviceProxy;
        CommandQueueDesc queueDescription = new() { Type = CommandListType.Direct, Priority = 0 };
        D3D12Map.Throw(_nativeDevice.CreateCommandQueue(ref queueDescription, out _queue), "CreateCommandQueue");
        _temporal?.SetDxDevice((nuint)_nativeDevice.Handle, (nuint)_queue.Handle, adapterLuid);
        RaytracingTier raytracingTier = QueryRayTracingTier(_nativeDevice);
        bool supportsRayTracing = raytracingTier is RaytracingTier.Tier10 or RaytracingTier.Tier11 or RaytracingTier.Tier12;
        (uint perStageSampledImages, uint descriptorSetSampledImages) = QuerySampledImageLimits(_nativeDevice);
        bool supportsVolumeTextures = QueryFormatSupport(_nativeDevice, Format.FormatR8Unorm, FormatSupport1.Texture3D);
        bool supportsFloatBlending = QueryFormatSupport(_nativeDevice, Format.FormatR16G16B16A16Float, FormatSupport1.Blendable);
        bool supportsBcCompression = QueryFormatSupport(_nativeDevice, Format.FormatBC4Unorm, FormatSupport1.Texture2D)
            && QueryFormatSupport(_nativeDevice, Format.FormatBC5Unorm, FormatSupport1.Texture2D)
            && QueryFormatSupport(_nativeDevice, Format.FormatBC7Unorm, FormatSupport1.Texture2D);
        using ComPtr<ID3D12Device10> indirectDevice = D3D12RayTracingOperations.QueryInterface<ID3D12Device10>(_nativeDevice.Handle,
            typeof(ID3D12Device10).GUID);
        ulong frequency = 0;
        if (_queue.GetTimestampFrequency(&frequency) >= 0)
            _timestampFrequency = frequency;
        FeatureInfo features = new()
        {
            DeviceName = ReadAdapterName(&adapterDescription),
            VendorName = D3D12Map.VendorName(adapterDescription.VendorId),
            ApiVersion = "Direct3D 12",
            DedicatedVideoMemory = (ulong)adapterDescription.DedicatedVideoMemory,
            SupportsCompute = true,
            SupportsGpuTimestamps = SupportsGpuTimestamps,
            TimestampPeriodNanoseconds = SupportsGpuTimestamps ? 1e9f / _timestampFrequency : 0f,
            SupportsRayTracing = supportsRayTracing,
            SupportsAccelerationStructures = supportsRayTracing,
            SupportsRayQuery = raytracingTier is RaytracingTier.Tier11 or RaytracingTier.Tier12,
            MaxPerStageSampledImages = perStageSampledImages,
            MaxDescriptorSetSampledImages = descriptorSetSampledImages,
            SupportsMeshShaders = false,
            SupportsIndirectDraw = indirectDevice.Handle is not null,
            SupportsIndirectDrawCount = true,
            SupportsBcCompression = supportsBcCompression,
            SupportsVolumeTextures = supportsVolumeTextures,
            SupportsFloatBlending = supportsFloatBlending,
            SupportsPresentation = true,
            RayTracing = supportsRayTracing ? D3D12RayTracingOperations.Limits : new RayTracingLimits(),
            RayTracingUnavailableReason = supportsRayTracing ? null
                : "The Direct3D 12 device does not support the DXR ray tracing tier.",
        };
        _device = new D3D12Device(_log, _nativeDevice, _queue, actualAdapter, features);

        bool allowTearing = SupportsTearing(factory);
        SwapChainDesc1 swapchainDescription = new()
        {
            Width = (uint)Math.Max(1, description.ClientSize.Width),
            Height = (uint)Math.Max(1, description.ClientSize.Height),
            Format = Silk.NET.DXGI.Format.FormatB8G8R8A8Unorm,
            Stereo = false,
            SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
            BufferUsage = 32,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = AlphaMode.Unspecified,
            Flags = allowTearing ? (uint)SwapChainFlag.AllowTearing : 0,
        };
        nint hwnd = description.Handle.Win32Hwnd;
        nuint baseFactory = (nuint)factory.Handle;
        nuint proxy = _temporal?.GetDxFactory(baseFactory) ?? 0;
        bool usingProxy = proxy != 0 && proxy != baseFactory;
        if (usingProxy)
            factory.Handle = (IDXGIFactory2*)proxy;
        nuint queue = (nuint)_queue.Handle;
        if (_temporal?.GetDxQueueInterface(queue) is { } nativeQueue && nativeQueue != 0)
            queue = nativeQueue;
        int result = CreateSwapchain(factory, hwnd, usingProxy ? (nuint)_queue.Handle : queue, &swapchainDescription, out nuint swapchain);
        if (result >= 0 && swapchain != 0)
            _temporal?.SetDxSwapchain((nuint)factory.Handle, (nuint)hwnd, ref swapchain);
        if ((result < 0 && usingProxy) || (result >= 0 && swapchain == 0))
        {
            if (swapchain != 0)
                ((IDXGISwapChain1*)swapchain)->Release();
            _log.Warning("Temporal swapchain initialization failed; creating a stock DXGI swapchain.");
            _temporal?.DisableFeature(TemporalFeature.DlssFrameGeneration, "Could not create the DXGI frame generation swapchain.");
            _temporal?.DisableFeature(TemporalFeature.FsrFrameGeneration, "Could not create the DXGI frame generation swapchain.");
            factory.Dispose();
            factory = default;
            D3D12Map.Throw(DxgiApi.Value.CreateDXGIFactory2(0, out factory), "CreateDXGIFactory2 (fallback)");
            result = CreateSwapchain(factory, hwnd, queue, &swapchainDescription, out swapchain);
        }
        D3D12Map.Throw(result, "CreateSwapChainForHwnd");
        if (swapchain == 0)
            throw new D3D12Exception("CreateSwapChainForHwnd returned no swapchain.");
        using ComPtr<IDXGISwapChain1> swapchain1 = new() { Handle = (IDXGISwapChain1*)swapchain };
        ComPtr<IDXGISwapChain3> swapchain3 = D3D12RayTracingOperations.QueryInterface<IDXGISwapChain3>(swapchain1.Handle,
            typeof(IDXGISwapChain3).GUID);
        if (swapchain3.Handle is null)
            throw new D3D12Exception("The DXGI swapchain does not provide IDXGISwapChain3.");
        try
        {
            _extent = new Size2D((int)swapchainDescription.Width, (int)swapchainDescription.Height);
            _swapchain = new D3D12Swapchain(_device, swapchain3, swapchainDescription.Format, _extent, configuration.VSync,
                swapchainDescription.Flags, ReleaseRecordedReferences, _temporal);
        }
        catch
        {
            swapchain3.Dispose();
            throw;
        }
    }

    private static int CreateSwapchain(ComPtr<IDXGIFactory2> factory, nint hwnd, nuint queue, SwapChainDesc1* description, out nuint swapchain)
    {
        IDXGISwapChain1* pointer = null;
        int result = factory.CreateSwapChainForHwnd((IUnknown*)queue, hwnd, description,
            (SwapChainFullscreenDesc*)null, (IDXGIOutput*)null, &pointer);
        swapchain = (nuint)pointer;
        if (result >= 0)
            factory.MakeWindowAssociation(hwnd, 2);
        return result;
    }

    private static bool SupportsTearing(ComPtr<IDXGIFactory2> factory)
    {
        using ComPtr<IDXGIFactory5> factory5 = D3D12RayTracingOperations.QueryInterface<IDXGIFactory5>(factory.Handle,
            typeof(IDXGIFactory5).GUID);
        int supported = 0;
        return factory5.Handle is not null && factory5.CheckFeatureSupport(Silk.NET.DXGI.Feature.PresentAllowTearing,
            &supported, sizeof(int)) >= 0 && supported != 0;
    }

    private static ComPtr<IDXGIAdapter1> FindAdapter(ComPtr<IDXGIFactory2> factory, Luid luid)
    {
        ulong target = *(ulong*)&luid;
        for (uint index = 0; ; index++)
        {
            IDXGIAdapter1* candidatePointer = null;
            if (factory.EnumAdapters1(index, &candidatePointer) < 0 || candidatePointer is null)
                return default;
            ComPtr<IDXGIAdapter1> candidate = default;
            candidate.Handle = candidatePointer;
            AdapterDesc1 description = default;
            if (candidate.GetDesc1(&description) >= 0 && *(ulong*)&description.AdapterLuid == target)
                return candidate;
            candidate.Dispose();
        }
    }

    private static ComPtr<IDXGIAdapter1> SelectAdapter(ComPtr<IDXGIFactory2> factory)
    {
        ComPtr<IDXGIAdapter1> selected = default;
        ulong selectedMemory = 0;
        for (uint index = 0; ; index++)
        {
            IDXGIAdapter1* candidatePointer = null;
            if (factory.EnumAdapters1(index, &candidatePointer) < 0 || candidatePointer is null)
                break;
            ComPtr<IDXGIAdapter1> candidate = default;
            candidate.Handle = candidatePointer;
            AdapterDesc1 candidateDescription = default;
            bool usable = candidate.GetDesc1(&candidateDescription) >= 0 && (candidateDescription.Flags & 2u) == 0;
            if (usable && (selected.Handle is null || candidateDescription.DedicatedVideoMemory > selectedMemory))
            {
                selected.Dispose();
                selected = candidate;
                selectedMemory = candidateDescription.DedicatedVideoMemory;
                continue;
            }
            candidate.Dispose();
        }
        return selected;
    }

    private static (uint PerStage, uint DescriptorSet) QuerySampledImageLimits(ComPtr<ID3D12Device> device)
    {
        FeatureDataD3D12Options options = default;
        if (device.CheckFeatureSupport(Silk.NET.Direct3D12.Feature.D3D12Options, &options, (uint)sizeof(FeatureDataD3D12Options)) < 0)
            return (128, 128);
        return options.ResourceBindingTier switch
        {
            ResourceBindingTier.Tier3 => (1_000_000u, 1_000_000u),
            ResourceBindingTier.Tier2 => (65_536u, 65_536u),
            _ => (128u, 128u),
        };
    }

    private static bool QueryFormatSupport(ComPtr<ID3D12Device> device, Format format, FormatSupport1 requirement)
    {
        FeatureDataFormatSupport support = new() { Format = format };
        if (device.CheckFeatureSupport(Silk.NET.Direct3D12.Feature.FormatSupport, &support, (uint)sizeof(FeatureDataFormatSupport)) < 0)
            return false;
        return (support.Support1 & requirement) == requirement;
    }

    private static RaytracingTier QueryRayTracingTier(ComPtr<ID3D12Device> device)
    {
        FeatureDataD3D12Options5 options = default;
        if (device.CheckFeatureSupport(Silk.NET.Direct3D12.Feature.D3D12Options5, &options, (uint)sizeof(FeatureDataD3D12Options5)) < 0)
            return RaytracingTier.TierNotSupported;
        return options.RaytracingTier;
    }

    private static string ReadAdapterName(AdapterDesc1* description)
    {
        ReadOnlySpan<char> name = new((char*)description, 128);
        int terminator = name.IndexOf('\0');
        string value = new(name[..(terminator < 0 ? name.Length : terminator)]);
        return string.IsNullOrWhiteSpace(value) ? "Direct3D 12 Device" : value;
    }

    public FrameStatus BeginFrame()
    {
        D3D12Device device = _device ?? throw new InvalidOperationException("D3D12 RHI is not initialized.");
        if (_swapchain is null)
            return FrameStatus.Skipped;
        _swapchain.EnsureValid();
        if (_swapchain.IsSuspended)
            return FrameStatus.Skipped;
        _extent = _swapchain.Extent;
        if (_extent.Width <= 0 || _extent.Height <= 0)
            return FrameStatus.Skipped;
        Frame frame = _frames[_frameIndex];
        if (frame.PendingValue != 0)
            device.WaitForFence(frame.Fence, frame.PendingValue);
        _temporal?.DrainThrough(frame.TemporalPresentation);
        device.CollectReleases(device.CompletedSubmissions);
        if (frame.FrameNumber > 0 && frame.CommandBuffer.Timestamps?.Read(frame.FrameNumber, _timestampFrequency) is { } timing)
            LatestGpuFrameTiming = timing;
        frame.CommandBuffer.ResetForFrame();
        _frameActive = true;
        _temporal?.BeginFrame();
        return FrameStatus.Ready;
    }

    private nuint GetTemporalCommand(ICommandBuffer commandBuffer) =>
        _frameActive && commandBuffer is D3D12CommandBuffer { CanRecordTemporal: true } command &&
        ReferenceEquals(_frames[_frameIndex].CommandBuffer, command) ? (nuint)command.List.Handle : 0;

    private TemporalNativeSession.Texture GetTemporalTexture(ICommandBuffer commandBuffer, ITexture texture, bool output) =>
        texture is D3D12Texture d3dTexture && d3dTexture.BelongsTo(_device)
            ? new((nuint)d3dTexture.Resource.Handle, 0, (uint)D3D12Map.ResourceFormat(d3dTexture.Format),
                d3dTexture.Width, d3dTexture.Height, 0, (uint)d3dTexture.State)
            : default;

    public void ClearFramebuffer(ICommandBuffer commandBuffer, in Vector4 color)
    {
        if (_swapchain is null)
            return;
        commandBuffer.BeginRendering(new RenderPassInfo
        {
            ColorAttachments =
            [
                new ColorAttachmentInfo
                {
                    Texture = _swapchain.GetRenderTarget(_swapchain.CurrentIndex),
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearColor = color,
                },
            ],
            RenderArea = new Rect(0, 0, _extent.Width, _extent.Height),
        });
        commandBuffer.EndRendering();
    }

    public void EndFrame(ICommandBuffer? commandBuffer)
    {
        D3D12Debug.Dump();
        if (!_frameActive)
            return;
        _frameActive = false;
        Frame frame = _frames[_frameIndex];
        frame.TemporalPresentation = _temporal?.CurrentPresentation ?? 0;
        if (commandBuffer is null)
            _temporal?.PausePresentation();
        _temporal?.BeginSubmit();
        if (commandBuffer is not null)
            _device!.Submit(commandBuffer);
        D3D12Texture backBuffer = (D3D12Texture)_swapchain!.GetRenderTarget(_swapchain.CurrentIndex);
        D3D12CommandBuffer presentCommands = _presentCommands[_frameIndex];
        presentCommands.Begin();
        if (_capture is null || _capture.Width != (uint)_extent.Width || _capture.Height != (uint)_extent.Height)
        {
            _capture?.Dispose();
            _capture = (D3D12Texture)_device!.CreateTexture(new TextureDescription
            {
                Extent = _extent,
                Format = TextureFormat.B8G8R8A8UNorm,
                Usage = TextureUsage.Sampled | TextureUsage.TransferDestination | TextureUsage.TransferSource,
                MipLevels = 1,
                ArrayLayers = 1,
                Dimension = TextureDimension.Texture2D,
            });
        }
        presentCommands.CopyImage(backBuffer, ImageLayout.ColorAttachmentOptimal, _capture, ImageLayout.General);
        presentCommands.TransitionToPresent(backBuffer);
        _device!.Submit(presentCommands);
        frame.FrameNumber = ReferenceEquals(commandBuffer, frame.CommandBuffer) ? ++_frameNumber : 0;
        frame.PendingValue++;
        D3D12Map.Throw(_queue.Signal(frame.Fence, frame.PendingValue), "Signal frame fence");
        _temporal?.EndSubmit();
        _temporal?.BeginPresent();
        LastFramePresented = false;
        try
        {
            LastFramePresented = _swapchain.Present();
        }
        finally
        {
            _temporal?.EndPresent(LastFramePresented == true);
        }
        D3D12Debug.Dump();
        _frameIndex = (_frameIndex + 1) % _frames.Count;
    }

    public ICommandBuffer GetFrameCommandBuffer() => _frames[_frameIndex].CommandBuffer;

    public byte[]? ReadSwapchainPixels() => _capture is null ? null : ReadBack(_capture, _extent, TextureFormat.B8G8R8A8UNorm);

    public byte[]? ReadAllSwapchainPixels() => ReadSwapchainPixels();

    public byte[]? ReadTexturePixels(ITexture texture, ImageLayout currentLayout) =>
        texture is D3D12Texture d3d12 ? ReadBack(d3d12, new Size2D((int)d3d12.Width, (int)d3d12.Height), d3d12.Format) : null;

    private byte[] ReadBack(D3D12Texture texture, Size2D extent, TextureFormat format)
    {
        _device!.WaitIdle();
        uint rowPitch = TextureUploadValidation.AlignRowPitch(format.RowBytes((uint)extent.Width), 1);
        uint rows = format.Rows((uint)extent.Height);
        ulong size = (ulong)rowPitch * rows;
        ResourceDesc description = D3D12Map.BufferDesc(size);
        HeapProperties readbackProperties = new() { Type = HeapType.Readback };
        D3D12Map.Throw(_nativeDevice.CreateCommittedResource(ref readbackProperties, HeapFlags.None, ref description,
            ResourceStates.CopyDest, (ClearValue*)null, out ComPtr<ID3D12Resource> readback), "CreateCommittedResource (readback)");
        D3D12CommandBuffer commandBuffer = (D3D12CommandBuffer)_device.CreateCommandBuffer();
        commandBuffer.Begin();
        commandBuffer.CopyTextureToBuffer(texture, readback, extent, rowPitch);
        _device.Submit(commandBuffer);
        _device.WaitIdle();
        void* pointer = null;
        D3D12Map.Throw(D3D12ResourceNative.Map(readback, 0, &pointer), "Map readback buffer");
        byte[] result = new byte[checked((int)format.SizeBytes((uint)extent.Width, (uint)extent.Height))];
        int rowBytes = checked((int)format.RowBytes((uint)extent.Width));
        for (int row = 0; row < rows; row++)
            Marshal.Copy((IntPtr)((byte*)pointer + row * rowPitch), result, row * rowBytes, rowBytes);
        D3D12ResourceNative.Unmap(readback, 0);
        readback.Dispose();
        commandBuffer.Dispose();
        return result;
    }

    private void ReleaseRecordedReferences()
    {
        foreach (Frame frame in _frames)
            frame.CommandBuffer.ReleaseRecordedReferences();
        foreach (D3D12CommandBuffer present in _presentCommands)
            present.ReleaseRecordedReferences();
    }

    public void WaitIdle()
    {
        _temporal?.Drain();
        _device?.WaitIdle();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        D3D12Debug.Dump();
        _temporal?.PausePresentation();
        _device?.WaitIdle();
        GpuResourceRetirementScheduler.DrainAll(this);
        foreach (Frame frame in _frames)
        {
            frame.CommandBuffer.Dispose();
            frame.Fence.Dispose();
        }
        foreach (D3D12CommandBuffer present in _presentCommands)
            present.Dispose();
        _presentCommands.Clear();
        _frames.Clear();
        _capture?.Dispose();
        _swapchain?.Dispose();
        _device?.Dispose();
        _queue.Dispose();
        _nativeDevice.Dispose();
        _temporal?.Dispose();
        _temporal = null;
    }

    private sealed class Frame(D3D12CommandBuffer commandBuffer, ComPtr<ID3D12Fence> fence)
    {
        public long FrameNumber { get; set; }
        public D3D12CommandBuffer CommandBuffer { get; } = commandBuffer;

        public ComPtr<ID3D12Fence> Fence { get; } = fence;

        public ulong PendingValue { get; set; }

        public ulong TemporalPresentation { get; set; }
    }
}