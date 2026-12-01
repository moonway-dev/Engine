//#param float Strength = 0.5 [0,1] "Color fringing toward the screen edges"
//#param float Scale = 0.008 [0.001,0.04] "Fringing distance at the screen corners"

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
    float strength = saturate(fx.Values[0].x);
    float scale = max(fx.Values[1].x, 0.0);
    float2 offset = (input.uv - 0.5) * strength * scale;
    float3 color = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    color.r = sceneColor.SampleLevel(linearSampler, input.uv + offset, 0).r;
    color.b = sceneColor.SampleLevel(linearSampler, input.uv - offset, 0).b;
    return float4(color, 1.0);
}