using System.Text.Json;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Editor.Build;
using Engine.Physics;

namespace Engine.Editor;

public sealed class ProjectSettings
{
    public const int CurrentVersion = 2;

    private const float DefaultLodPixelBudget = 32f;
    private const float MinimumLodPixelBudget = 1f;
    private const float MaximumLodPixelBudget = 512f;

    public int SettingsVersion = CurrentVersion;
    public float Exposure = 1f;
    public AntialiasingMode Antialiasing = AntialiasingMode.Taa;
    public SmaaQuality SmaaQuality = SmaaQuality.High;
    public float LodPixelBudget = DefaultLodPixelBudget;
    public float LodBias = 1f;
    public float LodMaxDistance;
    public float LodCrossFadeDuration = 0.25f;
    public float LodUploadBudgetMs = 2f;
    public float LodGeometryBudgetMs = 2f;
    public int LodMaxLevels = 4;
    public float LodChainRatio = 0.5f;
    public int LodChainMinTriangles = 384;
    public int LodChainMemoryBudgetMiB = 1536;
    public CascadedShadowSettings Shadows = new();
    public float ShadowIntensity = 1f;
    public float ShadowConstantBias = 1.25f;
    public float ShadowSlopeBias = 1.75f;
    public GlobalIlluminationMode GiMode = GlobalIlluminationMode.ScreenSpace;
    public float ScreenSpaceGiIntensity = 0.5f;
    public float ScreenSpaceGiRadius = 1.5f;
    public bool RayTracingEnabled = true;
    public bool RayTracingReflectionsEnabled = true;
    public float RayTracingReflectionStrength = 0.6f;
    public int RayTracingSamples = 2;
    public float RayTracingResolutionScale = 1f;
    public float RayTracingRayBias = 0.002f;
    public float RayTracingMaxDistance = 200f;
    public float RayTracingReflectionRoughnessLimit = 0.3f;
    public ShadowMode ShadowMode = ShadowMode.Cascaded;
    public RayTracingQualityPreset RayTracingShadowQuality = RayTracingQualityPreset.High;
    public RayTracingQualityPreset RayTracingReflectionQuality = RayTracingQualityPreset.High;
    public RayTracingQualityPreset RayTracingGiQuality = RayTracingQualityPreset.High;
    public bool RayTracingAdaptiveQuality = true;
    public string LastScene = string.Empty;
    public bool VSync = true;
    public List<string> PhysicsLayers = ["Default"];
    public List<long> LayerCollisionMasks = [-1L];
    public EngineBuildProfile Build = new();

    public long MaskForLayer(int layer)
    {
        if (layer < 0)
            return -1L;
        if (layer < LayerCollisionMasks.Count)
            return LayerCollisionMasks[layer];
        return -1L;
    }

    public void NormalizeLayers()
    {
        if (PhysicsLayers.Count == 0)
            PhysicsLayers.Add("Default");
        if (PhysicsLayers.Count > global::Engine.Physics.PhysicsLayers.MaxLayers)
            PhysicsLayers.RemoveRange(global::Engine.Physics.PhysicsLayers.MaxLayers, PhysicsLayers.Count - global::Engine.Physics.PhysicsLayers.MaxLayers);
        if (LayerCollisionMasks.Count > PhysicsLayers.Count)
            LayerCollisionMasks.RemoveRange(PhysicsLayers.Count, LayerCollisionMasks.Count - PhysicsLayers.Count);
        while (LayerCollisionMasks.Count < PhysicsLayers.Count)
            LayerCollisionMasks.Add(-1L);
        if (string.IsNullOrWhiteSpace(PhysicsLayers[0]))
            PhysicsLayers[0] = "Default";
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
    };

    public static ProjectSettings Load(string path)
    {
        if (!File.Exists(path))
            return new ProjectSettings();
        string json = File.ReadAllText(path);
        ProjectSettings settings = JsonSerializer.Deserialize<ProjectSettings>(json, SerializerOptions)
            ?? throw new InvalidOperationException($"Project settings file '{path}' is empty or invalid.");
        settings.ApplyLegacyFields(json);
        settings.NormalizeLod();
        settings.Shadows.Validate();
        if (!Enum.IsDefined(settings.Antialiasing))
            settings.Antialiasing = AntialiasingMode.Taa;
        if (!Enum.IsDefined(settings.SmaaQuality))
            settings.SmaaQuality = SmaaQuality.High;
        return settings;
    }

