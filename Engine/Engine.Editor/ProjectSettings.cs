using Engine.Core;
using System.Text.Json;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Editor.Build;
using Engine.Physics;
using Engine.RHI;
using Engine.Scripting;

namespace Engine.Editor;

public sealed class ProjectSettings
{
    public const int CurrentVersion = 5;

    public int SettingsVersion = CurrentVersion;
    public int TextureMemoryBudgetMiB;
    public bool TextureTwoChannelNormals;
    public float Exposure = 1f;
    public AntialiasingMode Antialiasing = AntialiasingMode.Taa;
    public SmaaQuality SmaaQuality = SmaaQuality.High;
    public TemporalSettings Temporal;
    public VirtualizedGeometrySettings VirtualizedGeometry = VirtualizedGeometrySettings.Default;
    public CascadedShadowSettings Shadows = new();
    public float ShadowIntensity = 1f;
    public float ShadowConstantBias = 1.25f;
    public float ShadowSlopeBias = 1.75f;
    public AmbientOcclusionMode AmbientOcclusionMode = global::Engine.Rendering.AmbientOcclusionMode.ScreenSpace;
    public float ScreenSpaceAoIntensity = 1f;
    public float ScreenSpaceAoRadius = 1.25f;
    public int ScreenSpaceAoSamples = 16;
    public float RayTracedAoIntensity = 1f;
    public float RayTracedAoRadius = 1.5f;
    public int RayTracedAoSamples = 2;
    public GlobalIlluminationMode GiMode = GlobalIlluminationMode.ScreenSpace;
    public float ScreenSpaceGiIntensity = 0.5f;
    public float ScreenSpaceGiRadius = 1.5f;
    public bool ScreenSpaceGiInterleaved;
    public bool RayTracingEnabled = true;
    public ReflectionMode ReflectionMode = global::Engine.Rendering.ReflectionMode.ScreenSpace;
    public bool RayTracingReflectionsEnabled;
    public float RayTracingReflectionStrength = 0.6f;
    public int RayTracingSamples = 2;
    public float RayTracingResolutionScale = 1f;
    public float RayTracingRayBias = 0.002f;
    public float RayTracingMaxDistance = 200f;
    public float RayTracingReflectionRoughnessLimit = 0.3f;
    public bool ScreenSpaceReflectionsEnabled = true;
    public float ScreenSpaceReflectionIntensity = 0.5f;
    public float ScreenSpaceReflectionMaxDistance = 100f;
    public float ScreenSpaceReflectionThickness = 0.2f;
    public int ScreenSpaceReflectionSteps = 64;
    public float ScreenSpaceReflectionRoughnessLimit = 0.8f;
    public ShadowMode ShadowMode = ShadowMode.Cascaded;
    public RayTracingQualityPreset RayTracingShadowQuality = RayTracingQualityPreset.High;
    public RayTracingQualityPreset RayTracingReflectionQuality = RayTracingQualityPreset.High;
    public RayTracingQualityPreset RayTracingGiQuality = RayTracingQualityPreset.High;
    public bool RayTracingAdaptiveQuality = true;
    public string LastScene = string.Empty;
    public bool VSync = true;
    public List<string> PhysicsLayers = ["Default"];
    public List<long> LayerCollisionMasks = [-1L];
    public AudioMixer[] AudioMixers = [];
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
        settings.TextureMemoryBudgetMiB = Math.Clamp(settings.TextureMemoryBudgetMiB, 0, 1048576);
        settings.Temporal = settings.Temporal.Normalized();
        settings.VirtualizedGeometry = settings.VirtualizedGeometry.Normalized();
        settings.Shadows.Validate();
        if (!Enum.IsDefined(settings.Antialiasing))
            settings.Antialiasing = AntialiasingMode.Taa;
        if (!Enum.IsDefined(settings.SmaaQuality))
            settings.SmaaQuality = SmaaQuality.High;
        return settings;
    }

    private void ApplyLegacyFields(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return;
            bool versioned = false;
            bool reflectionModeSpecified = false;
            bool hasLegacyRtReflections = false;
            bool hasLegacySsr = false;
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Name == "SettingsVersion")
                {
                    versioned = true;
                    if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out int version))
                        SettingsVersion = version;
                    continue;
                }
                if (property.Name == "ReflectionMode")
                {
                    reflectionModeSpecified = true;
                    continue;
                }
                if (property.Name == "RayTracingReflectionsEnabled")
                    hasLegacyRtReflections = true;
                if (property.Name == "ScreenSpaceReflectionsEnabled")
                    hasLegacySsr = true;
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
            if (!reflectionModeSpecified)
            {
                if (hasLegacyRtReflections && RayTracingReflectionsEnabled)
                    ReflectionMode = global::Engine.Rendering.ReflectionMode.RayTraced;
                else if (hasLegacySsr && ScreenSpaceReflectionsEnabled)
                    ReflectionMode = global::Engine.Rendering.ReflectionMode.ScreenSpace;
                else if (hasLegacyRtReflections || hasLegacySsr)
                    ReflectionMode = global::Engine.Rendering.ReflectionMode.Off;
            }
            if (!Enum.IsDefined(ReflectionMode))
                ReflectionMode = global::Engine.Rendering.ReflectionMode.ScreenSpace;
            if (!Enum.IsDefined(AmbientOcclusionMode))
                AmbientOcclusionMode = global::Engine.Rendering.AmbientOcclusionMode.ScreenSpace;
            RayTracingReflectionsEnabled = ReflectionMode == global::Engine.Rendering.ReflectionMode.RayTraced;
            ScreenSpaceReflectionsEnabled = ReflectionMode == global::Engine.Rendering.ReflectionMode.ScreenSpace;
            if (versioned && SettingsVersion >= CurrentVersion)
                return;
            SettingsVersion = CurrentVersion;
        }
        catch (JsonException)
        {
        }
    }

    public static void WriteLastScene(string projectRoot, string scenePath) =>
        WriteLastScene(projectRoot, scenePath, ProjectFilePath.Resolve(projectRoot));

    internal static void WriteLastScene(string projectRoot, string scenePath, string projectPath)
    {
        ProjectSettings settings = Load(projectPath);
        string relative = Path.GetRelativePath(projectRoot, scenePath).Replace(Path.DirectorySeparatorChar, '/');
        if (settings.LastScene == relative)
            return;
        settings.LastScene = relative;
        string temporary = $"{projectPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            settings.Save(temporary);
            File.Move(temporary, projectPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static string? ReadLastScene(string projectRoot)
    {
        try
        {
            string projectFile = ProjectFilePath.Resolve(projectRoot);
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
        copy.AudioMixers = CopyMixers(AudioMixers);
        return copy;
    }

    public void CopyFrom(ProjectSettings source)
    {
        TextureMemoryBudgetMiB = source.TextureMemoryBudgetMiB;
        TextureTwoChannelNormals = source.TextureTwoChannelNormals;
        Exposure = source.Exposure;
        Antialiasing = source.Antialiasing;
        SmaaQuality = source.SmaaQuality;
        Temporal = source.Temporal;
        VirtualizedGeometry = source.VirtualizedGeometry;
        Shadows = source.Shadows;
        ShadowIntensity = source.ShadowIntensity;
        ShadowConstantBias = source.ShadowConstantBias;
        ShadowSlopeBias = source.ShadowSlopeBias;
        AmbientOcclusionMode = source.AmbientOcclusionMode;
        ScreenSpaceAoIntensity = source.ScreenSpaceAoIntensity;
        ScreenSpaceAoRadius = source.ScreenSpaceAoRadius;
        ScreenSpaceAoSamples = source.ScreenSpaceAoSamples;
        RayTracedAoIntensity = source.RayTracedAoIntensity;
        RayTracedAoRadius = source.RayTracedAoRadius;
        RayTracedAoSamples = source.RayTracedAoSamples;
        GiMode = source.GiMode;
        ScreenSpaceGiIntensity = source.ScreenSpaceGiIntensity;
        ScreenSpaceGiRadius = source.ScreenSpaceGiRadius;
        ScreenSpaceGiInterleaved = source.ScreenSpaceGiInterleaved;
        RayTracingEnabled = source.RayTracingEnabled;
        ReflectionMode = source.ReflectionMode;
        RayTracingReflectionsEnabled = source.RayTracingReflectionsEnabled;
        RayTracingReflectionStrength = source.RayTracingReflectionStrength;
        RayTracingSamples = source.RayTracingSamples;
        RayTracingResolutionScale = source.RayTracingResolutionScale;
        RayTracingRayBias = source.RayTracingRayBias;
        RayTracingMaxDistance = source.RayTracingMaxDistance;
        RayTracingReflectionRoughnessLimit = source.RayTracingReflectionRoughnessLimit;
        ScreenSpaceReflectionsEnabled = source.ScreenSpaceReflectionsEnabled;
        ScreenSpaceReflectionIntensity = source.ScreenSpaceReflectionIntensity;
        ScreenSpaceReflectionMaxDistance = source.ScreenSpaceReflectionMaxDistance;
        ScreenSpaceReflectionThickness = source.ScreenSpaceReflectionThickness;
        ScreenSpaceReflectionSteps = source.ScreenSpaceReflectionSteps;
        ScreenSpaceReflectionRoughnessLimit = source.ScreenSpaceReflectionRoughnessLimit;
        ShadowMode = source.ShadowMode;
        RayTracingShadowQuality = source.RayTracingShadowQuality;
        RayTracingReflectionQuality = source.RayTracingReflectionQuality;
        RayTracingGiQuality = source.RayTracingGiQuality;
        RayTracingAdaptiveQuality = source.RayTracingAdaptiveQuality;
        LastScene = source.LastScene;
        VSync = source.VSync;
        PhysicsLayers = [..source.PhysicsLayers];
        LayerCollisionMasks = [..source.LayerCollisionMasks];
        AudioMixers = CopyMixers(source.AudioMixers);
        Build = source.Build;
    }

    internal static AudioMixer[] CopyMixers(IEnumerable<AudioMixer> mixers) =>
        mixers.Select(mixer => new AudioMixer(mixer.Id, mixer.Name, mixer.Volume)).ToArray();

    public void ApplyTo(RendererModule renderer, Engine.Assets.AssetDatabase? assets = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        renderer.Exposure = Exposure;
        renderer.Antialiasing = Antialiasing;
        renderer.SmaaQuality = SmaaQuality;
        renderer.TemporalSettings = Temporal.Normalized();
        renderer.VirtualizedGeometry = VirtualizedGeometry;
        if (assets is not null)
        {
            assets.ApplyTextureSettings(TextureMemoryBudgetMiB, TextureTwoChannelNormals);
            assets.ApplyVirtualizedGeometrySettings(VirtualizedGeometry);
        }
        renderer.ShadowSettings = Shadows;
        renderer.ShadowIntensity = ShadowIntensity;
        renderer.ShadowConstantBias = ShadowConstantBias;
        renderer.ShadowSlopeBias = ShadowSlopeBias;
        renderer.AmbientOcclusionMode = AmbientOcclusionMode;
        renderer.ScreenSpaceAoIntensity = ScreenSpaceAoIntensity;
        renderer.ScreenSpaceAoRadius = ScreenSpaceAoRadius;
        renderer.ScreenSpaceAoSamples = ScreenSpaceAoSamples;
        renderer.RayTracedAoIntensity = RayTracedAoIntensity;
        renderer.RayTracedAoRadius = RayTracedAoRadius;
        renderer.RayTracedAoSamples = RayTracedAoSamples;
        renderer.GiMode = GiMode;
        renderer.ScreenSpaceGIIntensity = ScreenSpaceGiIntensity;
        renderer.ScreenSpaceGIRadius = ScreenSpaceGiRadius;
        renderer.ScreenSpaceGIInterleaved = ScreenSpaceGiInterleaved;
        renderer.RayTracingEnabled = RayTracingEnabled;
        renderer.ReflectionMode = ReflectionMode;
        renderer.RayTracingReflectionStrength = RayTracingReflectionStrength;
        renderer.RayTracingSamples = RayTracingSamples;
        renderer.RayTracingResolutionScale = RayTracingResolutionScale;
        renderer.RayTracingRayBias = RayTracingRayBias;
        renderer.RayTracingMaxDistance = RayTracingMaxDistance;
        renderer.RayTracingReflectionRoughnessLimit = RayTracingReflectionRoughnessLimit;
        renderer.ScreenSpaceReflectionIntensity = ScreenSpaceReflectionIntensity;
        renderer.ScreenSpaceReflectionMaxDistance = ScreenSpaceReflectionMaxDistance;
        renderer.ScreenSpaceReflectionThickness = ScreenSpaceReflectionThickness;
        renderer.ScreenSpaceReflectionSteps = ScreenSpaceReflectionSteps;
        renderer.ScreenSpaceReflectionRoughnessLimit = ScreenSpaceReflectionRoughnessLimit;
        renderer.ShadowMode = ShadowMode;
        renderer.RayTracingShadowQuality = RayTracingShadowQuality;
        renderer.RayTracingReflectionQuality = RayTracingReflectionQuality;
        renderer.RayTracingGiQuality = RayTracingGiQuality;
        renderer.RayTracingAdaptiveQualityEnabled = RayTracingAdaptiveQuality;
    }

    public static ProjectSettings FromRenderer(RendererModule renderer, bool vsync, Engine.Assets.AssetDatabase? assets = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return new ProjectSettings
        {
            TextureMemoryBudgetMiB = assets?.ConfiguredTextureMemoryBudgetMiB ?? 0,
            TextureTwoChannelNormals = assets?.TextureTwoChannelNormals ?? false,
            Exposure = renderer.Exposure,
            Antialiasing = renderer.Antialiasing,
            SmaaQuality = renderer.SmaaQuality,
            Temporal = renderer.TemporalSettings,
            VirtualizedGeometry = renderer.VirtualizedGeometry,
            Shadows = renderer.ShadowSettings,
            ShadowIntensity = renderer.ShadowIntensity,
            ShadowConstantBias = renderer.ShadowConstantBias,
            ShadowSlopeBias = renderer.ShadowSlopeBias,
            AmbientOcclusionMode = renderer.AmbientOcclusionMode,
            ScreenSpaceAoIntensity = renderer.ScreenSpaceAoIntensity,
            ScreenSpaceAoRadius = renderer.ScreenSpaceAoRadius,
            ScreenSpaceAoSamples = renderer.ScreenSpaceAoSamples,
            RayTracedAoIntensity = renderer.RayTracedAoIntensity,
            RayTracedAoRadius = renderer.RayTracedAoRadius,
            RayTracedAoSamples = renderer.RayTracedAoSamples,
            GiMode = renderer.GiMode,
            ScreenSpaceGiIntensity = renderer.ScreenSpaceGIIntensity,
            ScreenSpaceGiRadius = renderer.ScreenSpaceGIRadius,
            ScreenSpaceGiInterleaved = renderer.ScreenSpaceGIInterleaved,
            RayTracingEnabled = renderer.RayTracingEnabled,
            ReflectionMode = renderer.ReflectionMode,
            RayTracingReflectionsEnabled = renderer.RayTracingReflectionsEnabled,
            RayTracingReflectionStrength = renderer.RayTracingReflectionStrength,
            RayTracingSamples = renderer.RayTracingSamples,
            RayTracingResolutionScale = renderer.RayTracingResolutionScale,
            RayTracingRayBias = renderer.RayTracingRayBias,
            RayTracingMaxDistance = renderer.RayTracingMaxDistance,
            RayTracingReflectionRoughnessLimit = renderer.RayTracingReflectionRoughnessLimit,
            ScreenSpaceReflectionsEnabled = renderer.ScreenSpaceReflectionsEnabled,
            ScreenSpaceReflectionIntensity = renderer.ScreenSpaceReflectionIntensity,
            ScreenSpaceReflectionMaxDistance = renderer.ScreenSpaceReflectionMaxDistance,
            ScreenSpaceReflectionThickness = renderer.ScreenSpaceReflectionThickness,
            ScreenSpaceReflectionSteps = renderer.ScreenSpaceReflectionSteps,
            ScreenSpaceReflectionRoughnessLimit = renderer.ScreenSpaceReflectionRoughnessLimit,
            ShadowMode = renderer.ShadowMode,
            RayTracingShadowQuality = renderer.RayTracingShadowQuality,
            RayTracingReflectionQuality = renderer.RayTracingReflectionQuality,
            RayTracingGiQuality = renderer.RayTracingGiQuality,
            RayTracingAdaptiveQuality = renderer.RayTracingAdaptiveQualityEnabled,
            VSync = vsync,
        };
    }
}
