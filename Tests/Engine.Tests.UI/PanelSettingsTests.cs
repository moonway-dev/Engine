using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Scene;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public sealed class PanelSettingsTests
{
    [Fact]
    public void PanelAssetRoundTripsAndNormalizesSettings()
    {
        using TempUiProject project = TempUiProject.Create("<Grid xmlns=\"https://github.com/avaloniaui\" />");
        string path = Path.Combine(project.Root, "Ui", "Sample.panel");
        UiPanelSettings expected = new()
        {
            Space = UiPanelSpace.WorldSpace,
            Width = 1024,
            Height = 512,
            Scale = 1.5f,
            PixelsPerUnit = 256f,
        };
        using (FileStream stream = File.OpenWrite(path))
            expected.Write(stream);
        Assert.Equal(expected, UiPanelSettings.Load(path));
        Assert.Equal(new Size2D(1024, 512), expected.GetPixelSize(new Size2D(1600, 900)));
        Assert.Equal(new Size2D(1600, 900), UiPanelSettings.Default.GetPixelSize(new Size2D(1600, 900)));
        Assert.Equal(4096, (expected with { Width = int.MaxValue }).Normalized().Width);
        Assert.Equal(1f, (expected with { Scale = float.NaN }).Normalized().Scale);
    }

    [Fact]
    public void PanelReferenceIsOptionalAndRestoredWithTheScene()
    {
        Engine.Scene.Scene scene = new();
        UIDocument document = scene.CreateObject("Screen document").AddComponent<UIDocument>();
        Assert.True(document.PanelSettings.IsEmpty);
        document.PanelSettings = new AssetReference("Ui/Panel.panel");
        ComponentRegistry registry = new();
        registry.Register(() => new UIDocument());
        Engine.Scene.Scene copy = SceneSerializer.FromJson(SceneSerializer.ToJson(scene), registry);
        UIDocument restored = copy.EnumerateHierarchy().Single().GetComponent<UIDocument>()!;
        Assert.Equal(document.PanelSettings, restored.PanelSettings);
    }

    [Fact]
    public void WorldHitUsesPanelTransformResolutionAndTopLeftCoordinates()
    {
        Matrix4x4 transform = Matrix4x4.CreateTranslation(new Vector3(2f, 3f, 4f));
        Assert.True(UiModule.TryProjectToPanel(transform, new Vector2(2f, 1f), new Vector3(1.5f, 3.25f, 0f),
            new Vector3(1.5f, 3.25f, 8f), out Vector2 hit, out float depth));
        Assert.Equal(new Vector2(0.25f, 0.25f), hit);
        Assert.Equal(0.5f, depth);
        Assert.False(UiModule.TryProjectToPanel(transform, new Vector2(2f, 1f), Vector3.Zero, new Vector3(0f, 0f, 8f), out _, out _));
    }

    [AvaloniaFact]
    public void FixedScreenLayoutKeepsTheOriginalDocumentRoot()
    {
        using TempUiProject project = TempUiProject.Create("<Grid xmlns=\"https://github.com/avaloniaui\" />");
        using AvaloniaUiSystem system = new(project.Root);
        using AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        view.ConfigureLayout(1.5f, 320, 180);
        Viewbox viewbox = Assert.IsType<Viewbox>(view.PresentationRoot);
        Border frame = Assert.IsType<Border>(viewbox.Child);
        Assert.Equal(320, frame.Width);
        Assert.Equal(180, frame.Height);
        LayoutTransformControl scaled = Assert.IsType<LayoutTransformControl>(frame.Child);
        Assert.Same(view.Root, scaled.Child);
    }
}