    private void NormalizeLod()
    {
        if (!float.IsFinite(LodPixelBudget) || LodPixelBudget < MinimumLodPixelBudget || LodPixelBudget > MaximumLodPixelBudget)
            LodPixelBudget = DefaultLodPixelBudget;
        if (!float.IsFinite(LodBias) || LodBias <= 0f)
            LodBias = 1f;
        if (!float.IsFinite(LodMaxDistance) || LodMaxDistance < 0f)
            LodMaxDistance = 0f;
        if (!float.IsFinite(LodCrossFadeDuration) || LodCrossFadeDuration < 0f)
            LodCrossFadeDuration = 0.25f;
        if (!float.IsFinite(LodGeometryBudgetMs) || LodGeometryBudgetMs < 0f)
            LodGeometryBudgetMs = 2f;
        if (!float.IsFinite(LodUploadBudgetMs) || LodUploadBudgetMs < 0f)
            LodUploadBudgetMs = 2f;
        LodMaxLevels = Math.Clamp(LodMaxLevels, 1, 8);
        if (!float.IsFinite(LodChainRatio))
            LodChainRatio = 0.5f;
        LodChainRatio = Math.Clamp(LodChainRatio, 0.05f, 0.95f);
        LodChainMinTriangles = Math.Max(4, LodChainMinTriangles);
        LodChainMemoryBudgetMiB = Math.Max(16, LodChainMemoryBudgetMiB);
    }

    private void MigrateLodDefaults()
    {
        LodPixelBudget = DefaultLodPixelBudget;
        LodBias = 1f;
        LodMaxDistance = 0f;
        LodCrossFadeDuration = 0.25f;
        LodUploadBudgetMs = 2f;
        LodGeometryBudgetMs = 2f;
        LodMaxLevels = 4;
        LodChainRatio = 0.5f;
        LodChainMinTriangles = 384;
        LodChainMemoryBudgetMiB = 1536;
    }

