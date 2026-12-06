using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public class AvaloniaDocumentAnimationTests
{
    [AvaloniaFact]
    public void PathDataAndScaleAreAppliedToNamedElements()
    {
        using TempUiProject project = TempUiProject.Create("""
            <Canvas xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Path x:Name="Ring" Data="M 0,0" Stroke="#FFFFFFFF" StrokeThickness="10"/>
                <Ellipse x:Name="Core" Width="12" Height="12"/>
            </Canvas>
            """);
        using AvaloniaUiSystem system = new(project.Root);
        AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        Avalonia.Controls.Shapes.Path ring = Assert.Single(
            view.Root.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>(), element => element.Name == "Ring");
        Avalonia.Controls.Shapes.Ellipse core = Assert.Single(
            view.Root.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(), element => element.Name == "Core");

        Assert.True(ring.Data!.Bounds.Width < 0.001);

        backend.SetPathData("Ring", "M 35,24 A 15,15 0 1 1 20,9");
        Assert.Equal(30d, ring.Data!.Bounds.Width, 1);
        Assert.Equal(30d, ring.Data!.Bounds.Height, 1);

        backend.SetScale("Core", 0.5f, 0.25f);
        ScaleTransform scale = Assert.IsType<ScaleTransform>(core.RenderTransform);
        Assert.Equal(0.5, scale.ScaleX, 3);
        Assert.Equal(0.25, scale.ScaleY, 3);
        Assert.Equal(RelativePoint.Center, core.RenderTransformOrigin);

        backend.SetPathData("Missing", "M 0,0 L 1,1");
        backend.SetScale("Missing", 2f, 2f);
        Assert.Equal(30d, ring.Data!.Bounds.Width, 1);
    }

    [AvaloniaFact]
    public void SplashDocumentDrawsTheProgressRing()
    {
        using TempUiProject project = TempUiProject.Create("<Canvas xmlns=\"https://github.com/avaloniaui\"/>");
        using AvaloniaUiSystem system = new(project.Root);
        system.SetSize(160, 160);
        AvaloniaUiView view = system.CreateViewFromResource("Engine.UI.Splash.Splash.xaml", "avares://Engine.UI/Splash/Splash.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        backend.SetSize("LogoScale", 40f, 48f);

        backend.SetPathData("LogoRing", "M 35,24");
        system.Pump();
        Assert.True(Brightness(system.Capture(), 160, 95, 80) < 80, "the empty ring must not be drawn");

        backend.SetPathData("LogoRing", "M 35,24 A 15,15 0 1 1 20,9");
        system.Pump();
        ReadOnlySpan<byte> threeQuarters = system.Capture();

        Assert.True(Brightness(threeQuarters, 160, 95, 80) > 150, $"ring at three o'clock: {Brightness(threeQuarters, 160, 95, 80)}");
        Assert.True(Brightness(threeQuarters, 160, 65, 80) > 150, $"ring at nine o'clock: {Brightness(threeQuarters, 160, 65, 80)}");
        Assert.True(Brightness(threeQuarters, 160, 91, 91) > 150, $"ring at half past four: {Brightness(threeQuarters, 160, 91, 91)}");
        Assert.True(Brightness(threeQuarters, 160, 70, 91) > 150, $"ring at half past seven: {Brightness(threeQuarters, 160, 70, 91)}");
        Assert.True(Brightness(threeQuarters, 160, 69, 69) > 150, $"ring at half past ten: {Brightness(threeQuarters, 160, 69, 69)}");
        Assert.True(Brightness(threeQuarters, 160, 91, 69) < 80, $"gap at half past one: {Brightness(threeQuarters, 160, 91, 69)}");
        Assert.True(Brightness(threeQuarters, 160, 94, 75) < 80, $"gap at twenty past two: {Brightness(threeQuarters, 160, 94, 75)}");
    }

    [AvaloniaFact]
    public void SplashRingIsRoundAndCoversThreeQuarters()
    {
        using TempUiProject project = TempUiProject.Create("<Canvas xmlns=\"https://github.com/avaloniaui\"/>");
        using AvaloniaUiSystem system = new(project.Root);
        system.SetSize(640, 640);
        AvaloniaUiView view = system.CreateViewFromResource("Engine.UI.Splash.Splash.xaml", "avares://Engine.UI/Splash/Splash.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        backend.SetSize("LogoScale", 480f, 576f);
        backend.SetPathData("LogoRing", "M 35,24 A 15,15 0 1 1 20,9");
        system.Pump();
        ReadOnlySpan<byte> pixels = system.Capture();

        const float center = 320f;
        const float scale = 12f;
        float innerMin = float.MaxValue;
        float innerMax = 0f;
        float outerMin = float.MaxValue;
        float outerMax = 0f;
        for (int degrees = 5; degrees <= 265; degrees += 5)
        {
            (float inner, float outer) = RingRadii(pixels, 640, center, degrees);
            innerMin = MathF.Min(innerMin, inner);
            innerMax = MathF.Max(innerMax, inner);
            outerMin = MathF.Min(outerMin, outer);
            outerMax = MathF.Max(outerMax, outer);
        }

        Assert.True(innerMin > 0f && outerMax > 0f, "the ring must be drawn");
        Assert.True(outerMax - outerMin <= 2f, $"outer radius varies by {outerMax - outerMin:F1} px");
        Assert.True(innerMax - innerMin <= 2f, $"inner radius varies by {innerMax - innerMin:F1} px");
        Assert.True(MathF.Abs(outerMax - 20f * scale) <= 2f, $"outer radius {outerMax:F1} px, expected {20f * scale:F0}");
        Assert.True(MathF.Abs(innerMin - 10f * scale) <= 2f, $"inner radius {innerMin:F1} px, expected {10f * scale:F0}");

        for (int degrees = 280; degrees <= 350; degrees += 10)
        {
            (float inner, float outer) = RingRadii(pixels, 640, center, degrees);
            Assert.True(inner == 0f && outer == 0f, $"nothing may be drawn at {degrees} degrees");
        }
    }

    private static (float Inner, float Outer) RingRadii(ReadOnlySpan<byte> pixels, int size, float center, int degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        float cos = (float)Math.Cos(radians);
        float sin = (float)Math.Sin(radians);
        float inner = 0f;
        float outer = 0f;
        for (float radius = 1f; radius < size * 0.5f; radius += 0.5f)
        {
            int x = (int)MathF.Round(center + cos * radius);
            int y = (int)MathF.Round(center + sin * radius);
            if (x < 0 || y < 0 || x >= size || y >= size)
                break;
            if (Brightness(pixels, size, x, y) <= 150)
                continue;
            if (inner == 0f)
                inner = radius;
            outer = radius;
        }
        return (inner, outer);
    }

    [AvaloniaFact]
    public void SplashCoreScalesFromTheCenter()
    {
        using TempUiProject project = TempUiProject.Create("<Canvas xmlns=\"https://github.com/avaloniaui\"/>");
        using AvaloniaUiSystem system = new(project.Root);
        system.SetSize(160, 160);
        AvaloniaUiView view = system.CreateViewFromResource("Engine.UI.Splash.Splash.xaml", "avares://Engine.UI/Splash/Splash.xaml");
        system.InsertView(view, 0);
        AvaloniaDocumentBackend backend = new(view.Root, project.Root);
        backend.SetSize("LogoScale", 40f, 48f);

        system.Pump();
        Assert.True(Brightness(system.Capture(), 160, 80, 80) < 80);

        backend.SetScale("LogoCore", 1f, 1f);
        system.Pump();
        Assert.True(Brightness(system.Capture(), 160, 80, 80) > 150);
    }

    private static int Brightness(ReadOnlySpan<byte> pixels, int width, int x, int y)
    {
        int offset = (y * width + x) * 4;
        return Math.Max(pixels[offset], Math.Max(pixels[offset + 1], pixels[offset + 2]));
    }
}
