using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12Swapchain : ISwapchain
{
    private const uint BufferCount = 2;
    private readonly D3D12Device _device;
    private readonly ComPtr<IDXGISwapChain1> _swapchain;
    private readonly Silk.NET.DXGI.Format _format;
    private readonly D3D12Texture[] _renderTargets = new D3D12Texture[BufferCount];
    private Size2D _extent;
    private uint _index;
    private bool _disposed;

    public D3D12Swapchain(D3D12Device device, ComPtr<IDXGISwapChain1> swapchain, Silk.NET.DXGI.Format format, Size2D extent, bool vsync)
    {
        _device = device;
        _swapchain = swapchain;
        _format = format;
        _extent = extent;
        VSync = vsync;
        CreateRenderTargets();
    }

    public TextureFormat Format => TextureFormat.B8G8R8A8UNorm;

    public Size2D Extent => _extent;

    public uint ImageCount => BufferCount;

    public uint CurrentIndex => _index;

    public uint LastPresentedIndex { get; private set; }

    public bool VSync { get; set; }

    public ITexture GetRenderTarget(uint imageIndex) =>
        _renderTargets[imageIndex % BufferCount] ?? throw new InvalidOperationException("Swapchain is not initialized.");

    public void Resize(Size2D newExtent)
    {
        if (newExtent.Width <= 0 || newExtent.Height <= 0 || newExtent == _extent)
            return;
        _device.WaitIdle();
        foreach (D3D12Texture target in _renderTargets)
            target.Dispose();
        Array.Clear(_renderTargets);
        _extent = newExtent;
        D3D12Map.Throw(_swapchain.ResizeBuffers(BufferCount, (uint)newExtent.Width, (uint)newExtent.Height, _format, 0), "ResizeBuffers");
        _index = 0;
        CreateRenderTargets();
    }

    public void Present()
    {
        int result = _swapchain.Present(VSync ? 1u : 0u, 0);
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
