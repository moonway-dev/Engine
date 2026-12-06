using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public sealed class SimpleVehicleHudTests
{
    [AvaloniaTheory]
    [InlineData(1280u, 720u, 1.25d)]
    [InlineData(600u, 460u, 568d / 960d)]
    public void SettingsPanelFitsViewportAndKeepsHudSeparate(uint width, uint height, double scale)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        string projectRoot = Path.Combine(directory!.FullName, "Projects", "SimpleVehicle");
        using AvaloniaUiSystem system = new(projectRoot);
        system.SetSize(width, height);
        AvaloniaUiView view = system.CreateView("Ui/HUD.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, projectRoot);

        Assert.True(backend.IsVisible("GameplayHud"));
        Assert.False(backend.IsVisible("SettingsLayer"));
        Assert.True(backend.HasElement("ActiveCategory"));
        Assert.True(backend.HasElement("DetailText"));
        Assert.True(backend.HasElement("FocusRow"));
        for (int slot = 0; slot < 10; slot++)
        {
            Assert.True(backend.HasElement($"Label{slot}"));
            Assert.True(backend.HasElement($"Choice{slot}"));
            Assert.True(backend.HasElement($"Toggle{slot}"));
            Assert.True(backend.HasElement($"Range{slot}"));
        }

        backend.SetVisible("SettingsLayer", true);
        backend.SetOpacity("SettingsLayer", 1f);
        backend.SetVisible("Row0", true);
        backend.SetVisible("Choice0", false);
        backend.SetVisible("Toggle0", true);
        backend.SetVisible("Range0", false);
        backend.SetText("Label0", "Ray tracing");
        system.Pump();

        Canvas panel = Assert.Single(view.Root.GetLogicalDescendants().OfType<Canvas>(), control => control.Name == "SettingsPanel");
        Point origin = panel.TranslatePoint(new Point(0, 0), view.Root)!.Value;
        Point end = panel.TranslatePoint(new Point(960, 550), view.Root)!.Value;
        Assert.InRange(Math.Abs((origin.X + end.X) * 0.5 - width * 0.5), 0, 1);
        Assert.InRange(Math.Abs((origin.Y + end.Y) * 0.5 - height * 0.5), 0, 1);
        Assert.InRange(Math.Abs(end.X - origin.X - 960 * scale), 0, 1);
        Assert.Equal("Ray tracing", backend.GetText("Label0"));
        Assert.True(backend.IsVisible("Toggle0"));
        Assert.False(backend.IsVisible("Choice0"));
    }
}
