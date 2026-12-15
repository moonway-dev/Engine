namespace Engine.Scripting;

public enum QualityShadowMode
{
    Off,
    Cascaded,
    RayTraced,
}

public enum QualityGiMode
{
    Off,
    ScreenSpace,
    RayTraced,
}

public enum QualityAntialiasing
{
    Off,
    Taa,
    Fxaa,
    Smaa,
    Msaa,
    Msaa2x,
    Msaa8x,
    Msaa16x,
    SmaaT2x,
}

public enum QualitySmaaQuality
{
    Low,
    Medium,
    High,
    Ultra,
}

public enum QualityPreset
{
    Low,
    Medium,
    High,
    Ultra,
}

public sealed record VirtualizedGeometryOptions
{
    public bool Enabled { get; init; } = true;
    public float MaxPixelsPerEdge { get; init; } = 0.75f;
    public float FullDetailDistance { get; init; } = 16f;
    public int TrianglesPerCluster { get; init; } = 128;
    public int ClustersPerGroup { get; init; } = 4;
    public float ProxyTrianglePercent { get; init; } = 100f;
    public int StreamingPoolSizeMiB { get; init; } = 1024;
    public bool Tessellation { get; init; } = true;
    public float DicingRate { get; init; } = 1f;
    public float DisplacementScale { get; init; } = 0.02f;
    public float MaxDisplacement { get; init; } = 0.02f;
    public float UploadBudgetMs { get; init; } = 2f;
    public float BuildBudgetMs { get; init; } = 2f;
    public int ForcedClusterLevel { get; init; } = -1;
}

internal interface IAdvancedQualityBackend
{
    VirtualizedGeometryOptions Geometry { get; set; }
    void ApplyGeometryPreset(QualityPreset preset);
    QualityAntialiasing EffectiveAntialiasing { get; }
    bool SupportsAntialiasing(QualityAntialiasing mode);
}

internal interface IQualityBackend
{
    bool IsRayTracingAvailable { get; }
    bool RayTracingEnabled { get; set; }
    bool RayTracingReflectionsEnabled { get; set; }
    float RayTracingReflectionStrength { get; set; }
    int RayTracingSamples { get; set; }
    float RayTracingResolutionScale { get; set; }
    bool RayTracingAdaptiveQualityEnabled { get; set; }
    QualityShadowMode ShadowMode { get; set; }
    float ShadowIntensity { get; set; }
    int ShadowResolution { get; set; }
    float ShadowDistance { get; set; }
    QualityGiMode GiMode { get; set; }
    float ScreenSpaceGIIntensity { get; set; }
    float ScreenSpaceGIRadius { get; set; }
    QualityAntialiasing Antialiasing { get; set; }
    QualitySmaaQuality SmaaQuality { get; set; }
    QualityPreset RayTracingShadowQuality { get; set; }
    QualityPreset RayTracingReflectionQuality { get; set; }
    QualityPreset RayTracingGiQuality { get; set; }
    float Exposure { get; set; }
    bool VirtualizedGeometryEnabled { get; set; }
    float MaxPixelsPerEdge { get; set; }
    int StreamingPoolSizeMiB { get; set; }
}

public static partial class Quality
{
    private const QualityShadowMode DefaultShadowMode = QualityShadowMode.Cascaded;
    private const QualityGiMode DefaultGiMode = QualityGiMode.ScreenSpace;
    private const QualityAntialiasing DefaultAntialiasing = QualityAntialiasing.Taa;
    private const QualitySmaaQuality DefaultSmaaQuality = QualitySmaaQuality.High;
    private const QualityPreset DefaultRayTracingQuality = QualityPreset.High;
    private const float DefaultRayTracingReflectionStrength = 0.6f;
    private const int DefaultRayTracingSamples = 2;
    private const float DefaultRayTracingResolutionScale = 1f;
    private const float DefaultShadowIntensity = 1f;
    private const int DefaultShadowResolution = 1024;
    private const float DefaultShadowDistance = 80f;
    private const float DefaultScreenSpaceGIIntensity = 0.5f;
    private const float DefaultScreenSpaceGIRadius = 1.5f;
    private const float DefaultExposure = 1f;
    private const bool DefaultVirtualizedGeometryEnabled = true;
    private const float DefaultMaxPixelsPerEdge = 0.75f;
    private const int DefaultStreamingPoolSizeMiB = 1024;

