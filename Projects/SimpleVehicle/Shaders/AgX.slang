// Lightweight AgX-inspired log tone curve. This is an artistic approximation, not the reference OCIO transform.
//#param float Exposure = 1.0 [0,4] "HDR exposure multiplier"
//#param float Contrast = 1.0 [0.5,1.5] "Contrast around middle gray"
//#param float Saturation = 1.0 [0,1.5] "Output saturation"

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
    float3 color = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    color = max(color * max(fx.Values[0].x, 0.0), float3(1e-6, 1e-6, 1e-6));

    float3 logColor = log2(color);
    float3 x = saturate((logColor + 10.0) / 16.0);
    float3 mapped = x * x * (3.0 - 2.0 * x);
    mapped = saturate((mapped - 0.5) * max(fx.Values[1].x, 0.0) + 0.5);

    float luma = dot(mapped, float3(0.2126, 0.7152, 0.0722));
    mapped = lerp(float3(luma, luma, luma), mapped, max(fx.Values[2].x, 0.0));
    return float4(saturate(mapped), 1.0);
}
