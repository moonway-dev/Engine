using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Engine.Scene;
using Engine.UI;
using Engine.RHI;
using Engine.Rendering;
using System.Reflection;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Engine.Tests.UI.UiTestApplication))]

namespace Engine.Tests.UI;

public sealed class UiTestApp : Avalonia.Application
{
}

public static class UiTestApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<UiTestApp>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .UseSkia();
}

public class UiDocumentTests
{
    [AvaloniaFact]
    public void ProjectRootRollbackRestoresOriginalDocumentViewBackendAndWatcher()
    {
        using TempUiProject first = TempUiProject.Create("""<TextBlock xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="Label" Text="First"/>""");
        using TempUiProject second = TempUiProject.Create("""<TextBlock xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="Label" Text="Second"/>""");
        var rhi = new RhiModule(null!);
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Samples", "Editor", "Shaders")))
            directory = directory.Parent;
        var renderer = new RendererModule(rhi, Path.Combine(directory!.FullName, "Samples", "Editor", "Shaders"));
        using var module = new UiModule(rhi, renderer, first.Root);
        var system = new AvaloniaUiSystem(first.Root);
        typeof(UiModule).GetField("_system", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(module, system);
        var scene = new Engine.Scene.Scene();
        UIDocument document = scene.CreateObject("HUD").AddComponent<UIDocument>();
        document.XamlSource = "Ui/Hud.xaml";
        module.AttachScene(scene);
        typeof(UiModule).GetMethod("SyncDocuments", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(module, null);
        File.SetLastWriteTimeUtc(Path.Combine(first.Root, "Ui", "Hud.xaml"), DateTime.UtcNow.AddSeconds(-2));
        typeof(UiModule).GetMethod("StartWatcher", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(module, null);
        system.Pump();
        var entries = (System.Collections.IList)typeof(UiModule).GetField("_documents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(module)!;
        var original = Assert.IsType<DocumentEntry>(Assert.Single(entries.Cast<object>()));
        PropertyInfo backendProperty = typeof(UIDocument).GetProperty("Backend", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var backend = backendProperty.GetValue(document);
        document.SetText("Label", "Unsaved UI state");
        var view = original.View;
        var watcher = typeof(UiModule).GetField("_watcher", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(module);
        Assert.NotNull(watcher);
        using (var change = module.PrepareProjectRoot(second.Root))
        {
            change.Commit();
            Assert.Empty(entries.Cast<object>());
            typeof(UiModule).GetMethod("SyncDocuments", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(module, null);
            Assert.NotSame(backend, backendProperty.GetValue(document));
            Assert.Equal("Second", document.GetText("Label"));
            change.Rollback();
        }
        typeof(UiModule).GetMethod("ProcessReloads", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(module, null);
        system.Pump();
        var restored = Assert.IsType<DocumentEntry>(Assert.Single(entries.Cast<object>()));
        Assert.Same(original, restored);
        Assert.Same(view, restored.View);
        Assert.Same(backend, backendProperty.GetValue(document));
        Assert.Same(watcher, typeof(UiModule).GetField("_watcher", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(module));
        Assert.Equal("Unsaved UI state", document.GetText("Label"));
        Assert.NotNull(view.Root.Parent);
    }

    [Fact]
    public void DocumentApiIsSafeWithoutBackend()
    {
        Engine.Scene.UIDocument document = new();
        Assert.False(document.HasElement("SpeedValue"));
        Assert.Null(document.GetText("SpeedValue"));
        Assert.False(document.IsVisible("SpeedValue"));
        document.SetText("SpeedValue", "42");
        document.SetVisible("SpeedValue", true);
        document.SetSize("SpeedValue", 100f, 20f);
        document.SetWidth("SpeedValue", 120f);
        document.SetHeight("SpeedValue", 24f);
        document.SetPosition("SpeedValue", 5f, 10f);
        document.SetOpacity("SpeedValue", 0.5f);
        document.SetEnabled("SpeedValue", false);
        document.SetValue("SpeedValue", 10f);
        Assert.Null(document.GetWidth("SpeedValue"));
        Assert.Null(document.GetActualHeight("SpeedValue"));
        Assert.Null(document.GetOpacity("SpeedValue"));
        Assert.Null(document.GetValue("SpeedValue"));
    }

    [AvaloniaFact]
    public void SharedXamlIsLoadedByEachDocument()
    {
        using TempUiProject project = TempUiProject.Create("""<Grid xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><?include Ui/Settings.xaml?></Grid>""");
        string ui = Path.Combine(project.Root, "Ui");
        File.WriteAllText(Path.Combine(ui, "Settings.xaml"), """<TextBlock x:Name="Shared" Text="First"/>""");
        File.Copy(Path.Combine(ui, "Hud.xaml"), Path.Combine(ui, "Menu.xaml"));
        using AvaloniaUiSystem system = new(project.Root);
        AvaloniaUiView hud = system.CreateView("Ui/Hud.xaml");
        Assert.Equal("First", new AvaloniaDocumentBackend(hud.Root, project.Root).GetText("Shared"));
        File.WriteAllText(Path.Combine(ui, "Settings.xaml"), """<TextBlock x:Name="Shared" Text="Updated"/>""");
        AvaloniaUiView menu = system.CreateView("Ui/Menu.xaml");
        AvaloniaUiView reloadedHud = system.CreateView("Ui/Hud.xaml");
        Assert.Equal("Updated", new AvaloniaDocumentBackend(menu.Root, project.Root).GetText("Shared"));
        Assert.Equal("Updated", new AvaloniaDocumentBackend(reloadedHud.Root, project.Root).GetText("Shared"));
    }

    [AvaloniaFact]
    public void ProjectRootSwitchLoadsDocumentsAndIncludesFromNewProject()
    {
        using TempUiProject first = TempUiProject.Create("""<Grid xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><?include Ui/Settings.xaml?></Grid>""");
        using TempUiProject second = TempUiProject.Create("""<Grid xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><?include Ui/Settings.xaml?></Grid>""");
        File.WriteAllText(Path.Combine(first.Root, "Ui", "Settings.xaml"), """<TextBlock x:Name="Shared" Text="First"/>""");
        File.WriteAllText(Path.Combine(second.Root, "Ui", "Settings.xaml"), """<TextBlock x:Name="Shared" Text="Second"/>""");
        using AvaloniaUiSystem system = new(first.Root);
        using AvaloniaUiView firstView = system.CreateView("Ui/Hud.xaml");
        Assert.Equal("First", new AvaloniaDocumentBackend(firstView.Root, first.Root).GetText("Shared"));
        system.SetProjectRoot(second.Root);
        using AvaloniaUiView secondView = system.CreateView("Ui/Hud.xaml");
        Assert.Equal("Second", new AvaloniaDocumentBackend(secondView.Root, second.Root).GetText("Shared"));
    }

    [AvaloniaFact]
    public void BackendUpdatesNamedElements()
    {
        using TempUiProject project = TempUiProject.Create("""
            <Canvas xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="Hud">
                <TextBlock x:Name="Speed" />
                <TextBox x:Name="Input" />
                <Slider x:Name="Fuel" Maximum="100" />
            </Canvas>
            """);
        using AvaloniaUiSystem system = new(project.Root);
        AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        TextBlock text = Assert.Single(view.Root.GetLogicalDescendants().OfType<TextBlock>(), element => element.Name == "Speed");

        Assert.True(backend.HasElement("Hud"));
        Assert.True(backend.HasElement("Speed"));
        Assert.Null(backend.GetWidth("Speed"));
        backend.SetSize("Speed", 140f, 30f);
        Assert.Equal(140f, backend.GetWidth("Speed"));
        Assert.Equal(30f, backend.GetHeight("Speed"));
        backend.SetWidth("Speed", float.NaN);
        backend.SetHeight("Speed", -1f);
        Assert.Null(backend.GetWidth("Speed"));
        Assert.Equal(30f, backend.GetHeight("Speed"));
        backend.SetPosition("Speed", 12f, 34f);
        Assert.Equal(12d, Canvas.GetLeft(text), 3);
        Assert.Equal(34d, Canvas.GetTop(text), 3);
        backend.SetMargin("Speed", 1f, 2f, 3f, 4f);
        Assert.Equal(new Thickness(1f, 2f, 3f, 4f), text.Margin);
        backend.SetFontSize("Speed", 22f);
        Assert.Equal(22d, text.FontSize, 3);
        backend.SetOpacity("Speed", 0.4f);
        backend.SetEnabled("Speed", false);
        Assert.Equal(0.4f, backend.GetOpacity("Speed")!.Value, 3);
        Assert.False(backend.IsEnabled("Speed"));
        backend.SetVisible("Speed", false);
        Assert.False(backend.IsVisible("Speed"));
        backend.SetText("Input", "42");
        Assert.Equal("42", backend.GetText("Input"));
        backend.SetValue("Fuel", 150f);
        Assert.Equal(100f, backend.GetValue("Fuel")!.Value, 3);
        backend.SetWidth("Missing", 20f);
        Assert.Null(backend.GetWidth("Missing"));
    }

    [AvaloniaFact]
    public void BackendSetPointsPreservesUnchangedGeometryAndRejectsNonFiniteChanges()
    {
        using TempUiProject project = TempUiProject.Create("<Canvas xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Polygon x:Name=\"Map\"/></Canvas>");
        using AvaloniaUiSystem system = new(project.Root);
        AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        Avalonia.Controls.Shapes.Polygon polygon = Assert.Single(
            view.Root.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Polygon>());
        float[] points = [0f, 0f, 10f, 0f, 0f, 10f];

        backend.SetPoints("Map", points);
        var initial = polygon.Points;
        backend.SetPoints("Map", points);

        Assert.Same(initial, polygon.Points);
        backend.SetPoints("Map", [0f, 0f, 20f, 0f, 0f, 20f]);
        var changed = polygon.Points;
        Assert.NotSame(initial, changed);
        Assert.Equal(20d, polygon.Points[1].X);

        backend.SetPoints("Map", [0f, 0f, float.NaN, 0f, 0f, 10f]);

        Assert.Same(changed, polygon.Points);
    }

    [AvaloniaFact]
    public void CapturedDocumentIsTransparentOutsideContent()
    {
        using TempUiProject project = TempUiProject.Create("""
            <Border xmlns="https://github.com/avaloniaui" Background="#FF204060" Width="40" Height="30"
                    HorizontalAlignment="Left" VerticalAlignment="Top" />
            """);
        using AvaloniaUiSystem system = new(project.Root);
        system.SetSize(160, 120);
        AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        system.InsertView(view, 0);
        system.Pump();
        ReadOnlySpan<byte> pixels = system.Capture();

        Assert.Equal(160 * 120 * 4, pixels.Length);
        Assert.Equal(255, pixels[(10 * 160 + 10) * 4 + 3]);
        Assert.Equal(0, pixels[(110 * 160 + 150) * 4 + 3]);
    }

    [Theory]
    [InlineData(@"Ui\Hud.xaml", "Ui/Hud.xaml")]
    [InlineData("./Ui/Hud.xaml", "Ui/Hud.xaml")]
    [InlineData("/Ui/Hud.xaml", "Ui/Hud.xaml")]
    [InlineData("Hud.xaml", "Hud.xaml")]
    public void NormalizeUsesForwardSlashes(string input, string expected) =>
        Assert.Equal(expected, ProjectPaths.Normalize(input));

    [Fact]
    public void ResolveAllowsArbitraryProjectRelativePathsAndLegacyUiCase()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-ui-root", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Layouts", "Menus"));
        Directory.CreateDirectory(Path.Combine(root, "Ui"));
        File.WriteAllText(Path.Combine(root, "Layouts", "Menus", "Hud.xaml"), "<Grid/>");
        File.WriteAllText(Path.Combine(root, "Ui", "Hud.xaml"), "<Grid/>");

        Assert.Equal(Path.Combine(root, "Layouts", "Menus", "Hud.xaml"), ProjectPaths.Resolve(root, "Layouts/Menus/Hud.xaml"));
        Assert.Equal(Path.Combine(root, "Ui", "Hud.xaml"), ProjectPaths.Resolve(root, "UI/Hud.xaml"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(root, "Ui", "Hud.xaml"), ProjectPaths.Resolve(root, "Ui/Hud.xaml"), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("../Ui/Hud.xaml")]
    [InlineData("Layouts/../../Ui/Hud.xaml")]
    [InlineData("Cache/Hud.xaml")]
    [InlineData("Logs/Ui/Hud.xaml")]
    public void ResolveRejectsTraversalAndServicePaths(string source)
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-ui-root", Guid.NewGuid().ToString("N"));
        Assert.Throws<ArgumentException>(() => ProjectPaths.Resolve(root, source));
    }
}

internal sealed class TempUiProject : IDisposable
{
    private TempUiProject(string root) => Root = root;

    public string Root { get; }

    public static TempUiProject Create(string xaml, string source = "Ui/Hud.xaml")
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-ui-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, source.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, xaml);
        return new TempUiProject(root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
