using System.Text.Json;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Editor;
using Engine.Player;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TemporalProjectSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "engine-temporal-settings", Guid.NewGuid().ToString("N"));

    [Fact]
    public void EditorCopiesAndPlayerLoadPreserveTheRequest()
    {
        TemporalSettings requested = new(TemporalUpscaler.Dlss, TemporalQuality.NativeAA, FrameGenerationMode.DlssDynamic, true);
        string path = ProjectFilePath.Default(_root);
        new ProjectSettings { Temporal = requested }.Save(path);
        File.WriteAllText(Path.Combine(_root, "PBR.slang"), string.Empty);

        ProjectSettings clone = ProjectSettings.Load(path).Clone();
        ProjectSettings copied = new();
        copied.CopyFrom(clone);
        Assert.Equal(requested, clone.Temporal);
        Assert.Equal(requested, copied.Temporal);

        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), _root);
        copied.ApplyTo(renderer);
        ProjectSettings snapshot = ProjectSettings.FromRenderer(renderer, copied.VSync);
        Assert.Equal(requested, snapshot.Temporal);
        snapshot.Save(path);

        using JsonDocument? playerSettings = PlayerSettingsApplier.Load(_root);
        Assert.NotNull(playerSettings);
        Assert.Equal(requested, PlayerSettingsApplier.ReadTemporal(playerSettings.RootElement));
        RendererModule playerRenderer = new(new RhiModule(new NullRHIFactory()), _root);
        PlayerSettingsApplier.Apply(playerRenderer, playerSettings.RootElement);
        Assert.Equal(requested, playerRenderer.TemporalSettings);
    }

    [Theory]
    [InlineData("""{"SettingsVersion":2}""")]
    [InlineData("""{"Temporal":{"Upscaler":123,"Quality":-1,"FrameGeneration":456}}""")]
    public void MissingAndUnknownTemporalOptionsFallBackToNative(string json)
    {
        Directory.CreateDirectory(_root);
        string path = ProjectFilePath.Default(_root);
        File.WriteAllText(path, json);
        TemporalSettings expected = new(TemporalUpscaler.Native, TemporalQuality.Quality, FrameGenerationMode.Off, false);

        Assert.Equal(expected, ProjectSettings.Load(path).Temporal);
        using JsonDocument? playerSettings = PlayerSettingsApplier.Load(_root);
        Assert.NotNull(playerSettings);
        Assert.Equal(expected, PlayerSettingsApplier.ReadTemporal(playerSettings.RootElement));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
