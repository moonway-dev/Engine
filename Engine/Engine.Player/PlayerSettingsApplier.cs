using System.Text.Json;
using Engine.Core;
using Engine.Rendering;
using Engine.RHI;

namespace Engine.Player;

internal static class PlayerSettingsApplier
{
    public static bool ReadVSync(JsonElement root) =>
        root.ValueKind != JsonValueKind.Object || GetBool(root, "VSync", false);

    public static TemporalSettings ReadTemporal(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Temporal", out JsonElement temporal) || temporal.ValueKind != JsonValueKind.Object)
            return default;

        return new TemporalSettings(
            (TemporalUpscaler)GetInt(temporal, "Upscaler", (int)TemporalUpscaler.Native),
            (TemporalQuality)GetInt(temporal, "Quality", (int)TemporalQuality.Quality),
            (FrameGenerationMode)GetInt(temporal, "FrameGeneration", (int)FrameGenerationMode.Off),
            GetBool(temporal, "RayReconstruction", false)).Normalized();
    }

    public static void ApplyTextures(Engine.Assets.AssetDatabase assets, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        assets.ApplyTextureSettings(Math.Clamp(GetInt(root, "TextureMemoryBudgetMiB", 0), 0, 1048576),
            GetBool(root, "TextureTwoChannelNormals", false));
    }

