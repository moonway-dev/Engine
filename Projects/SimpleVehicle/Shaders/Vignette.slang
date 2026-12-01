//#param float Intensity = 0.5 [0,1] "Darkening toward the screen edges"
//#param float Smoothness = 0.5 [0.05,1] "How far the darkening reaches toward the center"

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
    float intensity = saturate(fx.Values[0].x);
    float smoothness = max(fx.Values[1].x, 0.001);
    float3 color = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float2 centered = (input.uv - 0.5) * 2.0;
    float distanceFromCenter = length(centered) * 0.70710678;
    float falloff = smoothstep(1.0 - smoothness, 1.0, distanceFromCenter);
    color *= 1.0 - falloff * intensity;
    return float4(color, 1.0);
}