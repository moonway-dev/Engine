using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class QualityTests : IDisposable
{
    internal sealed class FakeBackend : IQualityBackend, ITemporalQualityBackend
    {
        public QualityTemporalOptions Temporal { get; set; }
        public QualityUpscaler ActiveUpscaler { get; set; }
        public QualityFrameGeneration ActiveFrameGeneration { get; set; }
        public bool RayReconstructionActive { get; set; }
        public QualityTemporalSupport TemporalSupport { get; set; }

        public bool FrameGenerationProducing { get; set; }
        public ulong GeneratedFrames { get; set; }
        public ulong SubmittedFrames { get; set; }
        public ulong PresentedFrames { get; set; }

        public Dictionary<QualityTemporalFeature, QualityTemporalSupport>? SupportByFeature { get; set; }

        public QualityTemporalSupport GetTemporalSupport(QualityTemporalFeature feature, QualityFrameGeneration mode) =>
            SupportByFeature is { } map && map.TryGetValue(feature, out QualityTemporalSupport support) ? support : TemporalSupport;
        public bool IsRayTracingAvailable { get; set; } = true;
        public bool IsScreenSpaceReflectionsAvailable { get; set; } = true;
        public bool IsAmbientOcclusionAvailable { get; set; } = true;
        public bool IsRayTracedAmbientOcclusionAvailable { get; set; } = true;
        public bool RayTracingEnabled { get; set; }
        public QualityAmbientOcclusionMode AmbientOcclusionMode { get; set; }
        public float ScreenSpaceAoIntensity { get; set; }
        public float ScreenSpaceAoRadius { get; set; }
        public int ScreenSpaceAoSamples { get; set; }
        public float RayTracedAoIntensity { get; set; }
        public float RayTracedAoRadius { get; set; }
        public int RayTracedAoSamples { get; set; }
        private QualityReflectionMode _reflectionMode;
        public QualityReflectionMode ReflectionMode
        {
            get => _reflectionMode;
            set => _reflectionMode = value;
        }
        public bool RayTracingReflectionsEnabled
        {
            get => _reflectionMode == QualityReflectionMode.RayTraced;
            set => _reflectionMode = value ? QualityReflectionMode.RayTraced : QualityReflectionMode.Off;
        }
        public float ScreenSpaceReflectionIntensity { get; set; }
        public float ScreenSpaceReflectionMaxDistance { get; set; }
        public float ScreenSpaceReflectionThickness { get; set; }
        public int ScreenSpaceReflectionSteps { get; set; }
        public float ScreenSpaceReflectionRoughnessLimit { get; set; }
        public float RayTracingReflectionStrength { get; set; }
        public int RayTracingSamples { get; set; }
        public float RayTracingResolutionScale { get; set; }
        public bool RayTracingAdaptiveQualityEnabled { get; set; }
        public QualityShadowMode ShadowMode { get; set; }
        public float ShadowIntensity { get; set; }
        public int ShadowResolution { get; set; }
        public float ShadowDistance { get; set; }
        public QualityGiMode GiMode { get; set; }
        public float ScreenSpaceGIIntensity { get; set; }
        public float ScreenSpaceGIRadius { get; set; }
        public QualityAntialiasing Antialiasing { get; set; }
        public QualitySmaaQuality SmaaQuality { get; set; }
        public QualityPreset RayTracingShadowQuality { get; set; }
        public QualityPreset RayTracingReflectionQuality { get; set; }
        public QualityPreset RayTracingGiQuality { get; set; }
        public float Exposure { get; set; }
        public bool VirtualizedGeometryEnabled { get; set; }
        public float MaxPixelsPerEdge { get; set; }
        public int StreamingPoolSizeMiB { get; set; }
    }

    private readonly FakeBackend _backend = new();

    public QualityTests()
    {
        Quality.Backend = _backend;
    }

    public void Dispose()
    {
        Quality.Backend = null;
    }

    [Fact]
    public void TemporalOptionsKeepRequestedAndActiveModesSeparate()
    {
        _backend.ActiveUpscaler = QualityUpscaler.Fsr;
        _backend.TemporalSupport = new(false, "Restart required", null, RequiresRestart: true);
        Quality.Upscaler = QualityUpscaler.Dlss;
        Quality.UpscalePreset = QualityUpscalePreset.Performance;
        Quality.FrameGeneration = QualityFrameGeneration.Dlss;
        Quality.RayReconstructionEnabled = true;

        Assert.Equal(new QualityTemporalOptions(QualityUpscaler.Dlss, QualityUpscalePreset.Performance,
            QualityFrameGeneration.Dlss, true), _backend.Temporal);
        Assert.Equal(QualityUpscaler.Fsr, Quality.ActiveUpscaler);
        Assert.Equal(QualityFrameGeneration.Off, Quality.ActiveFrameGeneration);
        Assert.False(Quality.RayReconstructionActive);
        Assert.True(Quality.GetTemporalSupport(QualityTemporalFeature.DlssFrameGeneration, QualityFrameGeneration.Dlss).RequiresRestart);
    }

    [Fact]
    public void ReflectionModeSelectsExactlyOneRenderingPath()
    {
        Quality.ReflectionMode = QualityReflectionMode.ScreenSpace;
        Assert.False(Quality.RayTracingReflectionsEnabled);
        Assert.Equal(QualityReflectionMode.ScreenSpace, _backend.ReflectionMode);
        Quality.ReflectionMode = QualityReflectionMode.RayTraced;
        Assert.True(Quality.RayTracingReflectionsEnabled);
        Assert.Equal(QualityReflectionMode.RayTraced, _backend.ReflectionMode);
        Quality.ReflectionMode = QualityReflectionMode.Off;
        Assert.False(Quality.RayTracingReflectionsEnabled);
        Assert.Equal(QualityReflectionMode.Off, _backend.ReflectionMode);
    }

    [Fact]
    public void AmbientOcclusionModeForwardsAndValidates()
    {
        Assert.True(Quality.IsAmbientOcclusionAvailable);
        Assert.True(Quality.IsRayTracedAmbientOcclusionAvailable);
        Quality.AmbientOcclusionMode = QualityAmbientOcclusionMode.ScreenSpace;
        Quality.ScreenSpaceAoIntensity = 1.25f;
        Quality.ScreenSpaceAoRadius = 2f;
        Quality.ScreenSpaceAoSamples = 24;
        Quality.RayTracedAoIntensity = 0.75f;
        Quality.RayTracedAoRadius = 3f;
        Quality.RayTracedAoSamples = 4;
        Assert.Equal(QualityAmbientOcclusionMode.ScreenSpace, _backend.AmbientOcclusionMode);
        Assert.Equal(1.25f, _backend.ScreenSpaceAoIntensity);
        Assert.Equal(2f, _backend.ScreenSpaceAoRadius);
        Assert.Equal(24, _backend.ScreenSpaceAoSamples);
        Assert.Equal(0.75f, _backend.RayTracedAoIntensity);
        Assert.Equal(3f, _backend.RayTracedAoRadius);
        Assert.Equal(4, _backend.RayTracedAoSamples);
        Quality.AmbientOcclusionMode = QualityAmbientOcclusionMode.RayTraced;
        Assert.Equal(QualityAmbientOcclusionMode.RayTraced, _backend.AmbientOcclusionMode);
        Assert.Throws<ArgumentOutOfRangeException>(() => Quality.AmbientOcclusionMode = (QualityAmbientOcclusionMode)99);
    }

    [Fact]
    public void PropertiesForwardToBackend()
    {
        Quality.RayTracingEnabled = false;
        Quality.ReflectionMode = QualityReflectionMode.ScreenSpace;
        Quality.ScreenSpaceReflectionIntensity = 0.7f;
        Quality.ScreenSpaceReflectionMaxDistance = 90f;
        Quality.ScreenSpaceReflectionThickness = 0.3f;
        Quality.ScreenSpaceReflectionSteps = 80;
        Quality.ScreenSpaceReflectionRoughnessLimit = 0.65f;
        Quality.RayTracingReflectionsEnabled = false;
        Quality.RayTracingReflectionStrength = 0.25f;
        Quality.RayTracingSamples = 4;
        Quality.RayTracingResolutionScale = 0.75f;
        Quality.RayTracingAdaptiveQualityEnabled = false;
        Quality.ShadowMode = QualityShadowMode.RayTraced;
        Quality.ShadowIntensity = 0.5f;
        Quality.ShadowResolution = 2048;
        Quality.ShadowDistance = 120f;
        Quality.GiMode = QualityGiMode.RayTraced;
        Quality.ScreenSpaceGIIntensity = 0.8f;
        Quality.ScreenSpaceGIRadius = 2f;
        Quality.Antialiasing = QualityAntialiasing.Smaa;
        Quality.SmaaQuality = QualitySmaaQuality.Ultra;
        Quality.RayTracingShadowQuality = QualityPreset.Low;
        Quality.RayTracingReflectionQuality = QualityPreset.Medium;
        Quality.RayTracingGiQuality = QualityPreset.Ultra;
        Quality.Exposure = 1.5f;
        Quality.VirtualizedGeometryEnabled = false;
        Quality.MaxPixelsPerEdge = 2.5f;
        Quality.StreamingPoolSizeMiB = 768;

        Assert.False(_backend.RayTracingEnabled);
        Assert.Equal(QualityReflectionMode.Off, _backend.ReflectionMode);
        Assert.Equal(0.7f, _backend.ScreenSpaceReflectionIntensity);
        Assert.Equal(90f, _backend.ScreenSpaceReflectionMaxDistance);
        Assert.Equal(0.3f, _backend.ScreenSpaceReflectionThickness);
        Assert.Equal(80, _backend.ScreenSpaceReflectionSteps);
        Assert.Equal(0.65f, _backend.ScreenSpaceReflectionRoughnessLimit);
        Assert.False(_backend.RayTracingReflectionsEnabled);
        Assert.Equal(0.25f, _backend.RayTracingReflectionStrength);
        Assert.Equal(4, _backend.RayTracingSamples);
        Assert.Equal(0.75f, _backend.RayTracingResolutionScale);
        Assert.False(_backend.RayTracingAdaptiveQualityEnabled);
        Assert.Equal(QualityShadowMode.RayTraced, _backend.ShadowMode);
        Assert.Equal(0.5f, _backend.ShadowIntensity);
        Assert.Equal(2048, _backend.ShadowResolution);
        Assert.Equal(120f, _backend.ShadowDistance);
        Assert.Equal(QualityGiMode.RayTraced, _backend.GiMode);
        Assert.Equal(0.8f, _backend.ScreenSpaceGIIntensity);
        Assert.Equal(2f, _backend.ScreenSpaceGIRadius);
        Assert.Equal(QualityAntialiasing.Smaa, _backend.Antialiasing);
        Assert.Equal(QualitySmaaQuality.Ultra, _backend.SmaaQuality);
        Assert.Equal(QualityPreset.Low, _backend.RayTracingShadowQuality);
        Assert.Equal(QualityPreset.Medium, _backend.RayTracingReflectionQuality);
        Assert.Equal(QualityPreset.Ultra, _backend.RayTracingGiQuality);
        Assert.Equal(1.5f, _backend.Exposure);
        Assert.False(_backend.VirtualizedGeometryEnabled);
        Assert.Equal(2.5f, _backend.MaxPixelsPerEdge);
        Assert.Equal(768, _backend.StreamingPoolSizeMiB);
    }

    [Fact]
    public void PropertiesReadBackendValues()
    {
        _backend.RayTracingEnabled = true;
        _backend.ShadowMode = QualityShadowMode.Off;
        _backend.GiMode = QualityGiMode.ScreenSpace;
        _backend.Antialiasing = QualityAntialiasing.Msaa8x;
        _backend.SmaaQuality = QualitySmaaQuality.Medium;

        Assert.True(Quality.RayTracingEnabled);
        Assert.Equal(QualityShadowMode.Off, Quality.ShadowMode);
        Assert.Equal(QualityGiMode.ScreenSpace, Quality.GiMode);
        Assert.Equal(QualityAntialiasing.Msaa8x, Quality.Antialiasing);
        Assert.Equal(QualitySmaaQuality.Medium, Quality.SmaaQuality);
    }

    [Fact]
    public void ApplyPresetLowDisablesRayTracing()
    {
        Quality.ApplyPreset(QualityPreset.Low);

        Assert.False(_backend.RayTracingEnabled);
        Assert.False(_backend.RayTracingReflectionsEnabled);
        Assert.Equal(QualityShadowMode.Cascaded, _backend.ShadowMode);
        Assert.Equal(QualityGiMode.Off, _backend.GiMode);
        Assert.Equal(QualityAntialiasing.Fxaa, _backend.Antialiasing);
        Assert.Equal(QualitySmaaQuality.Low, _backend.SmaaQuality);
        Assert.Equal(1, _backend.RayTracingSamples);
        Assert.Equal(0.5f, _backend.RayTracingResolutionScale);
    }

    [Fact]
    public void ApplyPresetUltraEnablesRayTracingWhenAvailable()
    {
        Quality.ApplyPreset(QualityPreset.Ultra);

        Assert.True(_backend.RayTracingEnabled);
        Assert.True(_backend.RayTracingReflectionsEnabled);
        Assert.Equal(QualityShadowMode.RayTraced, _backend.ShadowMode);
        Assert.Equal(QualityGiMode.RayTraced, _backend.GiMode);
        Assert.Equal(QualitySmaaQuality.Ultra, _backend.SmaaQuality);
        Assert.Equal(4, _backend.RayTracingSamples);
        Assert.Equal(QualityPreset.Ultra, _backend.RayTracingShadowQuality);
        Assert.Equal(QualityPreset.Ultra, _backend.RayTracingReflectionQuality);
        Assert.Equal(QualityPreset.Ultra, _backend.RayTracingGiQuality);
    }

    [Fact]
    public void ApplyPresetFallsBackWhenRayTracingUnavailable()
    {
        _backend.IsRayTracingAvailable = false;

        Quality.ApplyPreset(QualityPreset.Ultra);

        Assert.False(_backend.RayTracingEnabled);
        Assert.False(_backend.RayTracingReflectionsEnabled);
        Assert.Equal(QualityShadowMode.Cascaded, _backend.ShadowMode);
        Assert.Equal(QualityGiMode.ScreenSpace, _backend.GiMode);
    }

    [Fact]
    public void ApplyPresetRejectsUndefinedValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Quality.ApplyPreset((QualityPreset)99));
    }
}
