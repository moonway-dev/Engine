using Engine.Mathematics;

namespace Engine.RHI;

public sealed record RhiRequest
{
    public string ApplicationName { get; init; } = "Engine Application";
    public bool Validation { get; init; }
    public bool VSync { get; init; } = true;
    public Size2D HeadlessExtent { get; init; } = new(1280, 720);
    public RayTracingMode RayTracing { get; init; } = RayTracingMode.Auto;
    public TemporalSettings Temporal { get; init; }
    public uint FramesInFlight { get; init; } = 2;
}
