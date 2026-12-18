using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11RHI : IRHI
{
    private static readonly D3D11 D3D11Api = D3D11.GetApi(window: null);
    private static readonly DXGI DxgiApi = DXGI.GetApi(window: null);

    private readonly ILogger _log;
    private readonly D3D11DebugMessages _debug = new();
    private D3D11Device? _device;
    private D3D11Swapchain? _swapchain;
    private readonly List<D3D11CommandBuffer> _frames = [];
    private readonly List<ComPtr<ID3D11Query>> _frameQueries = [];
    private bool[] _pendingFrames = [];
    private D3D11Texture? _capture;
    private int _frameIndex;
    private bool _disposed;
    private Size2D _extent;

    public D3D11RHI(ILogger log) => _log = log;

    public string Name => "Direct3D 11 Renderer";

    public GraphicsBackend Backend => GraphicsBackend.DirectX11;

    public IDevice Device => _device ?? throw new D3D11Exception("Direct3D 11 RHI is not initialized.");

    public ISwapchain Swapchain => _swapchain ?? throw new D3D11Exception("Direct3D 11 RHI is not initialized.");

    public uint CurrentImageIndex => 0;

    public uint CurrentFrameSlot => (uint)_frameIndex;

    public uint FramesInFlight => (uint)Math.Max(1, _frames.Count);

    public bool SupportsGpuTimestamps => false;

    public GpuFrameTiming? LatestGpuFrameTiming => null;

    public uint SwapchainImageCount => _swapchain?.ImageCount ?? 1;

    public bool VSync
    {
        get => _swapchain?.VSync ?? true;
        set
        {
            if (_swapchain is not null)
                _swapchain.VSync = value;
        }
    }

    public void Initialize(RHIConfiguration configuration, NativeWindowDescription? window)
    {
        if (window is not { Handle.Win32Hwnd: not 0 } description)
            throw new D3D11Exception("The Direct3D 11 backend requires a window with a Win32 handle; use the Null backend for headless mode.");
        D3D11Map.Throw(DxgiApi.CreateDXGIFactory2(0, out ComPtr<IDXGIFactory2> factory), "CreateDXGIFactory2");
        using var factoryScope = factory;
        using ComPtr<IDXGIAdapter1> adapter = SelectAdapter(factory);
        AdapterDesc1 adapterDescription = default;
        if (adapter.Handle is not null)
            D3D11Map.Throw(adapter.GetDesc1(&adapterDescription), "IDXGIAdapter1::GetDesc1");
        uint flags = 32u;
        if (configuration.EnableValidation)
            flags |= 2u;
        int deviceResult = CreateDevice(adapter, flags, out ComPtr<ID3D11Device1> nativeDevice, out ComPtr<ID3D11DeviceContext1> nativeContext);
        if (deviceResult < 0 && configuration.EnableValidation)
        {
            _log.Warning("Direct3D 11 debug layer is unavailable; retrying without validation.");
            flags &= ~2u;
            deviceResult = CreateDevice(adapter, flags, out nativeDevice, out nativeContext);
        }
        D3D11Map.Throw(deviceResult, "D3D11CreateDevice");
        if (configuration.EnableValidation)
            _debug.Attach(nativeDevice);
        FeatureInfo features = new()
        {
            DeviceName = ReadAdapterName(&adapterDescription),
            VendorName = D3D11Map.VendorName(adapterDescription.VendorId),
            ApiVersion = "Direct3D 11",
            DedicatedVideoMemory = (ulong)adapterDescription.DedicatedVideoMemory,
            SupportsCompute = true,
            SupportsRayTracing = false,
            SupportsAccelerationStructures = false,
            SupportsRayQuery = false,
            MaxPerStageSampledImages = 128,
            MaxDescriptorSetSampledImages = 128,
            SupportsMeshShaders = false,
            SupportsIndirectDraw = true,
            SupportsIndirectDrawCount = false,
            SupportsBcCompression = true,
            SupportsVolumeTextures = true,
            SupportsFloatBlending = true,
            SupportsPresentation = true,
            SupportsGpuTimestamps = false,
            RayTracingUnavailableReason = "The Direct3D 11 backend renders without ray tracing.",
        };
        D3D11Device device = new(_log, nativeDevice, nativeContext, features);
        _device = device;
        SwapChainDesc1 swapchainDescription = new()
        {
            Width = (uint)description.ClientSize.Width,
            Height = (uint)description.ClientSize.Height,
            Format = Silk.NET.DXGI.Format.FormatB8G8R8A8Unorm,
            Stereo = false,
            SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
            BufferUsage = 32,
            BufferCount = D3D11Swapchain.BufferCount,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.Discard,
            AlphaMode = AlphaMode.Unspecified,
            Flags = 0,
        };
        IDXGISwapChain1* swapchainPointer = null;
        int swapchainResult = factory.CreateSwapChainForHwnd((IUnknown*)nativeDevice.Handle, description.Handle.Win32Hwnd,
            &swapchainDescription, (SwapChainFullscreenDesc*)null, (IDXGIOutput*)null, &swapchainPointer);
        _debug.Dump();
        D3D11Map.Throw(swapchainResult, "CreateSwapChainForHwnd");
        ComPtr<IDXGISwapChain1> swapchain = default;
        swapchain.Handle = swapchainPointer;
        _extent = new Size2D((int)swapchainDescription.Width, (int)swapchainDescription.Height);
        try
        {
            _swapchain = new D3D11Swapchain(device, swapchain, _extent, configuration.VSync);
        }
        catch
        {
            swapchain.Dispose();
            _debug.Dump();
            throw;
        }
        int framesInFlight = Math.Max(1, (int)configuration.FramesInFlight);
        _pendingFrames = new bool[framesInFlight];
        for (int index = 0; index < framesInFlight; index++)
        {
            _frames.Add((D3D11CommandBuffer)device.CreateCommandBuffer());
            _frameQueries.Add(device.CreateEventQuery("CreateQuery"));
        }
        _log.Information($"Direct3D 11 initialized: {_extent.Width}x{_extent.Height}, frames in flight {_frames.Count}");
    }

    private int CreateDevice(ComPtr<IDXGIAdapter1> adapter, uint flags, out ComPtr<ID3D11Device1> device, out ComPtr<ID3D11DeviceContext1> context)
    {
        D3DFeatureLevel* levels = stackalloc D3DFeatureLevel[2] { D3DFeatureLevel.Level111, D3DFeatureLevel.Level110 };
        ID3D11Device* devicePointer = null;
        ID3D11DeviceContext* contextPointer = null;
        D3DFeatureLevel level = default;
        IDXGIAdapter* adapterPointer = adapter.Handle is null ? null : (IDXGIAdapter*)adapter.Handle;
        D3DDriverType driverType = adapterPointer is null ? D3DDriverType.Hardware : D3DDriverType.Unknown;
        int result = D3D11Api.CreateDevice(adapterPointer, driverType, IntPtr.Zero, flags,
            levels, 2, 7, &devicePointer, &level, &contextPointer);
        device = default;
        context = default;
        if (result < 0)
            return result;
        Guid deviceIdentifier = typeof(ID3D11Device1).GUID;
        ID3D11Device1* device1 = null;
        Guid contextIdentifier = typeof(ID3D11DeviceContext1).GUID;
        ID3D11DeviceContext1* context1 = null;
        bool upgraded = devicePointer->QueryInterface(&deviceIdentifier, (void**)&device1) >= 0 && device1 is not null
            && contextPointer->QueryInterface(&contextIdentifier, (void**)&context1) >= 0 && context1 is not null;
        ReleaseUnknown(devicePointer);
        ReleaseUnknown(contextPointer);
        if (!upgraded)
        {
            if (device1 is not null)
                ReleaseUnknown(device1);
            if (context1 is not null)
                ReleaseUnknown(context1);
            return -2147467259;
        }
        device.Handle = device1;
        context.Handle = context1;
        return result;
    }

    private static void ReleaseUnknown(void* unknown)
    {
        delegate* unmanaged[Stdcall]<void*, uint> release = (delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)unknown)[2];
        release(unknown);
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

    private static string ReadAdapterName(AdapterDesc1* description)
    {
        ReadOnlySpan<char> name = new((char*)description, 128);
        int terminator = name.IndexOf('\0');
        string value = new(name[..(terminator < 0 ? name.Length : terminator)]);
        return string.IsNullOrWhiteSpace(value) ? "Direct3D 11 Device" : value;
    }

    public FrameStatus BeginFrame()
    {
        if (_swapchain is null)
            return FrameStatus.Skipped;
        if (_frames.Count == 0)
            return FrameStatus.Skipped;
        WaitForFrame(_frameIndex);
        return FrameStatus.Ready;
    }

    private void WaitForFrame(int slot)
    {
        if (!_pendingFrames[slot])
            return;
        _device!.WaitForQuery(_frameQueries[slot]);
        _pendingFrames[slot] = false;
    }

    public void ClearFramebuffer(ICommandBuffer commandBuffer, in Vector4 color)
    {
        if (_swapchain is null)
            return;
        D3D11Texture target = (D3D11Texture)_swapchain.GetRenderTarget(0);
        ((D3D11CommandBuffer)commandBuffer).RecordClear(target, color);
    }

    public bool? LastFramePresented { get; private set; } = false;

    public void EndFrame(ICommandBuffer? commandBuffer)
    {
        LastFramePresented = false;
        if (_swapchain is null || _device is null)
            return;
        try
        {
            if (commandBuffer is not null)
                _device.Submit(commandBuffer);
        }
        finally
        {
            _debug.Dump();
        }
        ID3D11DeviceContext1* context = _device.ContextPointer;
        D3D11Texture backBuffer = (D3D11Texture)_swapchain.GetRenderTarget(0);
        if (_capture is null || _capture.Width != backBuffer.Width || _capture.Height != backBuffer.Height)
        {
            _capture?.Dispose();
            _capture = (D3D11Texture)_device.CreateTexture(new TextureDescription
            {
                Extent = new Size2D((int)backBuffer.Width, (int)backBuffer.Height),
                Format = TextureFormat.B8G8R8A8UNorm,
                Usage = TextureUsage.TransferDestination | TextureUsage.TransferSource,
                MipLevels = 1,
                ArrayLayers = 1,
                Dimension = TextureDimension.Texture2D,
            });
        }
        context->CopyResource(_capture.Resource, backBuffer.Resource);
        context->End((ID3D11Asynchronous*)_frameQueries[_frameIndex].Handle);
        _pendingFrames[_frameIndex] = true;
        LastFramePresented = _swapchain.Present();
        _frameIndex = (_frameIndex + 1) % Math.Max(1, _frames.Count);
    }

    public ICommandBuffer GetFrameCommandBuffer() => _frames[Math.Clamp(_frameIndex, 0, _frames.Count - 1)];

    public byte[]? ReadSwapchainPixels() => _capture is null ? null : ReadBack(_capture, new Size2D((int)_capture.Width, (int)_capture.Height));

    public byte[]? ReadAllSwapchainPixels() => ReadSwapchainPixels();

    public byte[]? ReadTexturePixels(ITexture texture, ImageLayout currentLayout)
    {
        if (texture is not D3D11Texture d3d11)
            return null;
        Size2D extent = new((int)d3d11.Width, (int)d3d11.Height);
        return ReadBack(d3d11, extent);
    }

    private byte[]? ReadBack(D3D11Texture texture, Size2D extent)
    {
        if (_device is null)
            return null;
        _device.WaitIdle();
        return D3D11Readback.Read(_device, texture, extent);
    }

    public void WaitIdle() => _device?.WaitIdle();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_swapchain is not null && _device is not null && _device.DevicePointer->GetDeviceRemovedReason() >= 0)
            _device.WaitIdle();
        if (_device is not null)
            _device.ContextPointer->ClearState();
        foreach (ComPtr<ID3D11Query> query in _frameQueries)
            query.Dispose();
        _frameQueries.Clear();
        foreach (D3D11CommandBuffer frame in _frames)
            frame.Dispose();
        _frames.Clear();
        _capture?.Dispose();
        _capture = null;
        _swapchain?.Dispose();
        _swapchain = null;
        _debug.Dispose();
        _device?.Dispose();
        _device = null;
    }
}

public sealed class D3D11RHIFactory : IRhiFactory
{
    public string Name => "Direct3D 11 Renderer";

    public GraphicsBackend Backend => GraphicsBackend.DirectX11;

    public bool IsSupported() => OperatingSystem.IsWindows();

    public IRHI Create(ILogger logger) => new D3D11RHI(logger);
}
