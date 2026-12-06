using Engine.RHI;
using Engine.Shaders;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class HlslClipFlipTests
{
    private const string ProjectPostProcess = """
        struct FullscreenVertexOutput_0
        {
            float4 position_0 : SV_Position;
            float2 uv_0 : TEXCOORD;
        };

        FullscreenVertexOutput_0 vsMain(uint vertexId_0 : SV_VertexID)
        {
            FullscreenVertexOutput_0 output_0;
            float2 uv_1 = float2(float((vertexId_0 << int(1)) & 2U), float(vertexId_0 & 2U));
            output_0.position_0 = float4(uv_1 * 2.0f - 1.0f, 0.0f, 1.0f);
            output_0.uv_0 = uv_1;
            return output_0;
        }
        """;

    private const string MeshVertexShader = """
        struct FragmentInput_0
        {
            float4 position_0 : SV_Position;
            float3 worldPosition_0 : TEXCOORD0;
        };

        struct VertexInput_0
        {
            float3 position_0 : POSITION;
        };

        FragmentInput_0 vsMain(VertexInput_0 input_0)
        {
            FragmentInput_0 output_0;
            output_0.position_0 = float4(input_0.position_0, 1.0f);
            output_0.worldPosition_0 = input_0.position_0;
            return output_0;
        }
        """;

    [Fact]
    public void ProjectPostProcessVertexIsWrappedWithTheClipDirectionCorrection()
    {
        string patched = HlslClipFlip.Apply(ProjectPostProcess, "vsMain", ShaderStage.Vertex, null, "Vignette.slang");

        Assert.Contains("FullscreenVertexOutput_0 vsMain(uint vertexId_0 : SV_VertexID)", patched);
        Assert.Contains("FullscreenVertexOutput_0 Vignette_engineClipSource(uint vertexId_0 : SV_VertexID)", patched);
        Assert.Contains("FullscreenVertexOutput_0 result = Vignette_engineClipSource(vertexId_0);", patched);
        Assert.Contains("result.position_0.y = -result.position_0.y;", patched);
        Assert.Equal(1, Count(patched, "Vignette_engineClipSource(uint"));
    }

    [Fact]
    public void MeshVertexShaderKeepsItsStructParameterAndOutput()
    {
        string patched = HlslClipFlip.Apply(MeshVertexShader, "vsMain", ShaderStage.Vertex, null, "PBR.slang");

        Assert.Contains("FragmentInput_0 PBR_engineClipSource(VertexInput_0 input_0)", patched);
        Assert.Contains("FragmentInput_0 result = PBR_engineClipSource(input_0);", patched);
        Assert.Contains("result.position_0.y = -result.position_0.y;", patched);
        Assert.Contains("float3 worldPosition_0 : TEXCOORD0;", patched);
    }

    [Fact]
    public void FragmentStageIsLeftUntouched()
    {
        string patched = HlslClipFlip.Apply(ProjectPostProcess, "vsMain", ShaderStage.Fragment, null, "Vignette.slang");

        Assert.Equal(ProjectPostProcess, patched);
    }

    [Fact]
    public void VertexShaderWithoutPositionOutputIsLeftUntouched()
    {
        const string hlsl = """
            struct Output_0
            {
                float2 uv_0 : TEXCOORD;
            };

            Output_0 vsMain(uint vertexId_0 : SV_VertexID)
            {
                Output_0 output_0;
                output_0.uv_0 = float2(0.0f, 0.0f);
                return output_0;
            }
            """;

        Assert.Equal(hlsl, HlslClipFlip.Apply(hlsl, "vsMain", ShaderStage.Vertex, null, "NoPosition.slang"));
    }

    [Fact]
    public void UnknownEntryPointIsLeftUntouched()
    {
        Assert.Equal(ProjectPostProcess, HlslClipFlip.Apply(ProjectPostProcess, "vsOther", ShaderStage.Vertex, null, "Vignette.slang"));
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        int index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }
        return count;
    }
}
