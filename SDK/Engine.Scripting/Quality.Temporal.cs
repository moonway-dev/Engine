namespace Engine.Scripting;

public enum QualityUpscaler
{
    Native,
    Dlss,
    Fsr,
}

public enum QualityUpscalePreset
{
    Quality,
    Balanced,
    Performance,
    UltraPerformance,
    NativeAA,
}

public enum QualityFrameGeneration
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

public enum QualityTemporalFeature
{
    DlssSuperResolution,
    FsrUpscaling,
    DlssFrameGeneration,
    FsrFrameGeneration,
    DlssRayReconstruction,
}

public readonly record struct QualityTemporalOptions(
    QualityUpscaler Upscaler,
    QualityUpscalePreset Preset,
    QualityFrameGeneration FrameGeneration,
    bool RayReconstruction);

public readonly record struct QualityTemporalSupport(bool Supported, string Reason, string? Implementation, bool RequiresRestart = false);

internal interface ITemporalQualityBackend
{
    QualityTemporalOptions Temporal { get; set; }
    QualityUpscaler ActiveUpscaler { get; }
    QualityFrameGeneration ActiveFrameGeneration { get; }
    bool RayReconstructionActive { get; }
    QualityTemporalSupport GetTemporalSupport(QualityTemporalFeature feature, QualityFrameGeneration mode);
    bool FrameGenerationProducing { get; }
    ulong GeneratedFrames { get; }
    ulong SubmittedFrames { get; }
    ulong PresentedFrames { get; }
}

public static partial class Quality
{
    public static QualityTemporalOptions Temporal
    {
        get => (Backend as ITemporalQualityBackend)?.Temporal ?? default;
        set
        {
            if (Backend is ITemporalQualityBackend temporal)
                temporal.Temporal = value;
        }
    }

    public static QualityUpscaler Upscaler
    {
        get => Temporal.Upscaler;
        set => Temporal = Temporal with { Upscaler = value };
    }

    public static QualityUpscalePreset UpscalePreset
    {
        get => Temporal.Preset;
        set => Temporal = Temporal with { Preset = value };
    }

    public static QualityFrameGeneration FrameGeneration
    {
        get => Temporal.FrameGeneration;
        set => Temporal = Temporal with { FrameGeneration = value };
    }

    public static bool RayReconstructionEnabled
    {
        get => Temporal.RayReconstruction;
        set => Temporal = Temporal with { RayReconstruction = value };
    }

    public static QualityUpscaler ActiveUpscaler => (Backend as ITemporalQualityBackend)?.ActiveUpscaler ?? QualityUpscaler.Native;
    public static QualityFrameGeneration ActiveFrameGeneration => (Backend as ITemporalQualityBackend)?.ActiveFrameGeneration ?? QualityFrameGeneration.Off;
    public static bool RayReconstructionActive => (Backend as ITemporalQualityBackend)?.RayReconstructionActive ?? false;

    public static bool FrameGenerationProducing => (Backend as ITemporalQualityBackend)?.FrameGenerationProducing ?? false;

    public static ulong GeneratedFrames => (Backend as ITemporalQualityBackend)?.GeneratedFrames ?? 0;

    public static ulong SubmittedFrames => (Backend as ITemporalQualityBackend)?.SubmittedFrames ?? 0;

    public static ulong PresentedFrames => (Backend as ITemporalQualityBackend)?.PresentedFrames ?? 0;

    public static QualityTemporalSupport GetTemporalSupport(QualityTemporalFeature feature, QualityFrameGeneration mode = QualityFrameGeneration.Off)
    {
        if (!Enum.IsDefined(feature) || !Enum.IsDefined(mode))
            return new(false, "Unknown temporal graphics mode.", null);
        return (Backend as ITemporalQualityBackend)?.GetTemporalSupport(feature, mode)
            ?? new(false, "Temporal graphics are not initialized.", null);
    }
}