    private void ApplyLegacyFields(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return;
            bool versioned = false;
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Name == "SettingsVersion")
                {
                    versioned = true;
                    if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out int version))
                        SettingsVersion = version;
                    continue;
                }
                switch (property.Name)
                {
                    case "ScreenSpaceGiEnabled" when property.Value.ValueKind == JsonValueKind.True && GiMode == GlobalIlluminationMode.ScreenSpace:
                        GiMode = GlobalIlluminationMode.ScreenSpace;
                        break;
                    case "ScreenSpaceGiEnabled" when property.Value.ValueKind == JsonValueKind.False:
                        GiMode = GlobalIlluminationMode.Off;
                        break;
                    case "RayTracingGiEnabled" when property.Value.ValueKind == JsonValueKind.True && RayTracingEnabled:
                        GiMode = GlobalIlluminationMode.RayTraced;
                        break;
                    case "RayTracingShadowsEnabled" when property.Value.ValueKind == JsonValueKind.True && RayTracingEnabled:
                        ShadowMode = ShadowMode.RayTraced;
                        break;
                    case "RayTracingShadowsEnabled" when property.Value.ValueKind == JsonValueKind.False && ShadowMode == ShadowMode.Cascaded:
                        ShadowMode = ShadowMode.Cascaded;
                        break;
                }
            }
            if (versioned && SettingsVersion >= CurrentVersion)
                return;
            SettingsVersion = CurrentVersion;
            MigrateLodDefaults();
        }
        catch (JsonException)
        {
        }
    }

    public static void WriteLastScene(string projectRoot, string scenePath)
    {
        ProjectSettings settings = Load(projectFile(projectRoot));
        settings.LastScene = Path.GetRelativePath(projectRoot, scenePath).Replace(Path.DirectorySeparatorChar, '/');
        settings.Save(projectFile(projectRoot));
    }

    private static string projectFile(string projectRoot) => Path.Combine(projectRoot, "Project.project");

    public static string? ReadLastScene(string projectRoot)
    {
        try
        {
            string projectFile = Path.Combine(projectRoot, "Project.project");
            if (!File.Exists(projectFile))
                return null;
            string relative = Load(projectFile).LastScene;
            if (string.IsNullOrWhiteSpace(relative))
                return null;
            string full = Path.Combine(projectRoot, relative);
            return File.Exists(full) ? full : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));
    }

    public ProjectSettings Clone()
    {
        ProjectSettings copy = (ProjectSettings)MemberwiseClone();
        copy.PhysicsLayers = [..PhysicsLayers];
        copy.LayerCollisionMasks = [..LayerCollisionMasks];
        return copy;
    }

    public void CopyFrom(ProjectSettings source)
    {
        Exposure = source.Exposure;
        Antialiasing = source.Antialiasing;
        SmaaQuality = source.SmaaQuality;
        LodPixelBudget = source.LodPixelBudget;
        LodBias = source.LodBias;
        LodMaxDistance = source.LodMaxDistance;
        LodCrossFadeDuration = source.LodCrossFadeDuration;
        LodUploadBudgetMs = source.LodUploadBudgetMs;
        LodGeometryBudgetMs = source.LodGeometryBudgetMs;
        LodMaxLevels = source.LodMaxLevels;
        LodChainRatio = source.LodChainRatio;
        LodChainMinTriangles = source.LodChainMinTriangles;
        LodChainMemoryBudgetMiB = source.LodChainMemoryBudgetMiB;
        Shadows = source.Shadows;
        ShadowIntensity = source.ShadowIntensity;
        ShadowConstantBias = source.ShadowConstantBias;
        ShadowSlopeBias = source.ShadowSlopeBias;
        GiMode = source.GiMode;
        ScreenSpaceGiIntensity = source.ScreenSpaceGiIntensity;
        ScreenSpaceGiRadius = source.ScreenSpaceGiRadius;
        RayTracingEnabled = source.RayTracingEnabled;
        RayTracingReflectionsEnabled = source.RayTracingReflectionsEnabled;
        RayTracingReflectionStrength = source.RayTracingReflectionStrength;
        RayTracingSamples = source.RayTracingSamples;
        RayTracingResolutionScale = source.RayTracingResolutionScale;
        RayTracingRayBias = source.RayTracingRayBias;
        RayTracingMaxDistance = source.RayTracingMaxDistance;
        RayTracingReflectionRoughnessLimit = source.RayTracingReflectionRoughnessLimit;
        ShadowMode = source.ShadowMode;
        RayTracingShadowQuality = source.RayTracingShadowQuality;
        RayTracingReflectionQuality = source.RayTracingReflectionQuality;
        RayTracingGiQuality = source.RayTracingGiQuality;
        RayTracingAdaptiveQuality = source.RayTracingAdaptiveQuality;
        LastScene = source.LastScene;
        VSync = source.VSync;
        PhysicsLayers = [..source.PhysicsLayers];
        LayerCollisionMasks = [..source.LayerCollisionMasks];
        Build = source.Build;
    }

    public void ApplyTo(RendererModule renderer, Engine.Assets.AssetDatabase? assets = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        renderer.Exposure = Exposure;
        renderer.Antialiasing = Antialiasing;
        renderer.SmaaQuality = SmaaQuality;
        renderer.LodPixelBudget = LodPixelBudget;
        renderer.LodBias = LodBias;
        renderer.LodMaxDistance = LodMaxDistance;
        renderer.LodCrossFadeDuration = LodCrossFadeDuration;
        renderer.LodGeometryBudgetMs = LodGeometryBudgetMs;
        if (assets is not null)
        {
            assets.LodUploadBudgetMs = LodUploadBudgetMs;
            assets.LodOptions = new Engine.Assets.MeshLodChainOptions(
                Math.Max(1, LodMaxLevels),
                Math.Clamp(LodChainRatio, 0.05f, 0.95f),
                Math.Max(4, LodChainMinTriangles),
                Math.Max(16L, LodChainMemoryBudgetMiB) * 1024L * 1024L);
        }
        renderer.ShadowSettings = Shadows;
        renderer.ShadowIntensity = ShadowIntensity;
        renderer.ShadowConstantBias = ShadowConstantBias;
        renderer.ShadowSlopeBias = ShadowSlopeBias;
        renderer.GiMode = GiMode;
        renderer.ScreenSpaceGIIntensity = ScreenSpaceGiIntensity;
        renderer.ScreenSpaceGIRadius = ScreenSpaceGiRadius;
        renderer.RayTracingEnabled = RayTracingEnabled;
        renderer.RayTracingReflectionsEnabled = RayTracingReflectionsEnabled;
        renderer.RayTracingReflectionStrength = RayTracingReflectionStrength;
        renderer.RayTracingSamples = RayTracingSamples;
        renderer.RayTracingResolutionScale = RayTracingResolutionScale;
        renderer.RayTracingRayBias = RayTracingRayBias;
        renderer.RayTracingMaxDistance = RayTracingMaxDistance;
        renderer.RayTracingReflectionRoughnessLimit = RayTracingReflectionRoughnessLimit;
        renderer.ShadowMode = ShadowMode;
        renderer.RayTracingShadowQuality = RayTracingShadowQuality;
        renderer.RayTracingReflectionQuality = RayTracingReflectionQuality;
        renderer.RayTracingGiQuality = RayTracingGiQuality;
        renderer.RayTracingAdaptiveQualityEnabled = RayTracingAdaptiveQuality;
    }

    public static ProjectSettings FromRenderer(RendererModule renderer, bool vsync, Engine.Assets.AssetDatabase? assets = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        Engine.Assets.MeshLodChainOptions options = assets?.LodOptions ?? new Engine.Assets.MeshLodChainOptions();
        return new ProjectSettings
        {
            Exposure = renderer.Exposure,
            Antialiasing = renderer.Antialiasing,
            SmaaQuality = renderer.SmaaQuality,
            LodPixelBudget = renderer.LodPixelBudget,
            LodBias = renderer.LodBias,
            LodMaxDistance = renderer.LodMaxDistance,
            LodCrossFadeDuration = renderer.LodCrossFadeDuration,
            LodGeometryBudgetMs = renderer.LodGeometryBudgetMs,
            LodUploadBudgetMs = assets?.LodUploadBudgetMs ?? 2f,
            LodMaxLevels = options.MaxLevels,
            LodChainRatio = options.Ratio,
            LodChainMinTriangles = options.MinTriangles,
            LodChainMemoryBudgetMiB = (int)(options.MemoryBudget / (1024L * 1024L)),
            Shadows = renderer.ShadowSettings,
            ShadowIntensity = renderer.ShadowIntensity,
            ShadowConstantBias = renderer.ShadowConstantBias,
            ShadowSlopeBias = renderer.ShadowSlopeBias,
            GiMode = renderer.GiMode,
            ScreenSpaceGiIntensity = renderer.ScreenSpaceGIIntensity,
            ScreenSpaceGiRadius = renderer.ScreenSpaceGIRadius,
            RayTracingEnabled = renderer.RayTracingEnabled,
            RayTracingReflectionsEnabled = renderer.RayTracingReflectionsEnabled,
            RayTracingReflectionStrength = renderer.RayTracingReflectionStrength,
            RayTracingSamples = renderer.RayTracingSamples,
            RayTracingResolutionScale = renderer.RayTracingResolutionScale,
            RayTracingRayBias = renderer.RayTracingRayBias,
            RayTracingMaxDistance = renderer.RayTracingMaxDistance,
            RayTracingReflectionRoughnessLimit = renderer.RayTracingReflectionRoughnessLimit,
            ShadowMode = renderer.ShadowMode,
            RayTracingShadowQuality = renderer.RayTracingShadowQuality,
            RayTracingReflectionQuality = renderer.RayTracingReflectionQuality,
            RayTracingGiQuality = renderer.RayTracingGiQuality,
            RayTracingAdaptiveQuality = renderer.RayTracingAdaptiveQualityEnabled,
            VSync = vsync,
        };
    }
}
