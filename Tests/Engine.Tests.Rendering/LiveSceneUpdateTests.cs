using System.Reflection;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class LiveSceneUpdateTests
{
    [Fact]
    public void SkyAndCloudSettingsPublishChangesOnlyWhenValuesChange()
    {
        Scene.Scene scene = new();
        Vector4 sky = new(0.2f, 0.3f, 0.4f, 1f);
        Vector3 sun = new(1f, 0f, 0f);
        scene.SkyColor = sky;
        scene.SkyboxMode = SkyboxMode.Procedural;
        scene.SunDirection = sun;
        scene.CloudsEnabled = true;
        scene.CloudPreset = CloudPresets.Names[^1];
        scene.CloudCoverage = 0.7f;
        scene.CloudDensity = 0.8f;
        scene.CloudWindSpeed = 0.9f;

        Assert.Equal(8, scene.ChangeVersion);
        Assert.All(scene.ChangesSince(0), change => Assert.Equal(SceneChangeKind.ComponentChanged, change.Kind));

        long version = scene.ChangeVersion;
        scene.SkyColor = sky;
        scene.SkyboxMode = SkyboxMode.Procedural;
        scene.SunDirection = sun;
        scene.CloudsEnabled = true;
        scene.CloudPreset = CloudPresets.Names[^1];
        scene.CloudCoverage = 0.7f;
        scene.CloudDensity = 0.8f;
        scene.CloudWindSpeed = 0.9f;

        Assert.Equal(version, scene.ChangeVersion);
    }

    [Fact]
    public void SyncSceneAppliesLiveSkyAndCloudChangesWithoutReattaching()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Samples", "Editor", "Shaders", "PBR.slang")))
            directory = directory.Parent;
        string shaderDirectory = Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Editor shaders not found."), "Samples", "Editor", "Shaders");
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), shaderDirectory);
        Scene.Scene scene = new();
        renderer.AttachScene(scene);
        InvokeSyncScene(renderer);

        Vector4 sky = new(0.15f, 0.25f, 0.35f, 1f);
        scene.SkyboxMode = SkyboxMode.Procedural;
        scene.CloudsEnabled = true;
        scene.SkyColor = sky;
        InvokeSyncScene(renderer);

        Assert.Equal(SkyboxMode.Procedural, GetField<SkyboxMode>(renderer, "_skyboxMode"));
        Assert.Equal(sky, renderer.SkyColor);
        Assert.True(renderer.CloudsEnabled);
    }

    private static void InvokeSyncScene(RendererModule renderer)
    {
        MethodInfo method = typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(renderer, null);
    }

    private static T GetField<T>(RendererModule renderer, string name) =>
        (T)typeof(RendererModule).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
}
