using Engine.Core;
using Engine.RHI;

namespace Engine.Backends.Direct3D12;

public sealed class D3D12RHIFactory : IRhiFactory
{
    public string Name => "Direct3D 12 Renderer";

    public GraphicsBackend Backend => GraphicsBackend.DirectX12;

    public bool IsSupported() => OperatingSystem.IsWindows();

    public IRHI Create(ILogger logger) => new D3D12RHI(logger);
}
