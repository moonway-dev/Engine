using Engine.Backends.Null;
using Engine.Core;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class RhiBackendRegistryTests : IDisposable
{
    private sealed class FakeFactory(GraphicsBackend backend, bool supported) : IRhiFactory
    {
        public string Name => $"{backend} Renderer";

        public GraphicsBackend Backend => backend;

        public bool IsSupported() => supported;

        public IRHI Create(ILogger logger) => throw new NotSupportedException();
    }

    public RhiBackendRegistryTests() => RhiBackendRegistry.Clear();

    public void Dispose() => RhiBackendRegistry.Clear();

    [Theory]
    [InlineData("vulkan", GraphicsBackend.Vulkan)]
    [InlineData("VK", GraphicsBackend.Vulkan)]
    [InlineData("dx11", GraphicsBackend.DirectX11)]
    [InlineData("d3d11", GraphicsBackend.DirectX11)]
    [InlineData("DX12", GraphicsBackend.DirectX12)]
    [InlineData("DirectX12", GraphicsBackend.DirectX12)]
    [InlineData("metal", GraphicsBackend.Metal)]
    [InlineData("null", GraphicsBackend.Null)]
    public void ParsesBackendNames(string value, GraphicsBackend expected)
    {
        Assert.True(RhiBackendRegistry.TryParse(value, out GraphicsBackend backend));
        Assert.Equal(expected, backend);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bogus")]
    [InlineData("99")]
    public void RejectsUnknownBackendNames(string value) =>
        Assert.False(RhiBackendRegistry.TryParse(value, out _));

    [Theory]
    [InlineData(GraphicsBackend.Vulkan, "vulkan")]
    [InlineData(GraphicsBackend.DirectX12, "dx12")]
    [InlineData(GraphicsBackend.DirectX11, "dx11")]
    [InlineData(GraphicsBackend.Null, "null")]
    public void CanonicalNamesRoundTripThroughParse(GraphicsBackend backend, string name)
    {
        Assert.Equal(name, RhiBackendRegistry.NameOf(backend));
        Assert.True(RhiBackendRegistry.TryParse(RhiBackendRegistry.NameOf(backend), out GraphicsBackend parsed));
        Assert.Equal(backend, parsed);
    }

    [Fact]
    public void EveryRegisteredFactoryHasARoundTrippingCanonicalName()
    {
        RhiBackendRegistry.RegisterAll(new FakeFactory(GraphicsBackend.Vulkan, supported: true), new FakeFactory(GraphicsBackend.DirectX12, supported: true));
        foreach (IRhiFactory factory in RhiBackendRegistry.Factories)
        {
            string name = RhiBackendRegistry.NameOf(factory.Backend);
            Assert.True(RhiBackendRegistry.TryParse(name, out GraphicsBackend parsed));
            Assert.Equal(factory.Backend, parsed);
            Assert.Same(factory, RhiBackendRegistry.Find(name));
        }
    }

    [Fact]
    public void RegisterReplacesTheSameBackendAndKeepsOrder()
    {
        FakeFactory first = new(GraphicsBackend.DirectX12, supported: true);
        RhiBackendRegistry.Register(first);
        RhiBackendRegistry.RegisterAll(new NullRHIFactory(), new FakeFactory(GraphicsBackend.DirectX12, supported: false));
        Assert.Equal(2, RhiBackendRegistry.Factories.Count);
        Assert.False(RhiBackendRegistry.Find(GraphicsBackend.DirectX12)!.IsSupported());
        Assert.IsType<NullRHIFactory>(RhiBackendRegistry.Find(GraphicsBackend.Null));
    }

    [Fact]
    public void SelectUsesTheFirstSupportedBackendWhenNoNameIsRequested()
    {
        RhiBackendRegistry.RegisterAll(new FakeFactory(GraphicsBackend.Vulkan, supported: false), new FakeFactory(GraphicsBackend.DirectX12, supported: true), new NullRHIFactory());
        Assert.Equal(GraphicsBackend.DirectX12, RhiBootstrap.Select().Backend);
    }

    [Fact]
    public void SelectPrefersTheRequestedBackendOverRegistrationOrder()
    {
        RhiBackendRegistry.RegisterAll(new NullRHIFactory(), new FakeFactory(GraphicsBackend.Vulkan, supported: true));
        Assert.Equal(GraphicsBackend.Vulkan, RhiBootstrap.Select("vulkan").Backend);
        Assert.Equal(GraphicsBackend.Null, RhiBootstrap.Select("null").Backend);
    }

    [Fact]
    public void SelectFallsBackToNullWhenNoBackendIsRequested()
    {
        RhiBackendRegistry.RegisterAll(new FakeFactory(GraphicsBackend.Vulkan, supported: false), new NullRHIFactory());
        Assert.Equal(GraphicsBackend.Null, RhiBootstrap.Select().Backend);
    }

    [Fact]
    public void SelectRejectsAnUnavailableRequestedBackend()
    {
        RhiBackendRegistry.RegisterAll(new NullRHIFactory());
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => RhiBootstrap.Select("dx12"));
        Assert.Contains("DirectX12", exception.Message);
        Assert.Contains("Null Renderer", exception.Message);
    }

    [Fact]
    public void SelectRejectsAnUnknownBackendName()
    {
        RhiBackendRegistry.RegisterAll(new NullRHIFactory());
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => RhiBootstrap.Select("bogus"));
        Assert.Contains("Null Renderer", exception.Message);
    }

    [Fact]
    public void SelectThrowsWhenNothingIsRegistered()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => RhiBootstrap.Select());
        Assert.Contains("none", exception.Message);
    }
}