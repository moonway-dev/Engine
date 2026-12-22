using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class PostProcessEffectTests
{
    public PostProcessEffectTests() =>
        Engine.Scene.ComponentRegistry.RegisterGlobal(() => new PostProcessStack());

    [Fact]
    public void Serialize_RoundTripsStackAndParameters()
    {
        Engine.Scene.Scene scene = new("Post fx");
        GameObject cameraObject = scene.CreateObject("Camera");
        PostProcessStack stack = cameraObject.AddComponent<PostProcessStack>();
        PostProcessStep vignette = new()
        {
            Shader = "Shaders/Vignette.slang",
            Stage = PostProcessStage.AfterUI,
            Order = 12,
        };
        vignette.Values.Set("Intensity", [0.75f]);
        vignette.Values.Set("Tint", [1f, 0.5f, 0.25f, 1f]);
        stack.Steps.Add(vignette);
        stack.Steps.Add(new PostProcessStep { Shader = "Shaders/FilmGrain.slang", Order = 3, Enabled = false });

        Engine.Scene.Scene loaded = Engine.Scene.SceneManager.FromJson(scene.ToJson());
        PostProcessStack restored = Assert.Single(loaded.EnumerateHierarchy()
            .Select(gameObject => gameObject.GetComponent<PostProcessStack>())
            .OfType<PostProcessStack>());

        Assert.Equal(2, restored.Steps.Count);
        PostProcessStep restoredVignette = restored.Steps[0];
        Assert.Equal("Shaders/Vignette.slang", restoredVignette.Shader);
        Assert.Equal(PostProcessStage.AfterUI, restoredVignette.Stage);
        Assert.Equal(12, restoredVignette.Order);
        Assert.Equal(0.75f, restoredVignette.Values.Get("Intensity")[0], 5);
        float[] tint = restoredVignette.Values.Get("Tint");
        Assert.Equal(4, tint.Length);
        Assert.Equal(0.25f, tint[2], 5);
        Assert.False(restored.Steps[1].Enabled);
    }

    [Fact]
    public void ValuesFallBackToDefaultsWhenMissing()
    {
        ShaderParameterValues values = new();
        float[] resolved = values.Get("Strength", [0.4f]);

        Assert.Single(resolved);
        Assert.Equal(0.4f, resolved[0], 5);
        values.Set("Strength", [0.9f]);
        Assert.Equal(0.9f, values.Get("Strength", [0.4f])[0], 5);
    }

    [Fact]
    public void StepCloneIsIndependent()
    {
        PostProcessStep step = new() { Shader = "Shaders/Vignette.slang" };
        step.Values.Set("Intensity", [0.25f]);
        PostProcessStep clone = step.Clone();
        clone.Shader = "Shaders/Other.slang";
        clone.Values.Set("Intensity", [0.9f]);

        Assert.Equal("Shaders/Vignette.slang", step.Shader);
        Assert.Equal(0.25f, step.Values.Get("Intensity")[0], 5);
    }

    [Fact]
    public void ResolvesProjectRelativeShaderPath()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-postfx", Guid.NewGuid().ToString("N"));
        string shaders = Path.Combine(root, "Shaders");
        Directory.CreateDirectory(shaders);
        string shader = Path.Combine(shaders, "Test.slang");
        File.WriteAllText(shader, "//#param float Value = 1");
        try
        {
            string? resolved = PostProcessStack.ResolveShaderPath(root, "Shaders/Test.slang");
            Assert.NotNull(resolved);
            Assert.Equal(Path.GetFullPath(shader), resolved);
            Assert.Null(PostProcessStack.ResolveShaderPath(root, "Shaders/Missing.slang"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolvesArbitraryNestedShaderAndLegacyFallbackWhileRejectingServicePaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-postfx", Guid.NewGuid().ToString("N"));
        string nested = Path.Combine(root, "Arbitrary", "Deep", "Nested.slang");
        string legacy = Path.Combine(root, "Shaders", "Legacy.slang");
        string blocked = Path.Combine(root, "Cache", "Blocked.slang");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
        File.WriteAllText(nested, "//#postprocess");
        File.WriteAllText(legacy, "//#postprocess");
        File.WriteAllText(blocked, "//#postprocess");
        try
        {
            Assert.Equal(Path.GetFullPath(nested), PostProcessStack.ResolveShaderPath(root, "Arbitrary/Deep/Nested.slang"));
            Assert.Equal(Path.GetFullPath(legacy), PostProcessStack.ResolveShaderPath(root, "Legacy.slang"));
            Assert.Null(PostProcessStack.ResolveShaderPath(root, "Cache/Blocked.slang"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveShaderPathRejectsEmptyValue() =>
        Assert.Null(PostProcessStack.ResolveShaderPath(Path.GetTempPath(), string.Empty));
}
