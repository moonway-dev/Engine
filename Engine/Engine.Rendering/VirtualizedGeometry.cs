namespace Engine.Rendering;

public enum VirtualizedGeometryPreset
{
    Low,
    Medium,
    High,
    Ultra,
    Custom,
}

public sealed record VirtualizedGeometrySettings
{
    public const float MinimumPixelsPerEdge = 0.25f;
    public const float MaximumPixelsPerEdge = 16f;
    public const int MinimumTrianglesPerCluster = 32;
    public const int MaximumTrianglesPerCluster = 256;
    public const int MinimumClustersPerGroup = 2;
    public const int MaximumClustersPerGroup = 8;
    public const int MinimumStreamingPoolMiB = 64;
    public const int MaximumStreamingPoolMiB = 16384;
    public const float MinimumDicingRate = 0.25f;
    public const float MaximumDicingRate = 4f;
    public const float MaximumDisplacementLimit = 16f;
    public const float MaximumBudgetMilliseconds = 32f;
    public const int MaximumForcedClusterLevel = 24;
    public const float MaximumFullDetailDistance = 10000f;

    public bool Enabled { get; init; } = true;
    public VirtualizedGeometryPreset Preset { get; init; } = VirtualizedGeometryPreset.High;
    public float MaxPixelsPerEdge { get; init; } = 0.75f;
    public float FullDetailDistance { get; init; } = 16f;
    public int TrianglesPerCluster { get; init; } = 128;
    public int ClustersPerGroup { get; init; } = 4;
    public float ProxyTrianglePercent { get; init; } = 100f;
    public bool PreserveArea { get; init; }
    public int StreamingPoolSizeMiB { get; init; } = 1024;
    public bool Tessellation { get; init; } = true;
    public float DicingRate { get; init; } = 1f;
    public float DisplacementScale { get; init; } = 0.02f;
    public float MaxDisplacement { get; init; } = 0.02f;
    public float UploadBudgetMs { get; init; } = 2f;
    public float BuildBudgetMs { get; init; } = 2f;
    public int ForcedClusterLevel { get; init; } = -1;

    public static VirtualizedGeometrySettings Default => new();

    public static VirtualizedGeometrySettings ForPreset(VirtualizedGeometryPreset preset) => preset switch
    {
        VirtualizedGeometryPreset.Low => Default with
        {
            Preset = preset,
            MaxPixelsPerEdge = 4f,
            FullDetailDistance = 0f,
            TrianglesPerCluster = 96,
            ProxyTrianglePercent = 25f,
            Tessellation = false,
            StreamingPoolSizeMiB = 256,
        },
        VirtualizedGeometryPreset.Medium => Default with
        {
            Preset = preset,
            MaxPixelsPerEdge = 2.5f,
            FullDetailDistance = 0f,
            TrianglesPerCluster = 128,
            ProxyTrianglePercent = 60f,
            Tessellation = false,
            StreamingPoolSizeMiB = 512,
        },
        VirtualizedGeometryPreset.Ultra => Default with
        {
            Preset = preset,
            MaxPixelsPerEdge = 0.35f,
            FullDetailDistance = 32f,
            TrianglesPerCluster = 256,
            DicingRate = 4f,
            DisplacementScale = 0.04f,
            MaxDisplacement = 0.04f,
            StreamingPoolSizeMiB = 2048,
        },
        VirtualizedGeometryPreset.Custom => Default with { Preset = preset },
        _ => Default,
    };

    public bool MatchesPreset(VirtualizedGeometryPreset preset)
    {
        if (preset == VirtualizedGeometryPreset.Custom)
            return true;
        VirtualizedGeometrySettings target = ForPreset(preset);
        return MaxPixelsPerEdge == target.MaxPixelsPerEdge
            && FullDetailDistance == target.FullDetailDistance
            && TrianglesPerCluster == target.TrianglesPerCluster
            && ClustersPerGroup == target.ClustersPerGroup
            && ProxyTrianglePercent == target.ProxyTrianglePercent
            && StreamingPoolSizeMiB == target.StreamingPoolSizeMiB
            && Tessellation == target.Tessellation
            && DicingRate == target.DicingRate
            && DisplacementScale == target.DisplacementScale
            && MaxDisplacement == target.MaxDisplacement;
    }

