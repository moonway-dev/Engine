using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Engine.Scene;
using Engine.UI;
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
    public void ResolveKeepsPathsInsideProjectRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-ui-root");
        Assert.Equal(Path.Combine(root, "Ui", "Hud.xaml"), ProjectPaths.Resolve(root, "../Ui/Hud.xaml"));
        Assert.Equal(Path.Combine(root, "escape.txt"), ProjectPaths.Resolve(root, "../../../../escape.txt"));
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