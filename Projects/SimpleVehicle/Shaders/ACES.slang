// ACES fitted tone mapping for linear HDR input. White-point normalization is scalar.
//#param float Exposure = 1.0 [0,4] "HDR exposure multiplier"
//#param float WhitePoint = 11.2 [1,20] "White point used for normalization"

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

    float3 numerator = color * (color + 0.0245786) - 0.000090537;
    float3 denominator = color * (0.983729 * color + 0.4329510) + 0.238081;
    float3 mapped = saturate(numerator / max(denominator, float3(1e-5, 1e-5, 1e-5)));

    float whitePoint = max(fx.Values[1].x, 1.0);
    float whiteNumerator = whitePoint * (whitePoint + 0.0245786) - 0.000090537;
    float whiteDenominator = whitePoint * (0.983729 * whitePoint + 0.4329510) + 0.238081;
    float whiteScale = saturate(whiteNumerator / max(whiteDenominator, 1e-5));

    mapped = mapped / max(whiteScale, 1e-4);
    return float4(saturate(mapped), 1.0);
}