    public VirtualizedGeometrySettings Normalized() => this with
    {
        Preset = Enum.IsDefined(Preset) ? Preset : VirtualizedGeometryPreset.High,
        MaxPixelsPerEdge = Clamp(MaxPixelsPerEdge, MinimumPixelsPerEdge, MaximumPixelsPerEdge, 0.75f),
        FullDetailDistance = Clamp(FullDetailDistance, 0f, MaximumFullDetailDistance, 16f),
        TrianglesPerCluster = Math.Clamp(TrianglesPerCluster, MinimumTrianglesPerCluster, MaximumTrianglesPerCluster),
        ClustersPerGroup = Math.Clamp(ClustersPerGroup, MinimumClustersPerGroup, MaximumClustersPerGroup),
        ProxyTrianglePercent = Clamp(ProxyTrianglePercent, 0f, 100f, 100f),
        StreamingPoolSizeMiB = Math.Clamp(StreamingPoolSizeMiB, MinimumStreamingPoolMiB, MaximumStreamingPoolMiB),
        DicingRate = Clamp(DicingRate, MinimumDicingRate, MaximumDicingRate, 1f),
        DisplacementScale = Clamp(DisplacementScale, 0f, MaximumDisplacementLimit, 0.02f),
        MaxDisplacement = Clamp(MaxDisplacement, 0f, MaximumDisplacementLimit, 0.02f),
        UploadBudgetMs = Clamp(UploadBudgetMs, 0f, MaximumBudgetMilliseconds, 2f),
        BuildBudgetMs = Clamp(BuildBudgetMs, 0f, MaximumBudgetMilliseconds, 2f),
        ForcedClusterLevel = Math.Clamp(ForcedClusterLevel, -1, MaximumForcedClusterLevel),
    };

    public void Validate()
    {
        if (!Enum.IsDefined(Preset))
            throw new ArgumentOutOfRangeException(nameof(Preset));
        ValidateRange(MaxPixelsPerEdge, MinimumPixelsPerEdge, MaximumPixelsPerEdge, nameof(MaxPixelsPerEdge));
        ValidateRange(FullDetailDistance, 0f, MaximumFullDetailDistance, nameof(FullDetailDistance));
        ValidateRange(ProxyTrianglePercent, 0f, 100f, nameof(ProxyTrianglePercent));
        ValidateRange(DicingRate, MinimumDicingRate, MaximumDicingRate, nameof(DicingRate));
        ValidateRange(DisplacementScale, 0f, MaximumDisplacementLimit, nameof(DisplacementScale));
        ValidateRange(MaxDisplacement, 0f, MaximumDisplacementLimit, nameof(MaxDisplacement));
        ValidateRange(UploadBudgetMs, 0f, MaximumBudgetMilliseconds, nameof(UploadBudgetMs));
        ValidateRange(BuildBudgetMs, 0f, MaximumBudgetMilliseconds, nameof(BuildBudgetMs));
        if (TrianglesPerCluster < MinimumTrianglesPerCluster || TrianglesPerCluster > MaximumTrianglesPerCluster)
            throw new ArgumentOutOfRangeException(nameof(TrianglesPerCluster));
        if (ClustersPerGroup < MinimumClustersPerGroup || ClustersPerGroup > MaximumClustersPerGroup)
            throw new ArgumentOutOfRangeException(nameof(ClustersPerGroup));
        if (StreamingPoolSizeMiB < MinimumStreamingPoolMiB || StreamingPoolSizeMiB > MaximumStreamingPoolMiB)
            throw new ArgumentOutOfRangeException(nameof(StreamingPoolSizeMiB));
        if (ForcedClusterLevel < -1 || ForcedClusterLevel > MaximumForcedClusterLevel)
            throw new ArgumentOutOfRangeException(nameof(ForcedClusterLevel));
    }

    private static float Clamp(float value, float minimum, float maximum, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    private static void ValidateRange(float value, float minimum, float maximum, string name)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentOutOfRangeException(name);
    }
}
