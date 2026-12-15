using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11Swapchain : ISwapchain
{
    internal const uint BufferCount = 2;

    private readonly D3D11Device _device;
    private readonly ComPtr<IDXGISwapChain1> _swapchain;
    private D3D11Texture? _renderTarget;
    private Size2D _extent;
    private bool _disposed;

    public D3D11Swapchain(D3D11Device device, ComPtr<IDXGISwapChain1> swapchain, Size2D extent, bool vsync)
    {
        _device = device;
        _swapchain = swapchain;
        _extent = extent;
        VSync = vsync;
        _renderTarget = CreateRenderTarget();
    }

    public TextureFormat Format => TextureFormat.B8G8R8A8UNorm;

    public Size2D Extent => _extent;

    public uint ImageCount => 1;

    public bool VSync { get; set; }

    public ITexture GetRenderTarget(uint imageIndex) =>
        _renderTarget ?? throw new D3D11Exception("Swapchain is not initialized.");

    public void Resize(Size2D newExtent)
    {
        if (newExtent.Width <= 0 || newExtent.Height <= 0 || newExtent == _extent)
            return;
        _device.ContextPointer->ClearState();
        _renderTarget?.Dispose();
        _renderTarget = null;
        _device.WaitIdle();
        D3D11Map.Throw(_swapchain.ResizeBuffers(BufferCount, (uint)newExtent.Width, (uint)newExtent.Height,
            Silk.NET.DXGI.Format.FormatB8G8R8A8Unorm, 0), "ResizeBuffers");
        _extent = newExtent;
        _renderTarget = CreateRenderTarget();
    }

    public bool Present()
    {
        int result = _swapchain.Present(VSync ? 1u : 0u, 0);
        if (result < 0)
        {
            int removed = _device.DevicePointer->GetDeviceRemovedReason();
            string details = removed < 0 ? $" Device removed reason: 0x{removed:X8}." : string.Empty;
            throw new D3D11Exception($"Present failed with HRESULT 0x{result:X8}.{details}");
        }
        return result == 0;
    }

    private D3D11Texture CreateRenderTarget()
    {
        Guid textureId = typeof(ID3D11Texture2D).GUID;
        ID3D11Texture2D* buffer = null;
        D3D11Map.Throw(_swapchain.GetBuffer(0, &textureId, (void**)&buffer), "GetBuffer");
        return _device.WrapSwapchainTexture(buffer, _extent);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _renderTarget?.Dispose();
        _renderTarget = null;
        _swapchain.Dispose();
    }
}
