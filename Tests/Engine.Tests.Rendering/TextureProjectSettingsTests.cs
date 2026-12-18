using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Editor;
using Engine.Rendering;
using Engine.Player;
using System.Text.Json;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TextureProjectSettingsTests
{
    [Fact]
    public void TextureSettingsRoundTripCopyApplyAndSnapshot()
    {
        string root = Path.Combine(Path.GetTempPath(), "texture-settings", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "test.project");
            new ProjectSettings { TextureMemoryBudgetMiB = 768, TextureTwoChannelNormals = true }.Save(path);
            ProjectSettings settings = ProjectSettings.Load(path).Clone();
            ProjectSettings copy = new(); copy.CopyFrom(settings);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root);
            File.WriteAllText(Path.Combine(root, "PBR.slang"), string.Empty);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), root);
            copy.ApplyTo(renderer, assets);
            Assert.Equal(768L * 1024 * 1024, assets.TextureMemoryBudgetBytes);
            Assert.Equal(768, assets.ConfiguredTextureMemoryBudgetMiB);
            Assert.True(assets.TextureTwoChannelNormals);
            ProjectSettings snapshot = ProjectSettings.FromRenderer(renderer, true, assets);
            Assert.Equal(768, snapshot.TextureMemoryBudgetMiB);
            Assert.True(snapshot.TextureTwoChannelNormals);
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            using NullDevice playerDevice = new();
            using AssetDatabase playerAssets = new(playerDevice, root);
            PlayerSettingsApplier.ApplyTextures(playerAssets, document.RootElement);
            Assert.Equal(assets.TextureMemoryBudgetBytes, playerAssets.TextureMemoryBudgetBytes);
            Assert.Equal(768, playerAssets.ConfiguredTextureMemoryBudgetMiB);
            Assert.Equal(assets.TextureTwoChannelNormals, playerAssets.TextureTwoChannelNormals);

            assets.ApplyTextureSettings(0, false);
            ProjectSettings automaticSnapshot = ProjectSettings.FromRenderer(renderer, true, assets);
            Assert.Equal(0, automaticSnapshot.TextureMemoryBudgetMiB);
            string automaticPath = Path.Combine(root, "automatic.project");
            automaticSnapshot.Save(automaticPath);
            using JsonDocument automaticDocument = JsonDocument.Parse(File.ReadAllText(automaticPath));
            PlayerSettingsApplier.ApplyTextures(playerAssets, automaticDocument.RootElement);
            Assert.Equal(0, playerAssets.ConfiguredTextureMemoryBudgetMiB);

            int fallbackBudgetMiB = checked((int)(assets.RecommendedTextureMemoryBudgetBytes / (1024 * 1024)));
            assets.ApplyTextureSettings(fallbackBudgetMiB, false);
            ProjectSettings manualFallbackSnapshot = ProjectSettings.FromRenderer(renderer, true, assets);
            Assert.Equal(fallbackBudgetMiB, manualFallbackSnapshot.TextureMemoryBudgetMiB);
            string manualFallbackPath = Path.Combine(root, "manual-fallback.project");
            manualFallbackSnapshot.Save(manualFallbackPath);
            using JsonDocument manualFallbackDocument = JsonDocument.Parse(File.ReadAllText(manualFallbackPath));
            PlayerSettingsApplier.ApplyTextures(playerAssets, manualFallbackDocument.RootElement);
            Assert.Equal(fallbackBudgetMiB, playerAssets.ConfiguredTextureMemoryBudgetMiB);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(0UL, 1024L)]
    [InlineData(2147483648UL, 1024L)]
    [InlineData(4294967296UL, 2048L)]
    [InlineData(8589934592UL, 4096L)]
    [InlineData(25769803776UL, 12288L)]
    public void AutomaticBudgetReservesRoomForOtherGpuResources(ulong memory, long expectedMiB)
    {
        Assert.Equal(expectedMiB * 1024 * 1024, TextureMemoryBudget.RecommendedLimit(memory));
    }
}
