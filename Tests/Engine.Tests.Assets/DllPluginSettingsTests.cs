using Engine.Assets;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class DllPluginSettingsTests
{
    [Fact]
    public void SidecarRoundTripsAndFiltersPlatforms()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string dll = Path.Combine(directory, "plugin.dll");
            var defaults = DllPluginSettings.Load(dll);
            Assert.True(defaults.Matches("linux-x64"));
            var settings = new DllPluginSettings { Platforms = ["win-x64"] };
            settings.Save(dll);
            Assert.True(File.Exists(dll + ".plugin.json"));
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
}
