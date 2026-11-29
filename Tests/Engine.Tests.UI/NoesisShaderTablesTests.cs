using Engine.RHI;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public class NoesisShaderTablesTests
{
    [Fact]
    public void ShaderCountMatchesVertexShaderTable()
    {
        Assert.Equal(53, NoesisShaderTables.ShaderCount);
        typeof(NoesisShaderTables)
            .GetField("VertexForShader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null).ShouldBeByteArray(53);
    }

    [Fact]
    public void VertexFormatsCoverAllShaders()
    {
        for (byte shader = 0; shader < NoesisShaderTables.ShaderCount; shader++)
        {
            int format = NoesisShaderTables.GetVertexFormatIndex(shader);
            Assert.InRange(format, 0, 20);
            Assert.True(NoesisShaderTables.GetVertexSize(shader) > 0);
            VertexLayoutDescription layout = NoesisShaderTables.GetVertexLayout(shader);
            Assert.NotEmpty(layout.Attributes);
            Assert.Equal((uint)NoesisShaderTables.GetVertexSize(shader), layout.Stride);
            uint declared = 0;
            foreach (VertexAttributeDescription attribute in layout.Attributes)
            {
                Assert.Equal(declared, attribute.Offset);
                declared = attribute.Offset + FormatSize(attribute.Format);
            }
            Assert.Equal(layout.Stride, declared);
        }
    }

    [Fact]
    public void SizeForFormatMatchesAttributeLayouts()
    {
        Assert.Equal(16, NoesisShaderTables.SizeForFormat.Length);
        for (int format = 0; format < 16; format++)
        {
            var layouts = ((uint, VertexFormat)[][]?)typeof(NoesisShaderTables)
                .GetField("FormatAttributes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null);
            Assert.NotNull(layouts);
            uint stride = 0;
            foreach ((uint offset, VertexFormat vertexFormat) in layouts![format])
                stride = offset + FormatSize(vertexFormat);
            Assert.Equal((uint)NoesisShaderTables.SizeForFormat[format], stride);
        }
    }

    [Fact]
    public void DefinesContainVertexFormatForAllShaders()
    {
        for (byte shader = 0; shader < NoesisShaderTables.ShaderCount; shader++)
        {
            Dictionary<string, string?> defines = NoesisShaderTables.GetDefines(shader);
            Assert.Contains("NOESIS_VERTEX_FORMAT", defines.Keys);
            Assert.Equal(NoesisShaderTables.GetVertexFormatIndex(shader).ToString(), defines["NOESIS_VERTEX_FORMAT"]);
        }
    }

    [Fact]
    public void SolidShaderUsesRgbaEffect()
    {
        Dictionary<string, string?> defines = NoesisShaderTables.GetDefines(0);
        Assert.Equal("EFFECT_RGBA", defines.First(pair => pair.Key.StartsWith("EFFECT_")).Key);
    }

    private static uint FormatSize(VertexFormat format) => format switch
    {
        VertexFormat.Float2 => 8,
        VertexFormat.Float1 => 4,
        VertexFormat.Float4 => 16,
        VertexFormat.UByte4Norm => 4,
        VertexFormat.UShort4Norm => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };
}

public class DirectoryXamlProviderTests
{
    [Theory]
    [InlineData(@"Ui\HUD.xaml", "Ui/HUD.xaml")]
    [InlineData("HUD.xaml", "HUD.xaml")]
    [InlineData("", "")]
    public void UriToPathNormalizesSeparators(string uri, string expected) =>
        Assert.Equal(expected, DirectoryXamlProvider.UriToPath(new Uri(uri, UriKind.RelativeOrAbsolute)));
}

internal static class ReflectionAssertions
{
    public static void ShouldBeByteArray(this object? value, int length)
    {
        byte[] array = Assert.IsType<byte[]>(value);
        Assert.Equal(length, array.Length);
    }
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

    [Fact]
    public void BackendUpdatesNamedNoesisElements()
    {
        Noesis.GUI.Init();
        try
        {
            Noesis.FrameworkElement root = Assert.IsType<Noesis.Canvas>(Noesis.GUI.ParseXaml("""
                <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="Hud">
                    <TextBlock x:Name="Speed" />
                    <TextBox x:Name="Input" />
                    <Slider x:Name="Fuel" Maximum="100" />
                </Canvas>
                """));
            UiDocumentBackend backend = new(root);
            Noesis.TextBlock text = Assert.IsType<Noesis.TextBlock>(root.FindName("Speed"));
            Assert.True(backend.HasElement("Hud"));
            Assert.Null(backend.GetWidth("Speed"));
            backend.SetSize("Speed", 140f, 30f);
            Assert.Equal(140f, backend.GetWidth("Speed"));
            Assert.Equal(30f, backend.GetHeight("Speed"));
            backend.SetWidth("Speed", float.NaN);
            backend.SetHeight("Speed", -1f);
            Assert.Null(backend.GetWidth("Speed"));
            Assert.Equal(30f, backend.GetHeight("Speed"));
            backend.SetPosition("Speed", 12f, 34f);
            Assert.Equal(12f, Noesis.Canvas.GetLeft(text));
            Assert.Equal(34f, Noesis.Canvas.GetTop(text));
            backend.SetMargin("Speed", 1f, 2f, 3f, 4f);
            Assert.Equal(new Noesis.Thickness(1f, 2f, 3f, 4f), text.Margin);
            backend.SetFontSize("Speed", 22f);
            Assert.Equal(22f, text.FontSize);
            backend.SetOpacity("Speed", 0.4f);
            backend.SetEnabled("Speed", false);
            Assert.Equal(0.4f, backend.GetOpacity("Speed"));
            Assert.False(backend.IsEnabled("Speed"));
            backend.SetText("Input", "42");
            Assert.Equal("42", backend.GetText("Input"));
            backend.SetValue("Fuel", 150f);
            Assert.Equal(100f, backend.GetValue("Fuel"));
            backend.SetWidth("Missing", 20f);
            Assert.Null(backend.GetWidth("Missing"));
        }
        finally
        {
            Noesis.GUI.Shutdown();
        }
    }
}
