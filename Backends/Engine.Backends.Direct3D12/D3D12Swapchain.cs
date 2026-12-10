using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12Swapchain : ISwapchain
{
    private const uint PresentAllowTearing = 0x200;
    private const int ErrorInvalidCall = unchecked((int)0x887A0001);

    private readonly D3D12Device _device;
    private readonly ComPtr<IDXGISwapChain3> _swapchain;
    private readonly Action? _releaseRecordedReferences;
    private readonly TemporalNativeSession? _temporal;
    private readonly Silk.NET.DXGI.Format _format;
    private readonly uint _flags;
    private readonly D3D12Texture[] _renderTargets;
    private Size2D _extent;
    private Size2D _requestedExtent;
    private bool _dirty;
    private bool _disposed;

    public D3D12Swapchain(D3D12Device device, ComPtr<IDXGISwapChain3> swapchain, Silk.NET.DXGI.Format format, Size2D extent, bool vsync,
        uint flags, Action? releaseRecordedReferences, TemporalNativeSession? temporal)
    {
        _device = device;
        _swapchain = swapchain;
        _format = format;
        _extent = extent;
        _requestedExtent = extent;
        VSync = vsync;
        _releaseRecordedReferences = releaseRecordedReferences;
        _temporal = temporal;
        SwapChainDesc1 description = default;
        D3D12Map.Throw(swapchain.GetDesc1(&description), "GetDesc1");
        uint tearing = (uint)SwapChainFlag.AllowTearing;
        _flags = (flags & ~tearing) | (description.Flags & tearing);
        _renderTargets = new D3D12Texture[description.BufferCount];
        try
        {
            CreateRenderTargets();
        }
        catch
        {
            ReleaseRenderTargets();
            throw;
        }
    }

    public TextureFormat Format => TextureFormat.B8G8R8A8UNorm;

    public Size2D Extent => _extent;

    public uint ImageCount => (uint)_renderTargets.Length;

    public uint CurrentIndex => _swapchain.GetCurrentBackBufferIndex();

    public bool IsSuspended { get; private set; }

    public bool VSync { get; set; }

    public ITexture GetRenderTarget(uint imageIndex) =>
        _renderTargets[imageIndex] ?? throw new InvalidOperationException("Swapchain is not initialized.");

    public void Resize(Size2D newExtent)
    {
        _requestedExtent = newExtent;
        if (newExtent.Width <= 0 || newExtent.Height <= 0)
        {
            IsSuspended = true;
            return;
        }
        IsSuspended = false;
        if (newExtent != _extent || _dirty)
            _dirty = true;
    }

    public void EnsureValid()
    {
        if (IsSuspended || !_dirty || _requestedExtent.Width <= 0 || _requestedExtent.Height <= 0)
            return;
        Size2D target = _requestedExtent;
        _temporal?.PausePresentation();
        _device.WaitIdle();
        _releaseRecordedReferences?.Invoke();
        ReleaseRenderTargets();
        D3D12Map.Throw(_swapchain.ResizeBuffers(ImageCount, (uint)target.Width, (uint)target.Height, _format, _flags), "ResizeBuffers");
        _extent = target;
        _dirty = false;
        CreateRenderTargets();
        _device.Logger?.Information($"Direct3D 12 swapchain resized to {target.Width}x{target.Height}");
    }

    public bool Present()
    {
        uint presentFlags = !VSync && (_flags & (uint)SwapChainFlag.AllowTearing) != 0 ? PresentAllowTearing : 0;
        int result = _swapchain.Present(VSync ? 1u : 0u, presentFlags);
        if (result == ErrorInvalidCall)
        {
            _dirty = true;
            _device.Logger?.Warning("Direct3D 12 swapchain no longer matches the window; it will be rebuilt on the next frame.");
            return false;
        }
        if (result < 0)
        {
            int removedReason = _device.Device.GetDeviceRemovedReason();
            string details = removedReason < 0 ? $" Device removed reason: 0x{removedReason:X8}." : string.Empty;
            throw new D3D12Exception($"Present failed with HRESULT 0x{result:X8}.{details}");
        }
        return result == 0;
    }

    private void CreateRenderTargets()
    {
        for (uint index = 0; index < ImageCount; index++)
        {
            ComPtr<ID3D12Resource> resource = _swapchain.GetBuffer<ID3D12Resource>(index);
            _renderTargets[index] = _device.WrapSwapchainTexture(resource, _extent, _format);
        }
    }

    private void ReleaseRenderTargets()
    {
        foreach (D3D12Texture target in _renderTargets)
            target?.Dispose();
        Array.Clear(_renderTargets);
        _device.ReleasePendingResources();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ReleaseRenderTargets();
        _temporal?.ReleaseSwapchain();
        _swapchain.Dispose();
    }
}
