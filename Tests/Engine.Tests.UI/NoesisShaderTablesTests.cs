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
    }
}
