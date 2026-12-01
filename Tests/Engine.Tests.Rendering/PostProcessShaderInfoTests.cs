using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class PostProcessShaderInfoTests
{
    private const string Header = """
        //#param float Strength = 0.5 [0,1] "Trail strength"
        //#param float2 Center = (0.25, 0.75)
        //#param color Tint = (1, 0.5, 0.25, 1)
        //#param int Steps = 4
        //#param bool Enabled = true
        //#require depth motion
        //#stage AfterUI
        [shader("fragment")]
        float4 psMain() : SV_Target { return 0; }
        """;

    [Fact]
    public void ParsesParametersRequirementsAndStage()
    {
        PostProcessShaderInfo info = PostProcessShaderInfo.Parse(Header);

        Assert.True(info.HasHeader);
        Assert.True(info.IsUsable);
        Assert.True(info.RequiresDepth);
        Assert.True(info.RequiresMotion);
        Assert.Equal(PostProcessStage.AfterUI, info.Stage);

        Assert.Collection(info.Parameters,
            strength =>
            {
                Assert.Equal("Strength", strength.Name);
                Assert.Equal(PostProcessParameterType.Float, strength.Type);
                Assert.Equal(0.5f, strength.DefaultValue[0], 5);
                Assert.True(strength.HasRange);
                Assert.Equal(0f, strength.Min);
                Assert.Equal(1f, strength.Max);
                Assert.Equal("Trail strength", strength.Tooltip);
            },
            center =>
            {
                Assert.Equal(PostProcessParameterType.Float2, center.Type);
                Assert.Equal(2, center.ComponentCount);
                Assert.Equal(0.25f, center.DefaultValue[0], 5);
                Assert.Equal(0.75f, center.DefaultValue[1], 5);
                Assert.False(center.HasRange);
            },
            tint =>
            {
                Assert.Equal(PostProcessParameterType.Color, tint.Type);
                Assert.Equal(4, tint.ComponentCount);
                Assert.Equal(0.5f, tint.DefaultValue[1], 5);
            },
            steps => Assert.Equal(PostProcessParameterType.Int, steps.Type),
            enabled =>
            {
                Assert.Equal(PostProcessParameterType.Bool, enabled.Type);
                Assert.Equal(1f, enabled.DefaultValue[0], 5);
            });
    }

    [Fact]
    public void ShaderWithoutHeaderIsNotUsable()
    {
        PostProcessShaderInfo info = PostProcessShaderInfo.Parse("float4 psMain() : SV_Target { return 0; }");

        Assert.False(info.HasHeader);
        Assert.False(info.IsUsable);
        Assert.Empty(info.Parameters);
    }

    [Fact]
    public void ReportsUnknownTypesAndRanges()
    {
        PostProcessShaderInfo info = PostProcessShaderInfo.Parse("""
            //#param matrix Weird = 1
            //#param float Bad = 0.5 [1,0]
            """);

        Assert.False(info.IsUsable);
        Assert.Contains(info.Errors, error => error.Contains("matrix", StringComparison.Ordinal));
        Assert.Contains(info.Errors, error => error.Contains("invalid range", StringComparison.Ordinal));
    }

    [Fact]
    public void LimitsParameterCount()
    {
        string text = string.Join('\n', Enumerable.Range(0, 9).Select(index => $"//#param float P{index} = {index}"));
        PostProcessShaderInfo info = PostProcessShaderInfo.Parse(text);

        Assert.Equal(PostProcessShaderInfo.MaxParameters, info.Parameters.Count);
        Assert.Contains(info.Errors, error => error.Contains("at most", StringComparison.Ordinal));
    }

    [Fact]
    public void PacksParametersWithTypeConversionAndClamping()
    {
        PostProcessShaderInfo info = PostProcessShaderInfo.Parse("""
            //#param float Strength = 0.5 [0,1]
            //#param int Steps = 4 [0,8]
            //#param bool Toggle = false
            //#param float2 Center = (0.25, 0.75)
            """);
        PostProcessParameter strength = info.Parameters[0];
        PostProcessParameter steps = info.Parameters[1];
        PostProcessParameter toggle = info.Parameters[2];
        PostProcessParameter center = info.Parameters[3];

        Span<float> packed = stackalloc float[4];
        PostProcessParameterPacking.Pack(strength, [2f], packed);
        Assert.Equal(1f, packed[0]);

        PostProcessParameterPacking.Pack(steps, [3.6f], packed);
        Assert.Equal(4f, packed[0]);

        PostProcessParameterPacking.Pack(toggle, [0.7f], packed);
        Assert.Equal(1f, packed[0]);

        PostProcessParameterPacking.Pack(center, [0.5f, 2f], packed);
        Assert.Equal(0.5f, packed[0]);
        Assert.Equal(2f, packed[1]);
        Assert.Equal(0f, packed[2]);
    }
}