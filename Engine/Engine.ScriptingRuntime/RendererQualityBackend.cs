using Engine.Rendering;
using Engine.RHI;
using RenderAntialiasingMode = Engine.Rendering.AntialiasingMode;
using RenderGiMode = Engine.Rendering.GlobalIlluminationMode;
using RenderReflectionMode = Engine.Rendering.ReflectionMode;
using RenderQualityPreset = Engine.Rendering.RayTracingQualityPreset;
using RenderShadowMode = Engine.Rendering.ShadowMode;
using RenderSmaaQuality = Engine.Rendering.SmaaQuality;

namespace Engine.Scripting;

internal sealed class RendererQualityBackend(RendererModule renderer, Action<VirtualizedGeometrySettings>? geometryChanged = null,
    Action<TemporalSettings>? temporalChanged = null) : IQualityBackend, IAdvancedQualityBackend, ITemporalQualityBackend
{
    public QualityTemporalOptions Temporal
    {
        get
        {
            TemporalSettings settings = renderer.TemporalSettings;
            return new((QualityUpscaler)settings.Upscaler, (QualityUpscalePreset)settings.Quality,
                (QualityFrameGeneration)settings.FrameGeneration, settings.RayReconstruction);
        }
        set
        {
            TemporalSettings next = new TemporalSettings((TemporalUpscaler)value.Upscaler, (TemporalQuality)value.Preset,
                (FrameGenerationMode)value.FrameGeneration, value.RayReconstruction).Normalized();
            if (renderer.TemporalSettings == next)
                return;
            renderer.TemporalSettings = next;
            temporalChanged?.Invoke(next);
        }
    }

    public QualityUpscaler ActiveUpscaler => (QualityUpscaler)renderer.ActiveUpscaler;
    public QualityFrameGeneration ActiveFrameGeneration => (QualityFrameGeneration)renderer.ActiveFrameGeneration;
    public bool RayReconstructionActive => renderer.RayReconstructionActive;

    public bool FrameGenerationProducing => renderer.FrameGenerationProducing;

    public ulong GeneratedFrames => renderer.GeneratedFrameCount;

    public ulong SubmittedFrames => renderer.SubmittedFrameCount;

    public ulong PresentedFrames => renderer.PresentedFrameCount;

    public QualityTemporalSupport GetTemporalSupport(QualityTemporalFeature feature, QualityFrameGeneration mode)
    {
        FrameGenerationMode generation = (FrameGenerationMode)mode;
        TemporalFeatureSupport support = renderer.GetTemporalSupport((TemporalFeature)feature, generation);
        bool restart = !support.Supported && feature is (QualityTemporalFeature.DlssFrameGeneration or QualityTemporalFeature.FsrFrameGeneration)
            && renderer.FrameGenerationRequiresRestart(generation);
        return new(support.Supported, support.Reason, support.Implementation, restart);
    }

    public bool IsRayTracingAvailable => renderer.RayTracingAvailable;
    public bool IsScreenSpaceReflectionsAvailable => renderer.ScreenSpaceReflectionsAvailable;
    public bool IsAmbientOcclusionAvailable => renderer.AmbientOcclusionAvailable;
    public bool IsRayTracedAmbientOcclusionAvailable => renderer.RayTracedAmbientOcclusionAvailable;

    public QualityAmbientOcclusionMode AmbientOcclusionMode
    {
        get => (QualityAmbientOcclusionMode)renderer.AmbientOcclusionMode;
        set => renderer.AmbientOcclusionMode = (Engine.Rendering.AmbientOcclusionMode)value;
    }

    public float ScreenSpaceAoIntensity
    {
        get => renderer.ScreenSpaceAoIntensity;
        set => renderer.ScreenSpaceAoIntensity = value;
    }

    public float ScreenSpaceAoRadius
    {
        get => renderer.ScreenSpaceAoRadius;
        set => renderer.ScreenSpaceAoRadius = value;
    }

    public int ScreenSpaceAoSamples
    {
        get => renderer.ScreenSpaceAoSamples;
        set => renderer.ScreenSpaceAoSamples = value;
    }

    public float RayTracedAoIntensity
    {
        get => renderer.RayTracedAoIntensity;
        set => renderer.RayTracedAoIntensity = value;
    }

    public float RayTracedAoRadius
    {
        get => renderer.RayTracedAoRadius;
        set => renderer.RayTracedAoRadius = value;
    }

    public int RayTracedAoSamples
    {
        get => renderer.RayTracedAoSamples;
        set => renderer.RayTracedAoSamples = value;
    }

    public bool RayTracingEnabled
    {
        get => renderer.RayTracingEnabled;
        set => renderer.RayTracingEnabled = value;
    }

    public bool RayTracingReflectionsEnabled
    {
        get => renderer.RayTracingReflectionsEnabled;
        set => renderer.RayTracingReflectionsEnabled = value;
    }

    public QualityReflectionMode ReflectionMode
    {
        get => (QualityReflectionMode)renderer.ReflectionMode;
        set => renderer.ReflectionMode = (RenderReflectionMode)value;
    }

    public float ScreenSpaceReflectionIntensity
    {
        get => renderer.ScreenSpaceReflectionIntensity;
        set => renderer.ScreenSpaceReflectionIntensity = value;
    }

    public float ScreenSpaceReflectionMaxDistance
    {
        get => renderer.ScreenSpaceReflectionMaxDistance;
        set => renderer.ScreenSpaceReflectionMaxDistance = value;
    }

    public float ScreenSpaceReflectionThickness
    {
        get => renderer.ScreenSpaceReflectionThickness;
        set => renderer.ScreenSpaceReflectionThickness = value;
    }

    public int ScreenSpaceReflectionSteps
    {
        get => renderer.ScreenSpaceReflectionSteps;
        set => renderer.ScreenSpaceReflectionSteps = value;
    }

    public float ScreenSpaceReflectionRoughnessLimit
    {
        get => renderer.ScreenSpaceReflectionRoughnessLimit;
        set => renderer.ScreenSpaceReflectionRoughnessLimit = value;
    }

    public float RayTracingReflectionStrength
    {
        get => renderer.RayTracingReflectionStrength;
        set => renderer.RayTracingReflectionStrength = value;
    }

    public int RayTracingSamples
    {
        get => renderer.RayTracingSamples;
        set => renderer.RayTracingSamples = value;
    }

    public float RayTracingResolutionScale
    {
        get => renderer.RayTracingResolutionScale;
        set => renderer.RayTracingResolutionScale = value;
    }

    public bool RayTracingAdaptiveQualityEnabled
    {
        get => renderer.RayTracingAdaptiveQualityEnabled;
        set => renderer.RayTracingAdaptiveQualityEnabled = value;
    }

    public QualityShadowMode ShadowMode
    {
        get => FromShadowMode(renderer.ShadowMode);
        set => renderer.ShadowMode = ToShadowMode(value);
    }

    public float ShadowIntensity
    {
        get => renderer.ShadowIntensity;
        set => renderer.ShadowIntensity = value;
    }

    public int ShadowResolution
    {
        get => renderer.ShadowSettings.Resolution;
        set => renderer.ShadowSettings = renderer.ShadowSettings with { Resolution = value };
    }

    public float ShadowDistance
    {
        get => renderer.ShadowSettings.Distance;
        set => renderer.ShadowSettings = renderer.ShadowSettings with { Distance = value };
    }

    public QualityGiMode GiMode
    {
        get => FromGiMode(renderer.GiMode);
        set => renderer.GiMode = ToGiMode(value);
    }

    public float ScreenSpaceGIIntensity
    {
        get => renderer.ScreenSpaceGIIntensity;
        set => renderer.ScreenSpaceGIIntensity = value;
    }

    public float ScreenSpaceGIRadius
    {
        get => renderer.ScreenSpaceGIRadius;
        set => renderer.ScreenSpaceGIRadius = value;
    }

    public QualityAntialiasing Antialiasing
    {
        get => FromAntialiasing(renderer.Antialiasing);
        set => renderer.Antialiasing = ToAntialiasing(value);
    }

    public QualitySmaaQuality SmaaQuality
    {
        get => FromSmaaQuality(renderer.SmaaQuality);
        set => renderer.SmaaQuality = ToSmaaQuality(value);
    }

    public QualityPreset RayTracingShadowQuality
    {
        get => FromQualityPreset(renderer.RayTracingShadowQuality);
        set => renderer.RayTracingShadowQuality = ToQualityPreset(value);
    }

    public QualityPreset RayTracingReflectionQuality
    {
        get => FromQualityPreset(renderer.RayTracingReflectionQuality);
        set => renderer.RayTracingReflectionQuality = ToQualityPreset(value);
    }

    public QualityPreset RayTracingGiQuality
    {
        get => FromQualityPreset(renderer.RayTracingGiQuality);
        set => renderer.RayTracingGiQuality = ToQualityPreset(value);
    }

    public float Exposure
    {
        get => renderer.Exposure;
        set => renderer.Exposure = value;
    }

    public bool VirtualizedGeometryEnabled
    {
        get => renderer.VirtualizedGeometry.Enabled;
        set => SetGeometry(renderer.VirtualizedGeometry with { Enabled = value });
    }

    public float MaxPixelsPerEdge
    {
        get => renderer.VirtualizedGeometry.MaxPixelsPerEdge;
        set => SetGeometry(renderer.VirtualizedGeometry with
        {
            Preset = VirtualizedGeometryPreset.Custom,
            MaxPixelsPerEdge = value,
        });
    }

    public int StreamingPoolSizeMiB
    {
        get => renderer.VirtualizedGeometry.StreamingPoolSizeMiB;
        set => SetGeometry(renderer.VirtualizedGeometry with
        {
            Preset = VirtualizedGeometryPreset.Custom,
            StreamingPoolSizeMiB = value,
        });
    }

    public VirtualizedGeometryOptions Geometry
    {
        get
        {
            VirtualizedGeometrySettings settings = renderer.VirtualizedGeometry;
            return new VirtualizedGeometryOptions
            {
                Enabled = settings.Enabled,
                MaxPixelsPerEdge = settings.MaxPixelsPerEdge,
                FullDetailDistance = settings.FullDetailDistance,
                TrianglesPerCluster = settings.TrianglesPerCluster,
                ClustersPerGroup = settings.ClustersPerGroup,
                ProxyTrianglePercent = settings.ProxyTrianglePercent,
                StreamingPoolSizeMiB = settings.StreamingPoolSizeMiB,
                Tessellation = settings.Tessellation,
                DicingRate = settings.DicingRate,
                DisplacementScale = settings.DisplacementScale,
                MaxDisplacement = settings.MaxDisplacement,
                UploadBudgetMs = settings.UploadBudgetMs,
                BuildBudgetMs = settings.BuildBudgetMs,
                ForcedClusterLevel = settings.ForcedClusterLevel,
            };
        }
        set => SetGeometry(renderer.VirtualizedGeometry with
        {
            Preset = VirtualizedGeometryPreset.Custom,
            Enabled = value.Enabled,
            MaxPixelsPerEdge = value.MaxPixelsPerEdge,
            FullDetailDistance = value.FullDetailDistance,
            TrianglesPerCluster = value.TrianglesPerCluster,
            ClustersPerGroup = value.ClustersPerGroup,
            ProxyTrianglePercent = value.ProxyTrianglePercent,
            StreamingPoolSizeMiB = value.StreamingPoolSizeMiB,
            Tessellation = value.Tessellation,
            DicingRate = value.DicingRate,
            DisplacementScale = value.DisplacementScale,
            MaxDisplacement = value.MaxDisplacement,
            UploadBudgetMs = value.UploadBudgetMs,
            BuildBudgetMs = value.BuildBudgetMs,
            ForcedClusterLevel = value.ForcedClusterLevel,
        });
    }

    public void ApplyGeometryPreset(QualityPreset preset) =>
        SetGeometry(VirtualizedGeometrySettings.ForPreset((VirtualizedGeometryPreset)preset)
            with { Enabled = renderer.VirtualizedGeometry.Enabled });

    public QualityAntialiasing EffectiveAntialiasing => (QualityAntialiasing)renderer.EffectiveAntialiasing;
    public bool SupportsAntialiasing(QualityAntialiasing mode) => renderer.SupportsAntialiasing((AntialiasingMode)mode);

    private void SetGeometry(VirtualizedGeometrySettings settings)
    {
        settings = Sanitize(settings);
        if (settings == renderer.VirtualizedGeometry)
            return;
        renderer.VirtualizedGeometry = settings;
        geometryChanged?.Invoke(settings);
    }

    private static VirtualizedGeometrySettings Sanitize(VirtualizedGeometrySettings settings)
    {
        VirtualizedGeometrySettings normalized = settings.Normalized();
        normalized.Validate();
        return normalized;
    }

    private static QualityShadowMode FromShadowMode(RenderShadowMode mode) => mode switch
    {
        RenderShadowMode.Off => QualityShadowMode.Off,
        RenderShadowMode.Cascaded => QualityShadowMode.Cascaded,
        RenderShadowMode.RayTraced => QualityShadowMode.RayTraced,
        _ => QualityShadowMode.Off,
    };

    private static RenderShadowMode ToShadowMode(QualityShadowMode mode) => mode switch
    {
        QualityShadowMode.Off => RenderShadowMode.Off,
        QualityShadowMode.Cascaded => RenderShadowMode.Cascaded,
        QualityShadowMode.RayTraced => RenderShadowMode.RayTraced,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static QualityGiMode FromGiMode(RenderGiMode mode) => mode switch
    {
        RenderGiMode.Off => QualityGiMode.Off,
        RenderGiMode.ScreenSpace => QualityGiMode.ScreenSpace,
        RenderGiMode.RayTraced => QualityGiMode.RayTraced,
        _ => QualityGiMode.Off,
    };

    private static RenderGiMode ToGiMode(QualityGiMode mode) => mode switch
    {
        QualityGiMode.Off => RenderGiMode.Off,
        QualityGiMode.ScreenSpace => RenderGiMode.ScreenSpace,
        QualityGiMode.RayTraced => RenderGiMode.RayTraced,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static QualityAntialiasing FromAntialiasing(RenderAntialiasingMode mode) => mode switch
    {
        RenderAntialiasingMode.Off => QualityAntialiasing.Off,
        RenderAntialiasingMode.Taa => QualityAntialiasing.Taa,
        RenderAntialiasingMode.Fxaa => QualityAntialiasing.Fxaa,
        RenderAntialiasingMode.Smaa => QualityAntialiasing.Smaa,
        RenderAntialiasingMode.Msaa => QualityAntialiasing.Msaa,
        RenderAntialiasingMode.Msaa2x => QualityAntialiasing.Msaa2x,
        RenderAntialiasingMode.Msaa8x => QualityAntialiasing.Msaa8x,
        RenderAntialiasingMode.Msaa16x => QualityAntialiasing.Msaa16x,
        RenderAntialiasingMode.SmaaT2x => QualityAntialiasing.SmaaT2x,
        _ => QualityAntialiasing.Off,
    };

    private static RenderAntialiasingMode ToAntialiasing(QualityAntialiasing mode) => mode switch
    {
        QualityAntialiasing.Off => RenderAntialiasingMode.Off,
        QualityAntialiasing.Taa => RenderAntialiasingMode.Taa,
        QualityAntialiasing.Fxaa => RenderAntialiasingMode.Fxaa,
        QualityAntialiasing.Smaa => RenderAntialiasingMode.Smaa,
        QualityAntialiasing.Msaa => RenderAntialiasingMode.Msaa,
        QualityAntialiasing.Msaa2x => RenderAntialiasingMode.Msaa2x,
        QualityAntialiasing.Msaa8x => RenderAntialiasingMode.Msaa8x,
        QualityAntialiasing.Msaa16x => RenderAntialiasingMode.Msaa16x,
        QualityAntialiasing.SmaaT2x => RenderAntialiasingMode.SmaaT2x,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static QualitySmaaQuality FromSmaaQuality(RenderSmaaQuality quality) => quality switch
    {
        RenderSmaaQuality.Low => QualitySmaaQuality.Low,
        RenderSmaaQuality.Medium => QualitySmaaQuality.Medium,
        RenderSmaaQuality.High => QualitySmaaQuality.High,
        RenderSmaaQuality.Ultra => QualitySmaaQuality.Ultra,
        _ => QualitySmaaQuality.High,
    };

    private static RenderSmaaQuality ToSmaaQuality(QualitySmaaQuality quality) => quality switch
    {
        QualitySmaaQuality.Low => RenderSmaaQuality.Low,
        QualitySmaaQuality.Medium => RenderSmaaQuality.Medium,
        QualitySmaaQuality.High => RenderSmaaQuality.High,
        QualitySmaaQuality.Ultra => RenderSmaaQuality.Ultra,
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    };

    private static QualityPreset FromQualityPreset(RenderQualityPreset preset) => preset switch
    {
        RenderQualityPreset.Low => QualityPreset.Low,
        RenderQualityPreset.Medium => QualityPreset.Medium,
        RenderQualityPreset.High => QualityPreset.High,
        RenderQualityPreset.Ultra => QualityPreset.Ultra,
        _ => QualityPreset.High,
    };

    private static RenderQualityPreset ToQualityPreset(QualityPreset preset) => preset switch
    {
        QualityPreset.Low => RenderQualityPreset.Low,
        QualityPreset.Medium => RenderQualityPreset.Medium,
        QualityPreset.High => RenderQualityPreset.High,
        QualityPreset.Ultra => RenderQualityPreset.Ultra,
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };
}
