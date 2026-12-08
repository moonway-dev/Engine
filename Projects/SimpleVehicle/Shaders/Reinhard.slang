// Extended Reinhard tone mapping for linear HDR input.
//#param float Exposure = 1.0 [0,4] "HDR exposure multiplier"
//#param float WhitePoint = 4.0 [0.5,16] "Extended Reinhard white point"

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
    color = max(color * max(fx.Values[0].x, 0.0), float3(0.0, 0.0, 0.0));

    float whitePoint = max(fx.Values[1].x, 0.01);
    float whiteSquared = whitePoint * whitePoint;
    float3 mapped = color * (1.0 + color / whiteSquared) / (1.0 + color);

    return float4(saturate(mapped), 1.0);
}
