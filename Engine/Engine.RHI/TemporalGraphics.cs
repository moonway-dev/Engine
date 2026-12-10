using Engine.Mathematics;

namespace Engine.RHI;

public enum TemporalUpscaler
{
    Native,
    Dlss,
    Fsr,
}

public enum TemporalQuality
{
    Quality,
    Balanced,
    Performance,
    UltraPerformance,
    NativeAA,
}

public enum FrameGenerationMode
{
    Off,
    Dlss,
    Fsr,
    Dlss3X,
    Dlss4X,
    DlssDynamic,
    Dlss5X,
    Dlss6X,
}

public enum TemporalFeature
{
    DlssSuperResolution,
    FsrUpscaling,
    DlssFrameGeneration,
    FsrFrameGeneration,
    DlssRayReconstruction,
}

public readonly record struct TemporalSettings(
    TemporalUpscaler Upscaler,
    TemporalQuality Quality,
    FrameGenerationMode FrameGeneration,
    bool RayReconstruction)
{
    public TemporalSettings Normalized() => new(
        Enum.IsDefined(Upscaler) ? Upscaler : TemporalUpscaler.Native,
        Enum.IsDefined(Quality) ? Quality : TemporalQuality.Quality,
        Enum.IsDefined(FrameGeneration) ? FrameGeneration : FrameGenerationMode.Off,
        RayReconstruction);
}

public readonly record struct TemporalFeatureSupport(bool Supported, string Reason, string? Implementation = null);

public readonly record struct TemporalFrameParameters
{
    public Size2D RenderSize { get; init; }
    public Size2D OutputSize { get; init; }
    public Matrix4x4 View { get; init; }
    public Matrix4x4 Projection { get; init; }
    public Matrix4x4 PreviousView { get; init; }
    public Matrix4x4 PreviousProjection { get; init; }
    public Vector2 Jitter { get; init; }
    public float Exposure { get; init; }
    public float NearPlane { get; init; }
    public float FarPlane { get; init; }
    public float VerticalFov { get; init; }
    public float DeltaTime { get; init; }
    public bool Reset { get; init; }
    public ulong FrameId { get; init; }
    public uint ViewId { get; init; }
}

public readonly record struct TemporalFrame
{
    public TemporalFrameParameters Parameters { get; init; }
    public TemporalFeature Feature { get; init; }
    public TemporalQuality Quality { get; init; }
    public ITexture Color { get; init; }
    public ITexture Depth { get; init; }
    public ITexture Motion { get; init; }
    public ITexture Output { get; init; }
    public ITexture? ReactiveMask { get; init; }
    public ITexture? CompositionMask { get; init; }
    public ITexture? DiffuseAlbedo { get; init; }
    public ITexture? SpecularAlbedo { get; init; }
    public ITexture? NormalRoughness { get; init; }
    public ITexture? SpecularHitDistance { get; init; }
}

public readonly record struct TemporalPresentationFrame
{
    public TemporalFrameParameters Parameters { get; init; }
    public FrameGenerationMode Mode { get; init; }
    public ITexture HudlessColor { get; init; }
    public ITexture Depth { get; init; }
    public ITexture Motion { get; init; }
    public ITexture? UiColor { get; init; }
}

public interface ITemporalGraphics
{
    TemporalFeatureSupport GetSupport(TemporalFeature feature, FrameGenerationMode mode = FrameGenerationMode.Off);
    Size2D GetRenderSize(TemporalFeature feature, TemporalQuality quality, Size2D output);
    bool Evaluate(ICommandBuffer commandBuffer, in TemporalFrame frame);
    bool PrepareFrameGeneration(ICommandBuffer commandBuffer, in TemporalPresentationFrame frame);
    int PresentedFrames { get; }
    void SetFrameGeneration(FrameGenerationMode mode);
    void Invalidate(uint viewId);
    void DisableFeature(TemporalFeature feature, string reason) { }
}
