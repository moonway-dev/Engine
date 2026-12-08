using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12Swapchain : ISwapchain
{
    private const uint BufferCount = 2;
    private const int ErrorInvalidCall = unchecked((int)0x887A0001);

    private readonly D3D12Device _device;
    private readonly ComPtr<IDXGISwapChain1> _swapchain;
    private readonly Action? _releaseRecordedReferences;
    private readonly Silk.NET.DXGI.Format _format;
    private readonly D3D12Texture[] _renderTargets = new D3D12Texture[BufferCount];
    private Size2D _extent;
    private Size2D _requestedExtent;
    private uint _index;
    private bool _dirty;
    private bool _disposed;

    public D3D12Swapchain(D3D12Device device, ComPtr<IDXGISwapChain1> swapchain, Silk.NET.DXGI.Format format, Size2D extent, bool vsync,
        Action? releaseRecordedReferences = null)
    {
        _device = device;
        _swapchain = swapchain;
        _format = format;
        _extent = extent;
        _requestedExtent = extent;
        VSync = vsync;
        _releaseRecordedReferences = releaseRecordedReferences;
        CreateRenderTargets();
    }

    public TextureFormat Format => TextureFormat.B8G8R8A8UNorm;

    public Size2D Extent => _extent;

    public uint ImageCount => BufferCount;

    public uint CurrentIndex => _index;

    public uint LastPresentedIndex { get; private set; }

    public bool IsSuspended { get; private set; }

    public bool VSync { get; set; }

    public ITexture GetRenderTarget(uint imageIndex) =>
        _renderTargets[imageIndex % BufferCount] ?? throw new InvalidOperationException("Swapchain is not initialized.");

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
        _device.WaitIdle();
        _releaseRecordedReferences?.Invoke();
        foreach (D3D12Texture renderTarget in _renderTargets)
            renderTarget.Dispose();
        Array.Clear(_renderTargets);
        _device.ReleasePendingResources();
        D3D12Map.Throw(_swapchain.ResizeBuffers(BufferCount, (uint)target.Width, (uint)target.Height, _format, 0), "ResizeBuffers");
        _extent = target;
        _index = 0;
        _dirty = false;
        CreateRenderTargets();
        _device.Logger?.Information($"Direct3D 12 swapchain resized to {target.Width}x{target.Height}");
    }

    public void Present()
    {
        int result = _swapchain.Present(VSync ? 1u : 0u, 0);
        if (result == ErrorInvalidCall)
        {
            _dirty = true;
            _device.Logger?.Warning("Direct3D 12 swapchain no longer matches the window; it will be rebuilt on the next frame.");
            return;
        }
        if (result < 0)
        {
            int removedReason = _device.Device.GetDeviceRemovedReason();
            string details = removedReason < 0 ? $" Device removed reason: 0x{removedReason:X8}." : string.Empty;
            throw new D3D12Exception($"Present failed with HRESULT 0x{result:X8}.{details}");
        }
        LastPresentedIndex = _index;
        _index = (_index + 1) % BufferCount;
    }

    private void CreateRenderTargets()
    {
        for (uint index = 0; index < BufferCount; index++)
        {
            ComPtr<ID3D12Resource> resource = _swapchain.GetBuffer<ID3D12Resource>(index);
            _renderTargets[index] = _device.WrapSwapchainTexture(resource, _extent, _format);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (D3D12Texture target in _renderTargets)
            target.Dispose();
        _swapchain.Dispose();
    }
}
