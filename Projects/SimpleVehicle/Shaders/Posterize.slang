// Color posterization with optional 2x2 ordered dithering.
//#param float Levels = 6.0 [2,32] "Number of tonal levels per channel"
//#param float Dither = 0.0 [0,1] "Ordered dither amount"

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
    float2 pixel = floor(input.position.xy);
    float checker = frac((pixel.x + pixel.y) * 0.5);
    float dither = (checker - 0.25) * 2.0;

    float levels = max(round(fx.Values[0].x), 2.0);
    color += dither * fx.Values[1].x / levels;
    color = saturate(color);
    color = floor(color * (levels - 1.0) + 0.5) / (levels - 1.0);

    return float4(color, 1.0);
}
