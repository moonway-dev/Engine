using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public sealed class SimpleVehicleMenuTests
{
    [AvaloniaFact]
    public void MenuLoadsWithNavigationAndSettings()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        string projectRoot = Path.Combine(directory.FullName, "Projects", "SimpleVehicle");
        using AvaloniaUiSystem system = new(projectRoot);
        system.SetSize(1280, 720);
        AvaloniaUiView view = system.CreateView("Ui/Menu.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, projectRoot);
        system.Pump();

        Assert.True(backend.IsVisible("MenuBackground"));
        Assert.False(backend.IsVisible("SettingsLayer"));
        Assert.True(backend.HasElement("HostServerSelection"));
        Assert.True(backend.HasElement("ServerAddress"));
        Assert.True(backend.HasElement("ExitSelection"));
        Assert.True(backend.HasElement("SettingsPanel"));
        Assert.True(backend.HasElement("ActiveCategory"));
        Assert.True(backend.HasElement("InputBindings"));
        Assert.Equal("127.0.0.1", backend.GetText("ServerAddress"));
        string?[] labels = view.Root.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
        Assert.Contains("HOST SERVER", labels);
        Assert.Contains("CONNECT TO SERVER", labels);
        Assert.Contains("SETTINGS", labels);

        backend.SetVisible("SettingsLayer", true);
        backend.SetOpacity("SettingsLayer", 1f);
        system.Pump();
        Assert.True(backend.IsVisible("SettingsLayer"));
        Assert.True(backend.HasElement("DetailText"));
    }
}
