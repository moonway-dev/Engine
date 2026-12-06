using Engine.Backends.Direct3D11;
using Engine.RHI;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class D3D11Tests
{
    [Fact]
    public void FactoryExposesTheWindowsDirectX11Backend()
    {
        D3D11RHIFactory factory = new();
        Assert.Equal(GraphicsBackend.DirectX11, factory.Backend);
        Assert.Equal(OperatingSystem.IsWindows(), factory.IsSupported());
        Assert.Equal("dx11", RhiBackendRegistry.NameOf(factory.Backend));
    }

    [Fact]
    public void StorageBufferFlagsMatchRawAndStructuredViews()
    {
        Assert.Equal((uint)ResourceMiscFlag.BufferAllowRawViews, D3D11Map.BufferMiscFlags(BufferUsage.Storage, 0));
        Assert.Equal((uint)ResourceMiscFlag.BufferStructured, D3D11Map.BufferMiscFlags(BufferUsage.Storage, 16));
        Assert.Equal(0u, D3D11Map.BufferMiscFlags(BufferUsage.Vertex, 0));
    }

    [Fact]
    public void MultisampledDepthUsesCompatibleResourceAndViewFormats()
    {
        Assert.Equal(Format.FormatR32Typeless, D3D11Map.ResourceFormat(TextureFormat.D32Float));
        Assert.Equal(Format.FormatD32Float, D3D11Map.Format(TextureFormat.D32Float));
        Assert.Equal(Format.FormatR32Float, D3D11Map.ResolveTargetFormat(TextureFormat.D32Float));
    }
}