    internal static IQualityBackend? Backend { get; set; }

    public static VirtualizedGeometryOptions VirtualizedGeometry
    {
        get => (Backend as IAdvancedQualityBackend)?.Geometry ?? new VirtualizedGeometryOptions();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Backend is IAdvancedQualityBackend advanced)
                advanced.Geometry = value;
        }
    }

    public static QualityAntialiasing EffectiveAntialiasing =>
        (Backend as IAdvancedQualityBackend)?.EffectiveAntialiasing ?? Antialiasing;

    public static bool SupportsAntialiasing(QualityAntialiasing mode) =>
        Enum.IsDefined(mode) && ((Backend as IAdvancedQualityBackend)?.SupportsAntialiasing(mode) ?? false);

    public static bool TrySetAntialiasing(QualityAntialiasing mode)
    {
        if (!SupportsAntialiasing(mode))
            return false;
        Antialiasing = mode;
        return true;
    }

    public static void ApplyVirtualizedGeometryPreset(QualityPreset preset)
    {
        if (!Enum.IsDefined(preset))
            throw new ArgumentOutOfRangeException(nameof(preset));
        (Backend as IAdvancedQualityBackend)?.ApplyGeometryPreset(preset);
    }

    public static bool IsAvailable => Backend is not null;

    public static bool IsRayTracingAvailable => Backend?.IsRayTracingAvailable ?? false;

    public static bool RayTracingEnabled
    {
        get => Backend?.RayTracingEnabled ?? false;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingEnabled = value;
        }
    }

    public static bool RayTracingReflectionsEnabled
    {
        get => Backend?.RayTracingReflectionsEnabled ?? false;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingReflectionsEnabled = value;
        }
    }

    public static float RayTracingReflectionStrength
    {
        get => Backend?.RayTracingReflectionStrength ?? DefaultRayTracingReflectionStrength;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingReflectionStrength = value;
        }
    }

    public static int RayTracingSamples
    {
        get => Backend?.RayTracingSamples ?? DefaultRayTracingSamples;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingSamples = value;
        }
    }

    public static float RayTracingResolutionScale
    {
        get => Backend?.RayTracingResolutionScale ?? DefaultRayTracingResolutionScale;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingResolutionScale = value;
        }
    }

    public static bool RayTracingAdaptiveQualityEnabled
    {
        get => Backend?.RayTracingAdaptiveQualityEnabled ?? true;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingAdaptiveQualityEnabled = value;
        }
    }

    public static QualityShadowMode ShadowMode
    {
        get => Backend?.ShadowMode ?? DefaultShadowMode;
        set
        {
            if (Backend is { } backend)
                backend.ShadowMode = value;
        }
    }

    public static float ShadowIntensity
    {
        get => Backend?.ShadowIntensity ?? DefaultShadowIntensity;
        set
        {
            if (Backend is { } backend)
                backend.ShadowIntensity = value;
        }
    }

    public static int ShadowResolution
    {
        get => Backend?.ShadowResolution ?? DefaultShadowResolution;
        set
        {
            if (Backend is { } backend)
                backend.ShadowResolution = value;
        }
    }

    public static float ShadowDistance
    {
        get => Backend?.ShadowDistance ?? DefaultShadowDistance;
        set
        {
            if (Backend is { } backend)
                backend.ShadowDistance = value;
        }
    }

    public static QualityGiMode GiMode
    {
        get => Backend?.GiMode ?? DefaultGiMode;
        set
        {
            if (Backend is { } backend)
                backend.GiMode = value;
        }
    }

    public static float ScreenSpaceGIIntensity
    {
        get => Backend?.ScreenSpaceGIIntensity ?? DefaultScreenSpaceGIIntensity;
        set
        {
            if (Backend is { } backend)
                backend.ScreenSpaceGIIntensity = value;
        }
    }

    public static float ScreenSpaceGIRadius
    {
        get => Backend?.ScreenSpaceGIRadius ?? DefaultScreenSpaceGIRadius;
        set
        {
            if (Backend is { } backend)
                backend.ScreenSpaceGIRadius = value;
        }
    }

    public static QualityAntialiasing Antialiasing
    {
        get => Backend?.Antialiasing ?? DefaultAntialiasing;
        set
        {
            if (Backend is { } backend)
                backend.Antialiasing = value;
        }
    }

    public static QualitySmaaQuality SmaaQuality
    {
        get => Backend?.SmaaQuality ?? DefaultSmaaQuality;
        set
        {
            if (Backend is { } backend)
                backend.SmaaQuality = value;
        }
    }

    public static QualityPreset RayTracingShadowQuality
    {
        get => Backend?.RayTracingShadowQuality ?? DefaultRayTracingQuality;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingShadowQuality = value;
        }
    }

    public static QualityPreset RayTracingReflectionQuality
    {
        get => Backend?.RayTracingReflectionQuality ?? DefaultRayTracingQuality;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingReflectionQuality = value;
        }
    }

    public static QualityPreset RayTracingGiQuality
    {
        get => Backend?.RayTracingGiQuality ?? DefaultRayTracingQuality;
        set
        {
            if (Backend is { } backend)
                backend.RayTracingGiQuality = value;
        }
    }

    public static float Exposure
    {
        get => Backend?.Exposure ?? DefaultExposure;
        set
        {
            if (Backend is { } backend)
                backend.Exposure = value;
        }
    }

    public static bool VirtualizedGeometryEnabled
    {
        get => Backend?.VirtualizedGeometryEnabled ?? DefaultVirtualizedGeometryEnabled;
        set
        {
            if (Backend is { } backend)
                backend.VirtualizedGeometryEnabled = value;
        }
    }

    public static float MaxPixelsPerEdge
    {
        get => Backend?.MaxPixelsPerEdge ?? DefaultMaxPixelsPerEdge;
        set
        {
            if (Backend is { } backend)
                backend.MaxPixelsPerEdge = value;
        }
    }

    public static int StreamingPoolSizeMiB
    {
        get => Backend?.StreamingPoolSizeMiB ?? DefaultStreamingPoolSizeMiB;
        set
        {
            if (Backend is { } backend)
                backend.StreamingPoolSizeMiB = value;
        }
    }

    public static void ApplyPreset(QualityPreset preset)
    {
        if (!Enum.IsDefined(preset))
            throw new ArgumentOutOfRangeException(nameof(preset));

        bool rayTracing = preset is QualityPreset.High or QualityPreset.Ultra && IsRayTracingAvailable;
        RayTracingEnabled = rayTracing;
        RayTracingReflectionsEnabled = rayTracing;
        RayTracingAdaptiveQualityEnabled = rayTracing;
        RayTracingShadowQuality = preset;
        RayTracingReflectionQuality = preset;
        RayTracingGiQuality = preset;
        ShadowMode = rayTracing ? QualityShadowMode.RayTraced : QualityShadowMode.Cascaded;
        GiMode = rayTracing
            ? QualityGiMode.RayTraced
            : preset == QualityPreset.Low
                ? QualityGiMode.Off
                : QualityGiMode.ScreenSpace;
        Antialiasing = preset == QualityPreset.Low ? QualityAntialiasing.Fxaa : QualityAntialiasing.Taa;
        SmaaQuality = preset switch
        {
            QualityPreset.Low => QualitySmaaQuality.Low,
            QualityPreset.Medium => QualitySmaaQuality.Medium,
            QualityPreset.High => QualitySmaaQuality.High,
            _ => QualitySmaaQuality.Ultra,
        };
        RayTracingResolutionScale = preset switch
        {
            QualityPreset.Low => 0.5f,
            QualityPreset.Medium => 0.75f,
            _ => 1f,
        };
        RayTracingSamples = preset switch
        {
            QualityPreset.Low => 1,
            QualityPreset.Medium => 2,
            QualityPreset.High => 2,
            _ => 4,
        };
        if (Backend is IAdvancedQualityBackend advanced)
        {
            advanced.ApplyGeometryPreset(preset);
            return;
        }
        MaxPixelsPerEdge = preset switch
        {
            QualityPreset.Low => 4f,
            QualityPreset.Medium => 2.5f,
            QualityPreset.High => 0.75f,
            _ => 0.35f,
        };
        StreamingPoolSizeMiB = preset switch
        {
            QualityPreset.Low => 256,
            QualityPreset.Medium => 512,
            QualityPreset.High => 1024,
            _ => 2048,
        };
    }

    public static void LoadPreferences() => LoadPreferences(true);

    public static void LoadPreferences(bool includeTemporal)
    {
        if (Preferences.HasKey("Quality.RayTracingEnabled")) RayTracingEnabled = Preferences.GetBool("Quality.RayTracingEnabled");
        if (Preferences.HasKey("Quality.RayTracingReflectionsEnabled")) RayTracingReflectionsEnabled = Preferences.GetBool("Quality.RayTracingReflectionsEnabled");
        if (Preferences.HasKey("Quality.RayTracingAdaptiveQualityEnabled")) RayTracingAdaptiveQualityEnabled = Preferences.GetBool("Quality.RayTracingAdaptiveQualityEnabled");
        if (Preferences.HasKey("Quality.ShadowMode")) ShadowMode = ReadEnum("Quality.ShadowMode", ShadowMode);
        if (Preferences.HasKey("Quality.GiMode")) GiMode = ReadEnum("Quality.GiMode", GiMode);
        if (Preferences.HasKey("Quality.Antialiasing")) Antialiasing = ReadEnum("Quality.Antialiasing", Antialiasing);
        if (Preferences.HasKey("Quality.SmaaQuality")) SmaaQuality = ReadEnum("Quality.SmaaQuality", SmaaQuality);
        if (Preferences.HasKey("Quality.RayTracingShadowQuality")) RayTracingShadowQuality = ReadEnum("Quality.RayTracingShadowQuality", RayTracingShadowQuality);
        if (Preferences.HasKey("Quality.RayTracingReflectionQuality")) RayTracingReflectionQuality = ReadEnum("Quality.RayTracingReflectionQuality", RayTracingReflectionQuality);
        if (Preferences.HasKey("Quality.RayTracingGiQuality")) RayTracingGiQuality = ReadEnum("Quality.RayTracingGiQuality", RayTracingGiQuality);
        if (Preferences.HasKey("Quality.RayTracingReflectionStrength")) RayTracingReflectionStrength = Preferences.GetFloat("Quality.RayTracingReflectionStrength");
        int samples = Preferences.GetInt("Quality.RayTracingSamples");
        if (samples is >= 1 and <= 8)
            RayTracingSamples = samples;
        float scale = Preferences.GetFloat("Quality.RayTracingResolutionScale");
        if (scale is >= 0.25f and <= 1f)
            RayTracingResolutionScale = scale;
        if (Preferences.HasKey("Quality.ShadowIntensity")) ShadowIntensity = Preferences.GetFloat("Quality.ShadowIntensity");
        int resolution = Preferences.GetInt("Quality.ShadowResolution");
        if (resolution is >= 128 and <= 2048 && (resolution & (resolution - 1)) == 0)
            ShadowResolution = resolution;
        float distance = Preferences.GetFloat("Quality.ShadowDistance");
        if (float.IsFinite(distance) && distance > 0f)
            ShadowDistance = distance;
        if (Preferences.HasKey("Quality.ScreenSpaceGIIntensity")) ScreenSpaceGIIntensity = Preferences.GetFloat("Quality.ScreenSpaceGIIntensity");
        if (Preferences.HasKey("Quality.ScreenSpaceGIRadius")) ScreenSpaceGIRadius = Preferences.GetFloat("Quality.ScreenSpaceGIRadius");
        if (Preferences.HasKey("Quality.Exposure")) Exposure = Preferences.GetFloat("Quality.Exposure");
        if (Preferences.HasKey("Quality.VirtualizedGeometryEnabled")) VirtualizedGeometryEnabled = Preferences.GetBool("Quality.VirtualizedGeometryEnabled");
        if (Preferences.HasKey("Quality.MaxPixelsPerEdge")) MaxPixelsPerEdge = Preferences.GetFloat("Quality.MaxPixelsPerEdge");
        if (Preferences.HasKey("Quality.Geometry"))
        {
            VirtualizedGeometryOptions current = VirtualizedGeometry;
            VirtualizedGeometry = current with
            {
                FullDetailDistance = Preferences.GetFloat("Quality.FullDetailDistance", current.FullDetailDistance),
                Tessellation = Preferences.GetBool("Quality.Tessellation", current.Tessellation),
                DicingRate = Preferences.GetFloat("Quality.DicingRate", current.DicingRate),
            };
        }
        if (!includeTemporal)
            return;
        if (Preferences.HasKey("Quality.Upscaler")) Upscaler = ReadEnum("Quality.Upscaler", Upscaler);
        if (Preferences.HasKey("Quality.UpscalePreset")) UpscalePreset = ReadEnum("Quality.UpscalePreset", UpscalePreset);
        if (Preferences.HasKey("Quality.FrameGeneration")) FrameGeneration = ReadEnum("Quality.FrameGeneration", FrameGeneration);
        if (Preferences.HasKey("Quality.RayReconstructionEnabled")) RayReconstructionEnabled = Preferences.GetBool("Quality.RayReconstructionEnabled");
    }

    public static void SavePreferences()
    {
        Preferences.SetBool("Quality.RayTracingEnabled", RayTracingEnabled);
        Preferences.SetBool("Quality.RayTracingReflectionsEnabled", RayTracingReflectionsEnabled);
        Preferences.SetBool("Quality.RayTracingAdaptiveQualityEnabled", RayTracingAdaptiveQualityEnabled);
        Preferences.SetInt("Quality.ShadowMode", (int)ShadowMode);
        Preferences.SetInt("Quality.GiMode", (int)GiMode);
        Preferences.SetInt("Quality.Antialiasing", (int)Antialiasing);
        Preferences.SetInt("Quality.SmaaQuality", (int)SmaaQuality);
        Preferences.SetInt("Quality.RayTracingShadowQuality", (int)RayTracingShadowQuality);
        Preferences.SetInt("Quality.RayTracingReflectionQuality", (int)RayTracingReflectionQuality);
        Preferences.SetInt("Quality.RayTracingGiQuality", (int)RayTracingGiQuality);
        Preferences.SetFloat("Quality.RayTracingReflectionStrength", RayTracingReflectionStrength);
        Preferences.SetInt("Quality.RayTracingSamples", RayTracingSamples);
        Preferences.SetFloat("Quality.RayTracingResolutionScale", RayTracingResolutionScale);
        Preferences.SetFloat("Quality.ShadowIntensity", ShadowIntensity);
        Preferences.SetInt("Quality.ShadowResolution", ShadowResolution);
        Preferences.SetFloat("Quality.ShadowDistance", ShadowDistance);
        Preferences.SetFloat("Quality.ScreenSpaceGIIntensity", ScreenSpaceGIIntensity);
        Preferences.SetFloat("Quality.ScreenSpaceGIRadius", ScreenSpaceGIRadius);
        Preferences.SetFloat("Quality.Exposure", Exposure);
        Preferences.SetBool("Quality.VirtualizedGeometryEnabled", VirtualizedGeometryEnabled);
        Preferences.SetFloat("Quality.MaxPixelsPerEdge", MaxPixelsPerEdge);
        Preferences.SetBool("Quality.Geometry", true);
        Preferences.SetFloat("Quality.FullDetailDistance", VirtualizedGeometry.FullDetailDistance);
        Preferences.SetBool("Quality.Tessellation", VirtualizedGeometry.Tessellation);
        Preferences.SetFloat("Quality.DicingRate", VirtualizedGeometry.DicingRate);
        Preferences.SetInt("Quality.Upscaler", (int)Upscaler);
        Preferences.SetInt("Quality.UpscalePreset", (int)UpscalePreset);
        Preferences.SetInt("Quality.FrameGeneration", (int)FrameGeneration);
        Preferences.SetBool("Quality.RayReconstructionEnabled", RayReconstructionEnabled);
    }

    private static T ReadEnum<T>(string key, T fallback) where T : struct, Enum
    {
        int value = Preferences.GetInt(key, Convert.ToInt32(fallback, System.Globalization.CultureInfo.InvariantCulture));
        return Enum.IsDefined(typeof(T), value) ? (T)Enum.ToObject(typeof(T), value) : fallback;
    }}
