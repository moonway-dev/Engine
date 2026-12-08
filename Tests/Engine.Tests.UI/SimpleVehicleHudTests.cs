using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public sealed class SimpleVehicleHudTests
{
    [AvaloniaFact]
    public void PausePanelIsOnLeftAndKeepsGameplayInSeparateLayers()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        string projectRoot = Path.Combine(directory!.FullName, "Projects", "SimpleVehicle");
        using AvaloniaUiSystem system = new(projectRoot);
        system.SetSize(1280, 720);
        AvaloniaUiView view = system.CreateView("Ui/HUD.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, projectRoot);
        Assert.False(backend.IsVisible("PauseLayer"));
        Assert.True(backend.HasElement("GameplayLayer"));
        Assert.True(backend.HasElement("RadioContainer"));
        backend.SetVisible("PauseLayer", true);
        backend.SetOpacity("PauseLayer", 1f);
        system.Pump();
        Border panel = Assert.Single(view.Root.GetLogicalDescendants().OfType<Border>(), control => control.Name == "PausePanel");
        Point origin = panel.TranslatePoint(new Point(0, 0), view.Root)!.Value;
        Assert.Equal(0, origin.X, 3);
        Assert.Equal(380, panel.Bounds.Width, 3);
        Control gameplay = Assert.Single(view.Root.GetLogicalDescendants().OfType<Control>(), control => control.Name == "GameplayLayer");
        Control settings = Assert.Single(view.Root.GetLogicalDescendants().OfType<Control>(), control => control.Name == "SettingsLayer");
        Assert.True(settings.ZIndex > gameplay.ZIndex);
        var settingsBackground = Assert.IsType<LinearGradientBrush>(Assert.IsType<Grid>(settings).Background);
        Assert.All(settingsBackground.GradientStops, stop => Assert.Equal(255, stop.Color.A));
        for (int i = 0; i < 3; i++)
            Assert.True(backend.HasElement($"PauseSelection{i}"));
        string?[] labels = panel.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
        Assert.DoesNotContain("SIMPLE VEHICLE", labels);
        Assert.DoesNotContain("ESC  BACK", labels);
    }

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
        Assert.True(backend.HasElement("ResetBindings"));
        Assert.True(backend.HasElement("InputBindings"));
        for (int slot = 0; slot < 10; slot++)
        {
            Assert.True(backend.HasElement($"Label{slot}"));
            Assert.True(backend.HasElement($"Choice{slot}"));
            Assert.True(backend.HasElement($"Toggle{slot}"));
            Assert.True(backend.HasElement($"Range{slot}"));
            Assert.False(backend.HasElement($"Binding{slot}"));
        }

        backend.SetVisible("SettingsLayer", true);
        backend.SetOpacity("SettingsLayer", 1f);
        backend.SetVisible("Row0", true);
        backend.SetVisible("Choice0", false);
        backend.SetVisible("Toggle0", true);
        backend.SetVisible("Range0", false);
        backend.SetText("Label0", "Ray tracing");
        backend.SetText("SectionTitle", "Driving");
        backend.SetText("RowCounter", "1 / 19");
        backend.SetVisible("ResetBindings", true);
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
        Assert.Equal(Position("RowCounter").Y, Position("ResetBindings").Y, 3);
        Assert.InRange(Position("ResetBindings").X - Position("RowCounter").X, 1, 80);

        var bindings = Assert.Single(panel.GetLogicalDescendants().OfType<ItemsControl>(), control => control.Name == "InputBindings");
        Assert.Empty(bindings.Items);
        backend.SetVisible("Row0", false);
        backend.SetItemsSource("InputBindings", new BindingRow[] { new("Accelerate", "W"), new("Handbrake", "Space") });
        system.Pump();
        Assert.Equal(new[] { "Accelerate", "W", "Handbrake", "Space" }, BindingText());
        backend.SetItemsSource("InputBindings", new BindingRow[] { new("Accelerate", "Up") });
        system.Pump();
        Assert.Equal(new[] { "Accelerate", "Up" }, BindingText());

        Point Position(string id) => Assert.Single(panel.GetLogicalDescendants().OfType<Control>(), control => control.Name == id)
            .TranslatePoint(new Point(0, 0), panel)!.Value;

        string?[] BindingText() => bindings.GetVisualDescendants().OfType<TextBlock>().Select(control => control.Text).ToArray();
    }

    private sealed record BindingRow(string Label, string Value);
}
