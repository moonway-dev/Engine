using System.Text;
using Engine.Editor.Build;
using Engine.Editor.Models;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class NativeUiBuildTests
{
    [Fact]
    public void NativeViewsExpandIncludesAndGenerateFactoriesOnlyForDocuments()
    {
        DirectoryInfo output = Directory.CreateTempSubdirectory();
        try
        {
            Dictionary<string, byte[]> entries = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Ui/Menu.xaml"] = Encoding.UTF8.GetBytes("""
                    <Grid xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                        <?include Ui/Controls.xaml?>
                    </Grid>
                    """),
                ["Ui/Controls.xaml"] = Encoding.UTF8.GetBytes("""<TextBlock x:Name="Title" Text="Settings"/>"""),
            };
            Assert.Equal(1, NativeAotUiDocuments.Generate(entries, output.FullName));
            string xaml = File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(output.FullName, "Ui"), "*.xaml")));
            Assert.Contains("x:Class=\"EngineGenerated.PlayerUi0\"", xaml);
            Assert.Contains("Text=\"Settings\"", xaml);
            Assert.DoesNotContain("<?include", xaml);
            Assert.Contains("CompiledUiDocuments.Register(\"Ui/Menu.xaml\"", File.ReadAllText(Path.Combine(output.FullName, "GameUi.g.cs")));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProjectBrowserRecognizesPanelSettings()
    {
        Assert.Equal(AssetKind.PanelSettings, ProjectBrowserModel.Classify("Ui/HUD.PANEL"));
    }
}
