// Cool cyan-green underwater grading with subtle animated horizontal refraction.
//#param float Strength = 0.7 [0,1] "Effect blend"
//#param float Tint = 0.35 [0,1] "Cool cyan-green color cast"
//#param float Distortion = 0.002 [0,0.02] "Animated refraction amount"

[[vk::binding(0, 0)]] Texture2D<float4> sceneColor;
[[vk::binding(3, 0)]] SamplerState linearSampler;

struct PostProcessParams
{
    float4 Globals;
    float4 Values[7];
};
[[vk::push_constant]] PostProcessParams fx;

struct FullscreenVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD;
};

[shader("vertex")]
FullscreenVertexOutput vsMain(uint vertexId : SV_VertexID)
{
    FullscreenVertexOutput output;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    output.position = float4(uv * 2.0 - 1.0, 0.0, 1.0);
    output.uv = uv;
    return output;
}

[shader("fragment")]
float4 psMain(FullscreenVertexOutput input) : SV_Target
{
    float time = fx.Globals.x;
    float waveA = sin(input.uv.y * 42.0 + time * 1.7);
    float waveB = sin(input.uv.y * 71.0 - time * 1.2);
    float offset = (waveA + 0.5 * waveB) * fx.Values[2].x;

    float2 uv = input.uv + float2(offset, 0.0);
    uv = clamp(uv, float2(0.0, 0.0), float2(1.0, 1.0));

    float3 source = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float3 refracted = sceneColor.SampleLevel(linearSampler, uv, 0).rgb;
    float3 cool = refracted * float3(0.78, 1.02, 1.16);
    float3 graded = lerp(refracted, cool, saturate(fx.Values[1].x));

    return float4(lerp(source, graded, saturate(fx.Values[0].x)), 1.0);
}
