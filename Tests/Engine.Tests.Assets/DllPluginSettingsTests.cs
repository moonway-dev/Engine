using System.Text.Json;
using Engine.Assets;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class DllPluginSettingsTests
{
    [Fact]
    public void MetadataRoundTripsAndPreservesExistingFields()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string dll = Path.Combine(directory, "plugin.dll");
            string id = Guid.NewGuid().ToString("N");
            File.WriteAllText(dll + ".meta", JsonSerializer.Serialize(new { Guid = id, Version = 7, Extra = new { Value = "kept" } }));
            var settings = new DllPluginSettings { Platforms = ["win-x64"] };
            settings.Save(dll);
            using var metadata = JsonDocument.Parse(File.ReadAllText(dll + ".meta"));
            Assert.Equal(id, metadata.RootElement.GetProperty("Guid").GetString());
            Assert.Equal(7, metadata.RootElement.GetProperty("Version").GetInt32());
            Assert.Equal("kept", metadata.RootElement.GetProperty("Extra").GetProperty("Value").GetString());
            var plugin = metadata.RootElement.GetProperty("Plugin");
            Assert.True(plugin.GetProperty("Enabled").GetBoolean());
            Assert.Equal("win-x64", plugin.GetProperty("Platforms")[0].GetString());
            Assert.False(File.Exists(dll + ".plugin.json"));
            var loaded = DllPluginSettings.Load(dll);
            Assert.True(loaded.Matches("WIN-X64"));
            Assert.False(loaded.Matches("linux-x64"));
            loaded.Enabled = false;
            loaded.Save(dll);
            Assert.False(DllPluginSettings.Load(dll).Matches("win-x64"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LegacySidecarIsIgnoredAndFindUsesMetadata()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string legacy = Path.Combine(directory, "legacy.dll");
            string windows = Path.Combine(directory, "windows.dll");
            string disabled = Path.Combine(directory, "disabled.dll");
            foreach (string dll in new[] { legacy, windows, disabled }) File.WriteAllText(dll, "");
            File.WriteAllText(legacy + ".plugin.json", "{\"Enabled\":false,\"Platforms\":[\"linux-x64\"]}");
            Assert.True(DllPluginSettings.Load(legacy).Matches("win-x64"));
            new DllPluginSettings { Platforms = ["win-x64"] }.Save(windows);
            new DllPluginSettings { Enabled = false }.Save(disabled);
            Assert.Equal(new[] { legacy, windows }, DllPluginSettings.Find(directory, "WIN-X64"));
            Assert.Equal(new[] { legacy }, DllPluginSettings.Find(directory, "linux-x64"));
            Assert.False(File.Exists(windows + ".plugin.json"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