    public static void Apply(RendererModule renderer, JsonElement root)
    {
        renderer.TemporalSettings = ReadTemporal(root);
        if (root.ValueKind != JsonValueKind.Object)
            return;

        renderer.Exposure = GetFloat(root, "Exposure", renderer.Exposure);
        if (TryGetInt(root, "Antialiasing", out int antialiasing))
            renderer.Antialiasing = (AntialiasingMode)antialiasing;
        if (TryGetInt(root, "SmaaQuality", out int smaaQuality))
            renderer.SmaaQuality = (SmaaQuality)smaaQuality;
        if (root.TryGetProperty("VirtualizedGeometry", out JsonElement geometry) && geometry.ValueKind == JsonValueKind.Object)
        {
            VirtualizedGeometrySettings current = renderer.VirtualizedGeometry;
            VirtualizedGeometrySettings settings = current with
            {
                Enabled = GetBool(geometry, "Enabled", current.Enabled),
                Preset = TryGetInt(geometry, "Preset", out int preset) ? (VirtualizedGeometryPreset)preset : current.Preset,
                MaxPixelsPerEdge = GetFloat(geometry, "MaxPixelsPerEdge", current.MaxPixelsPerEdge),
                FullDetailDistance = GetFloat(geometry, "FullDetailDistance", current.FullDetailDistance),
                TrianglesPerCluster = GetInt(geometry, "TrianglesPerCluster", current.TrianglesPerCluster),
                ClustersPerGroup = GetInt(geometry, "ClustersPerGroup", current.ClustersPerGroup),
                ProxyTrianglePercent = GetFloat(geometry, "ProxyTrianglePercent", current.ProxyTrianglePercent),
                PreserveArea = GetBool(geometry, "PreserveArea", current.PreserveArea),
                StreamingPoolSizeMiB = GetInt(geometry, "StreamingPoolSizeMiB", current.StreamingPoolSizeMiB),
                Tessellation = GetBool(geometry, "Tessellation", current.Tessellation),
                DicingRate = GetFloat(geometry, "DicingRate", current.DicingRate),
                DisplacementScale = GetFloat(geometry, "DisplacementScale", current.DisplacementScale),
                MaxDisplacement = GetFloat(geometry, "MaxDisplacement", current.MaxDisplacement),
                UploadBudgetMs = GetFloat(geometry, "UploadBudgetMs", current.UploadBudgetMs),
                BuildBudgetMs = GetFloat(geometry, "BuildBudgetMs", current.BuildBudgetMs),
                ForcedClusterLevel = GetInt(geometry, "ForcedClusterLevel", current.ForcedClusterLevel),
            };
            renderer.VirtualizedGeometry = settings.Normalized();
        }
        renderer.ShadowIntensity = GetFloat(root, "ShadowIntensity", renderer.ShadowIntensity);
        renderer.ShadowConstantBias = GetFloat(root, "ShadowConstantBias", renderer.ShadowConstantBias);
        renderer.ShadowSlopeBias = GetFloat(root, "ShadowSlopeBias", renderer.ShadowSlopeBias);
        if (TryGetInt(root, "AmbientOcclusionMode", out int aoMode) && Enum.IsDefined((AmbientOcclusionMode)aoMode))
            renderer.AmbientOcclusionMode = (AmbientOcclusionMode)aoMode;
        renderer.ScreenSpaceAoIntensity = GetFloat(root, "ScreenSpaceAoIntensity", renderer.ScreenSpaceAoIntensity);
        renderer.ScreenSpaceAoRadius = GetFloat(root, "ScreenSpaceAoRadius", renderer.ScreenSpaceAoRadius);
        renderer.ScreenSpaceAoSamples = GetInt(root, "ScreenSpaceAoSamples", renderer.ScreenSpaceAoSamples);
        renderer.RayTracedAoIntensity = GetFloat(root, "RayTracedAoIntensity", renderer.RayTracedAoIntensity);
        renderer.RayTracedAoRadius = GetFloat(root, "RayTracedAoRadius", renderer.RayTracedAoRadius);
        renderer.RayTracedAoSamples = GetInt(root, "RayTracedAoSamples", renderer.RayTracedAoSamples);
        if (TryGetInt(root, "GiMode", out int giMode))
            renderer.GiMode = (GlobalIlluminationMode)giMode;
        renderer.ScreenSpaceGIIntensity = GetFloat(root, "ScreenSpaceGiIntensity", renderer.ScreenSpaceGIIntensity);
        renderer.ScreenSpaceGIInterleaved = GetBool(root, "ScreenSpaceGiInterleaved", renderer.ScreenSpaceGIInterleaved);
        renderer.ScreenSpaceGIRadius = GetFloat(root, "ScreenSpaceGiRadius", renderer.ScreenSpaceGIRadius);
        renderer.RayTracingEnabled = GetBool(root, "RayTracingEnabled", renderer.RayTracingEnabled);
        if (TryGetInt(root, "ReflectionMode", out int reflectionMode) && Enum.IsDefined((ReflectionMode)reflectionMode))
            renderer.ReflectionMode = (ReflectionMode)reflectionMode;
        else if (root.TryGetProperty("ScreenSpaceReflectionsEnabled", out _) && GetBool(root, "ScreenSpaceReflectionsEnabled", false))
            renderer.ReflectionMode = ReflectionMode.ScreenSpace;
        else if (GetBool(root, "RayTracingReflectionsEnabled", false))
            renderer.ReflectionMode = ReflectionMode.RayTraced;
        else if (root.TryGetProperty("ScreenSpaceReflectionsEnabled", out _) || root.TryGetProperty("RayTracingReflectionsEnabled", out _))
            renderer.ReflectionMode = ReflectionMode.Off;
        renderer.RayTracingReflectionStrength = GetFloat(root, "RayTracingReflectionStrength", renderer.RayTracingReflectionStrength);
        renderer.RayTracingSamples = GetInt(root, "RayTracingSamples", renderer.RayTracingSamples);
        renderer.RayTracingResolutionScale = GetFloat(root, "RayTracingResolutionScale", renderer.RayTracingResolutionScale);
        renderer.RayTracingRayBias = GetFloat(root, "RayTracingRayBias", renderer.RayTracingRayBias);
        renderer.RayTracingMaxDistance = GetFloat(root, "RayTracingMaxDistance", renderer.RayTracingMaxDistance);
        renderer.RayTracingReflectionRoughnessLimit = GetFloat(root, "RayTracingReflectionRoughnessLimit", renderer.RayTracingReflectionRoughnessLimit);
        renderer.ScreenSpaceReflectionIntensity = GetFloat(root, "ScreenSpaceReflectionIntensity", renderer.ScreenSpaceReflectionIntensity);
        renderer.ScreenSpaceReflectionMaxDistance = GetFloat(root, "ScreenSpaceReflectionMaxDistance", renderer.ScreenSpaceReflectionMaxDistance);
        renderer.ScreenSpaceReflectionThickness = GetFloat(root, "ScreenSpaceReflectionThickness", renderer.ScreenSpaceReflectionThickness);
        renderer.ScreenSpaceReflectionSteps = GetInt(root, "ScreenSpaceReflectionSteps", renderer.ScreenSpaceReflectionSteps);
        renderer.ScreenSpaceReflectionRoughnessLimit = GetFloat(root, "ScreenSpaceReflectionRoughnessLimit", renderer.ScreenSpaceReflectionRoughnessLimit);
        if (TryGetInt(root, "ShadowMode", out int shadowMode))
            renderer.ShadowMode = (ShadowMode)shadowMode;
        if (TryGetInt(root, "RayTracingShadowQuality", out int shadowQuality))
            renderer.RayTracingShadowQuality = (RayTracingQualityPreset)shadowQuality;
        if (TryGetInt(root, "RayTracingReflectionQuality", out int reflectionQuality))
            renderer.RayTracingReflectionQuality = (RayTracingQualityPreset)reflectionQuality;
        if (TryGetInt(root, "RayTracingGiQuality", out int giQuality))
            renderer.RayTracingGiQuality = (RayTracingQualityPreset)giQuality;
        renderer.RayTracingAdaptiveQualityEnabled = GetBool(root, "RayTracingAdaptiveQuality", renderer.RayTracingAdaptiveQualityEnabled);

        if (root.TryGetProperty("Shadows", out JsonElement shadows) && shadows.ValueKind == JsonValueKind.Object)
        {
            CascadedShadowSettings current = renderer.ShadowSettings;
            CascadedShadowSettings settings = new()
            {
                Resolution = GetInt(shadows, "Resolution", current.Resolution),
                Distance = GetFloat(shadows, "Distance", current.Distance),
                SplitLambda = GetFloat(shadows, "SplitLambda", current.SplitLambda),
                BlendFraction = GetFloat(shadows, "BlendFraction", current.BlendFraction),
                FadeFraction = GetFloat(shadows, "FadeFraction", current.FadeFraction),
                Strength = GetFloat(shadows, "Strength", current.Strength),
                ReceiverBias = GetFloat(shadows, "ReceiverBias", current.ReceiverBias),
                NormalBias = GetFloat(shadows, "NormalBias", current.NormalBias),
                AngularRadius = GetFloat(shadows, "AngularRadius", current.AngularRadius),
                FilterRadius = GetFloat(shadows, "FilterRadius", current.FilterRadius),
                Quality = TryGetInt(shadows, "Quality", out int quality) ? (ShadowQuality)quality : current.Quality,
                DebugCascades = GetBool(shadows, "DebugCascades", current.DebugCascades),
            };
            try
            {
                settings.Validate();
                renderer.ShadowSettings = settings;
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
    }

    public static JsonDocument? Load(string projectRoot)
    {
        string? json = VirtualFileSystem.TryReadAllText(ProjectFilePath.Resolve(projectRoot));
        if (json is null)
            return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static float GetFloat(JsonElement element, string name, float fallback) =>
        TryGetFloat(element, name, out float value) ? value : fallback;

    private static int GetInt(JsonElement element, string name, int fallback) =>
        TryGetInt(element, name, out int value) ? value : fallback;

    private static bool GetBool(JsonElement element, string name, bool fallback) =>
        TryGetBool(element, name, out bool value) ? value : fallback;

    private static bool TryGetFloat(JsonElement element, string name, out float value)
    {
        value = default;
        if (!element.TryGetProperty(name, out JsonElement property))
            return false;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetSingle(out float number))
        {
            value = number;
            return true;
        }
        return false;
    }

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = default;
        if (!element.TryGetProperty(name, out JsonElement property))
            return false;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out int number))
        {
            value = number;
            return true;
        }
        return false;
    }

    private static bool TryGetBool(JsonElement element, string name, out bool value)
    {
        value = default;
        if (!element.TryGetProperty(name, out JsonElement property))
            return false;
        if (property.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = property.GetBoolean();
            return true;
        }
        return false;
    }
}
