using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Reflection;
using Engine.Core;
using Engine.Mathematics;
using Engine.Backends.Null;
using Engine.Editor;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class RayTracingSettingsTests
{
    private static string ShaderDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "Samples", "Editor", "Shaders");
            if (File.Exists(Path.Combine(path, "PBR.slang")))
                return path;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Editor shaders were not found.");
    }

    [Theory]
    [InlineData(AntialiasingMode.Off)]
    [InlineData(AntialiasingMode.Taa)]
    [InlineData(AntialiasingMode.Fxaa)]
    [InlineData(AntialiasingMode.Smaa)]
    [InlineData(AntialiasingMode.Msaa)]
    [InlineData(AntialiasingMode.Msaa2x)]
    [InlineData(AntialiasingMode.Msaa8x)]
    [InlineData(AntialiasingMode.Msaa16x)]
    [InlineData(AntialiasingMode.SmaaT2x)]
    public void ProjectSettings_RoundTripAndApplyPreserveAntialiasing(AntialiasingMode mode)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{}");
            Assert.Equal(AntialiasingMode.Taa, ProjectSettings.Load(path).Antialiasing);
            Assert.Equal(SmaaQuality.High, ProjectSettings.Load(path).SmaaQuality);
            new ProjectSettings { Antialiasing = mode, SmaaQuality = SmaaQuality.Ultra }.Save(path);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
            ProjectSettings.Load(path).ApplyTo(renderer);
            ProjectSettings captured = ProjectSettings.FromRenderer(renderer, false);
            Assert.Equal(mode, captured.Antialiasing);
            Assert.Equal(SmaaQuality.Ultra, captured.SmaaQuality);
            if (RendererModule.MsaaSamples(mode) > 1)
                Assert.Equal(AntialiasingMode.Fxaa, renderer.EffectiveAntialiasing);
            if (mode == AntialiasingMode.SmaaT2x)
                Assert.Equal(AntialiasingMode.Smaa, renderer.EffectiveAntialiasing);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0.25f, 1)]
    [InlineData(0.5f, 4)]
    [InlineData(1f, 8)]
    public void ProjectSettings_RoundTripAndApplyPreserveRayTracingSettings(float scale, int samples)
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineRtSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            ProjectSettings settings = new()
            {
                RayTracingEnabled = false,
                GiMode = GlobalIlluminationMode.RayTraced,
                ShadowMode = ShadowMode.RayTraced,
                RayTracingReflectionsEnabled = false,
                RayTracingSamples = samples,
                RayTracingResolutionScale = scale,
                RayTracingRayBias = 0.003f,
                RayTracingMaxDistance = 125f,
                RayTracingReflectionRoughnessLimit = 0.65f,
                ScreenSpaceReflectionsEnabled = true,
                ScreenSpaceReflectionIntensity = 0.75f,
                ScreenSpaceReflectionMaxDistance = 80f,
                ScreenSpaceReflectionThickness = 0.35f,
                ScreenSpaceReflectionSteps = 96,
                ScreenSpaceReflectionRoughnessLimit = 0.7f,
                RayTracingShadowQuality = RayTracingQualityPreset.Low,
                RayTracingReflectionQuality = RayTracingQualityPreset.Ultra,
                RayTracingGiQuality = RayTracingQualityPreset.Medium,
                RayTracingAdaptiveQuality = false,
            };
            settings.Save(path);
            ProjectSettings loaded = ProjectSettings.Load(path);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
            loaded.ApplyTo(renderer);
            Assert.False(renderer.RayTracingEnabled);
            Assert.Equal(GlobalIlluminationMode.RayTraced, renderer.GiMode);
            Assert.Equal(ShadowMode.RayTraced, renderer.ShadowMode);
            Assert.False(renderer.RayTracingReflectionsEnabled);
            Assert.Equal(samples, renderer.RayTracingSamples);
            Assert.Equal(scale, renderer.RayTracingResolutionScale);
            Assert.Equal(0.003f, renderer.RayTracingRayBias);
            Assert.Equal(125f, renderer.RayTracingMaxDistance);
            Assert.Equal(0.65f, renderer.RayTracingReflectionRoughnessLimit);
            Assert.True(renderer.ScreenSpaceReflectionsEnabled);
            Assert.Equal(0.75f, renderer.ScreenSpaceReflectionIntensity);
            Assert.Equal(80f, renderer.ScreenSpaceReflectionMaxDistance);
            Assert.Equal(0.35f, renderer.ScreenSpaceReflectionThickness);
            Assert.Equal(96, renderer.ScreenSpaceReflectionSteps);
            Assert.Equal(0.7f, renderer.ScreenSpaceReflectionRoughnessLimit);
            Assert.Equal(RayTracingQualityPreset.Low, renderer.RayTracingShadowQuality);
            Assert.Equal(RayTracingQualityPreset.Ultra, renderer.RayTracingReflectionQuality);
            Assert.Equal(RayTracingQualityPreset.Medium, renderer.RayTracingGiQuality);
            Assert.False(renderer.RayTracingAdaptiveQualityEnabled);
            renderer.RayTracingEnabled = true;
            renderer.GiMode = GlobalIlluminationMode.ScreenSpace;
            renderer.ShadowMode = ShadowMode.Off;
            renderer.RayTracingShadowQuality = RayTracingQualityPreset.Medium;
            renderer.RayTracingAdaptiveQualityEnabled = true;
            ProjectSettings captured = ProjectSettings.FromRenderer(renderer, false);
            Assert.True(captured.RayTracingEnabled);
            Assert.Equal(GlobalIlluminationMode.ScreenSpace, captured.GiMode);
            Assert.Equal(ShadowMode.Off, captured.ShadowMode);
            Assert.Equal(scale, captured.RayTracingResolutionScale);
            Assert.Equal(samples, captured.RayTracingSamples);
            Assert.Equal(RayTracingQualityPreset.Medium, captured.RayTracingShadowQuality);
            Assert.Equal(RayTracingQualityPreset.Ultra, captured.RayTracingReflectionQuality);
            Assert.True(captured.ScreenSpaceReflectionsEnabled);
            Assert.Equal(0.75f, captured.ScreenSpaceReflectionIntensity);
            Assert.Equal(80f, captured.ScreenSpaceReflectionMaxDistance);
            Assert.Equal(0.35f, captured.ScreenSpaceReflectionThickness);
            Assert.Equal(96, captured.ScreenSpaceReflectionSteps);
            Assert.Equal(0.7f, captured.ScreenSpaceReflectionRoughnessLimit);
            Assert.Equal(RayTracingQualityPreset.Medium, captured.RayTracingGiQuality);
            Assert.True(captured.RayTracingAdaptiveQuality);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(ReflectionMode.Off)]
    [InlineData(ReflectionMode.ScreenSpace)]
    [InlineData(ReflectionMode.RayTraced)]
    public void ProjectSettings_ReflectionModeIsExclusiveAndRoundTrips(ReflectionMode mode)
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineReflectionSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            ProjectSettings settings = new() { ReflectionMode = mode };
            settings.Save(path);
            ProjectSettings loaded = ProjectSettings.Load(path);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
            loaded.ApplyTo(renderer);
            Assert.Equal(mode, renderer.ReflectionMode);
            Assert.Equal(mode == ReflectionMode.RayTraced, renderer.RayTracingReflectionsEnabled);
            Assert.Equal(mode == ReflectionMode.ScreenSpace, renderer.ScreenSpaceReflectionsEnabled);
            renderer.ScreenSpaceReflectionsEnabled = true;
            Assert.Equal(ReflectionMode.ScreenSpace, renderer.ReflectionMode);
            Assert.False(renderer.RayTracingReflectionsEnabled);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ProjectSettings_MigratesLegacyReflectionSwitchesToOneMode()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineReflectionSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, """
                {
                  "RayTracingReflectionsEnabled": true,
                  "ScreenSpaceReflectionsEnabled": true
                }
                """);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(ReflectionMode.RayTraced, loaded.ReflectionMode);
            Assert.True(loaded.RayTracingReflectionsEnabled);
            Assert.False(loaded.ScreenSpaceReflectionsEnabled);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(AmbientOcclusionMode.Off)]
    [InlineData(AmbientOcclusionMode.ScreenSpace)]
    [InlineData(AmbientOcclusionMode.RayTraced)]
    public void ProjectSettings_AmbientOcclusionModeRoundTripsAndApplies(AmbientOcclusionMode mode)
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineAoSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            ProjectSettings settings = new()
            {
                AmbientOcclusionMode = mode,
                ScreenSpaceAoIntensity = 1.25f,
                ScreenSpaceAoRadius = 1.75f,
                ScreenSpaceAoSamples = 24,
                RayTracedAoIntensity = 0.8f,
                RayTracedAoRadius = 2.5f,
                RayTracedAoSamples = 4,
            };
            settings.Save(path);
            ProjectSettings loaded = ProjectSettings.Load(path);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
            loaded.ApplyTo(renderer);
            Assert.Equal(mode, renderer.AmbientOcclusionMode);
            Assert.Equal(1.25f, renderer.ScreenSpaceAoIntensity);
            Assert.Equal(1.75f, renderer.ScreenSpaceAoRadius);
            Assert.Equal(24, renderer.ScreenSpaceAoSamples);
            Assert.Equal(0.8f, renderer.RayTracedAoIntensity);
            Assert.Equal(2.5f, renderer.RayTracedAoRadius);
            Assert.Equal(4, renderer.RayTracedAoSamples);
            ProjectSettings captured = ProjectSettings.FromRenderer(renderer, false);
            Assert.Equal(mode, captured.AmbientOcclusionMode);
            Assert.Equal(1.25f, captured.ScreenSpaceAoIntensity);
            Assert.Equal(4, captured.RayTracedAoSamples);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ProjectSettings_MigratesLegacyBooleanFields()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineRtSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, """
                {
                  "Exposure": 1.2,
                  "RayTracingEnabled": true,
                  "RayTracingShadowsEnabled": true,
                  "RayTracingGiEnabled": false,
                  "ScreenSpaceGiEnabled": false,
                  "RayTracingSamples": 2,
                  "VSync": true
                }
                """);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(ShadowMode.RayTraced, loaded.ShadowMode);
            Assert.Equal(GlobalIlluminationMode.Off, loaded.GiMode);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ProjectSettings_IgnoresRetiredLevelOfDetailKeys()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineGeometrySettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, """
                {
                  "SettingsVersion": 2,
                  "Exposure": 0.8,
                  "LodPixelBudget": 24,
                  "LodBias": 1.25,
                  "LodMaxDistance": 900,
                  "LodCrossFadeDuration": 0.25,
                  "LodUploadBudgetMs": 2,
                  "LodGeometryBudgetMs": 2,
                  "LodMaxLevels": 5,
                  "LodChainRatio": 0.5,
                  "LodChainMinTriangles": 384,
                  "LodChainMemoryBudgetMiB": 1536,
                  "VSync": true
                }
                """);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(0.8f, loaded.Exposure);
            Assert.Equal(ProjectSettings.CurrentVersion, loaded.SettingsVersion);
            Assert.Equal(VirtualizedGeometrySettings.Default, loaded.VirtualizedGeometry);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(0.01f, 64)]
    [InlineData(0.01f, 1024)]
    [InlineData(64f, 64)]
    [InlineData(64f, 1024)]
    public void ProjectSettings_ClampsVirtualizedGeometryReadFromDisk(float pixelsPerEdge, int poolSize)
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineGeometrySettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, $$"""
                {
                  "Exposure": 1.2,
                  "VirtualizedGeometry": {
                    "Enabled": true,
                    "Preset": 1,
                    "MaxPixelsPerEdge": {{pixelsPerEdge.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
                    "StreamingPoolSizeMiB": {{poolSize}},
                    "TrianglesPerCluster": 4096
                  },
                  "VSync": true
                }
                """);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(ProjectSettings.CurrentVersion, loaded.SettingsVersion);
            Assert.Equal(1.2f, loaded.Exposure);
            Assert.Equal(VirtualizedGeometryPreset.Medium, loaded.VirtualizedGeometry.Preset);
            Assert.InRange(loaded.VirtualizedGeometry.MaxPixelsPerEdge,
                VirtualizedGeometrySettings.MinimumPixelsPerEdge, VirtualizedGeometrySettings.MaximumPixelsPerEdge);
            Assert.InRange(loaded.VirtualizedGeometry.StreamingPoolSizeMiB,
                VirtualizedGeometrySettings.MinimumStreamingPoolMiB, VirtualizedGeometrySettings.MaximumStreamingPoolMiB);
            Assert.InRange(loaded.VirtualizedGeometry.TrianglesPerCluster,
                VirtualizedGeometrySettings.MinimumTrianglesPerCluster, VirtualizedGeometrySettings.MaximumTrianglesPerCluster);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ProjectSettings_KeepsSavedVirtualizedGeometry()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineGeometrySettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            VirtualizedGeometrySettings geometry = VirtualizedGeometrySettings.ForPreset(VirtualizedGeometryPreset.Ultra) with
            {
                Preset = VirtualizedGeometryPreset.Custom,
                MaxPixelsPerEdge = 0.75f,
                TrianglesPerCluster = 64,
                ProxyTrianglePercent = 25f,
                StreamingPoolSizeMiB = 4096,
                Tessellation = true,
                DicingRate = 2.5f,
                ForcedClusterLevel = 3,
            };
            new ProjectSettings { VirtualizedGeometry = geometry }.Save(path);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(geometry, loaded.VirtualizedGeometry);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ProjectSettings_AppliesVirtualizedGeometryToRenderer()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineGeometrySettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            new ProjectSettings
            {
                VirtualizedGeometry = VirtualizedGeometrySettings.ForPreset(VirtualizedGeometryPreset.Low) with
                {
                    Tessellation = true,
                    DicingRate = 1.75f,
                    BuildBudgetMs = 4f,
                },
            }.Save(path);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
            ProjectSettings loaded = ProjectSettings.Load(path);
            loaded.ApplyTo(renderer);
            Assert.Equal(VirtualizedGeometryPreset.Low, renderer.VirtualizedGeometry.Preset);
            Assert.Equal(4f, renderer.VirtualizedGeometry.MaxPixelsPerEdge);
            Assert.Equal(256, renderer.VirtualizedGeometry.StreamingPoolSizeMiB);
            Assert.True(renderer.VirtualizedGeometry.Tessellation);
            Assert.Equal(1.75f, renderer.VirtualizedGeometry.DicingRate);
            ProjectSettings captured = ProjectSettings.FromRenderer(renderer, false);
            Assert.Equal(loaded.VirtualizedGeometry, captured.VirtualizedGeometry);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, true, RayTracingQualityPreset.Low)]
    [InlineData(true, true, RayTracingQualityPreset.Medium)]
    [InlineData(false, true, RayTracingQualityPreset.Ultra)]
    [InlineData(true, false, RayTracingQualityPreset.Low)]
    public void ShadowQuality_PreservesConfiguredTraceExtent(bool gameView, bool adaptive, RayTracingQualityPreset preset)
    {
        using NullDevice device = new();
        using RenderGraph graph = new(device, new LoggerFactory(new MemoryLogSink()).CreateLogger("RT shadows"));
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory())
        {
            RayTracingAdaptiveQualityEnabled = adaptive,
            RayTracingShadowQuality = preset,
            RayTracingResolutionScale = 0.5f,
        };
        Size2D allocated = gameView ? new(960, 540) : new(799, 451);
        RenderGraphResource visibility = graph.DeclareTransientTexture("RT visibility", new TextureDescription { Extent = allocated, Format = TextureFormat.R16G16B16A16Float });
        string field = gameView ? "_gameRtVisibility" : "_rtVisibility";
        typeof(RendererModule).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, visibility);
        Size2D extent = (Size2D)typeof(RendererModule).GetMethod("RayTracingLogicalExtent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, [gameView, RayTracingQualityEffect.Shadows])!;
        Assert.Equal(allocated, extent);
        var quality = renderer.GetRayTracingQuality(gameView ? RayTracingQualityCamera.Game : RayTracingQualityCamera.Scene, RayTracingQualityEffect.Shadows);
        Assert.Equal(1f, quality.Profile.ResolutionScale);
        Assert.Equal(RayTracingQualityProfile.FromStage(quality.Stage).Samples, quality.Profile.Samples);
    }

    [Theory]
    [InlineData(false, RayTracingQualityEffect.Reflections, RayTracingQualityPreset.Low, 400, 225)]
    [InlineData(true, RayTracingQualityEffect.Reflections, RayTracingQualityPreset.Medium, 400, 225)]
    [InlineData(false, RayTracingQualityEffect.Gi, RayTracingQualityPreset.High, 1200, 675)]
    [InlineData(true, RayTracingQualityEffect.Gi, RayTracingQualityPreset.Ultra, 800, 450)]
    public void LogicalExtent_UsesEachViewAndEffectPreset(bool gameView, RayTracingQualityEffect effect, RayTracingQualityPreset preset, int width, int height)
    {
        using NullDevice device = new();
        using RenderGraph graph = new(device, new LoggerFactory(new MemoryLogSink()).CreateLogger("RT quality"));
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        renderer.RayTracingAdaptiveQualityEnabled = false;
        renderer.RayTracingReflectionQuality = preset;
        renderer.RayTracingGiQuality = preset;
        string fieldName = effect == RayTracingQualityEffect.Reflections ? "RtRawReflection" : "GiTarget";
        fieldName = gameView ? "_game" + fieldName : "_" + char.ToLowerInvariant(fieldName[0]) + fieldName[1..];
        Size2D allocated = gameView ? new(800, 450) : new(1600, 900);
        RenderGraphResource resource = graph.DeclareTransientTexture("RT output", new TextureDescription { Extent = allocated, Format = TextureFormat.R16G16B16A16Float });
        typeof(RendererModule).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, resource);
        Size2D extent = (Size2D)typeof(RendererModule).GetMethod("RayTracingLogicalExtent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, [gameView, effect])!;
        Assert.Equal(new Size2D(width, height), extent);
        Assert.Equal(allocated, resource.Description.Extent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SceneSync_DoesNotResolveUnassignedMeshRenderers(string emptyKey)
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        Engine.Scene.Scene scene = new("Unassigned Mesh");
        MeshRenderer component = scene.CreateObject().AddComponent<MeshRenderer>();
        component.ResourceKey = emptyKey;
        component.PartId = "stale-part";
        List<string> requests = [];
        renderer.MeshRequestResolver = key => { requests.Add(key); return null; };
        renderer.ModelPartRequestResolver = (key, _) => { requests.Add(key); return null; };
        renderer.AttachScene(scene);
        MethodInfo sync = typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!;

        sync.Invoke(renderer, null);
        Assert.Empty(requests);
        Assert.Equal(0, renderer.LoadingMeshCount);
        Assert.Equal(0, renderer.FailedMeshCount);

        component.ResourceKey = "Models/Primitives/unit_box.obj";
        sync.Invoke(renderer, null);
        Assert.Equal(component.ResourceKey, Assert.Single(requests));
        Assert.Equal(1, renderer.LoadingMeshCount);
    }

    [Fact]
    public void SceneSyncRequestsAllMeshPartsOnAnObjectAndHonorsTheirPlacement()
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        Engine.Scene.Scene scene = new("Multiple Mesh Parts");
        GameObject owner = scene.CreateObject("Owner");
        GameObject geometry = scene.CreateObject("Geometry", owner);
        MeshRenderer first = owner.AddComponent<MeshRenderer>();
        first.ResourceKey = "door.fbx";
        first.PartId = "frame";
        MeshRenderer second = owner.AddComponent<MeshRenderer>();
        second.ResourceKey = first.ResourceKey;
        second.PartId = "glass";
        second.MeshTransform = geometry.Id;
        List<string> requests = [];
        renderer.ModelPartRequestResolver = (_, part) => { requests.Add(part); return null; };
        renderer.AttachScene(scene);
        MethodInfo sync = typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!;

        sync.Invoke(renderer, null);
        Assert.Equal(new[] { "frame", "glass" }, requests);
        requests.Clear();
        geometry.Active = false;
        sync.Invoke(renderer, null);
        Assert.Equal("frame", Assert.Single(requests));
    }

    [Fact]
    public void SceneSync_ResolvesSharedMaterialsAndTextureRevisionsOncePerFrame()
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        AssetReference asset = new("guid:0123456789abcdef0123456789abcdef");
        AssetReference texture = new("guid:fedcba9876543210fedcba9876543210");
        MaterialProperties properties = new() { AlbedoTexture = texture, HeightTexture = texture, Roughness = 0.4f };
        int materialCalls = 0;
        int textureCalls = 0;
        renderer.MaterialResolver = _ => { materialCalls++; return new(properties, 1); };
        renderer.TextureRevisionResolver = (_, _) => { textureCalls++; return 1; };
        MethodInfo sync = typeof(RendererModule).GetMethod("SyncMaterial", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MeshRenderer first = new() { MaterialAsset = asset };
        MeshRenderer second = new() { MaterialAsset = asset };
        System.Collections.IDictionary states = (System.Collections.IDictionary)typeof(RendererModule)
            .GetField("_sceneMaterialStates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
        Type revisionsType = typeof(RendererModule).GetNestedType("TextureRevisions", BindingFlags.NonPublic)!;
        Type stateType = typeof(RendererModule).GetNestedType("SceneMaterialState", BindingFlags.NonPublic)!;
        object revisions = Activator.CreateInstance(revisionsType, [1L, 0L, 0L, 0L, 0L, 0L, 1L])!;
        states[(first, 0)] = Activator.CreateInstance(stateType, [properties, 1L, revisions]);
        states[(second, 0)] = Activator.CreateInstance(stateType, [properties, 1L, revisions]);
        Material material = new();
        AssetReference partAsset = asset;
        sync.Invoke(renderer, [first, 0, material, properties, partAsset, false]);
        sync.Invoke(renderer, [second, 0, material, properties, partAsset, false]);
        Assert.Equal(1, materialCalls);
        Assert.Equal(2, textureCalls);
        typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, null);
        sync.Invoke(renderer, [second, 0, material, properties, partAsset, false]);
        Assert.Equal(2, materialCalls);
        Assert.Equal(4, textureCalls);
    }

    [Fact]
    public void RendererGiAndShadowModesValidateInput()
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.GiMode = (GlobalIlluminationMode)42);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.ShadowMode = (ShadowMode)42);
    }

    [Fact]
    public void RayTracingSettings_RejectInvalidDispatchParameters()
    {
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), ShaderDirectory());
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingSamples = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingSamples = 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingResolutionScale = float.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingResolutionScale = 0f);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingResolutionScale = 2f);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingRayBias = -1f);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingMaxDistance = float.PositiveInfinity);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RayTracingReflectionRoughnessLimit = 0f);
    }

    [Fact]
    public void ProjectSettings_LoadLegacyFileUsesDefaultQualityPresets()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineRtSettings", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "Project.project");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, """
                {
                  "Exposure": 1,
                  "RayTracingEnabled": true,
                  "RayTracingSamples": 2,
                  "VSync": true
                }
                """);
            ProjectSettings loaded = ProjectSettings.Load(path);
            Assert.Equal(RayTracingQualityPreset.High, loaded.RayTracingShadowQuality);
            Assert.Equal(RayTracingQualityPreset.High, loaded.RayTracingReflectionQuality);
            Assert.Equal(RayTracingQualityPreset.High, loaded.RayTracingGiQuality);
            Assert.True(loaded.RayTracingAdaptiveQuality);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}
