//#param float Intensity = 0 [0,1] "How strongly the backdrop is blurred"
//#param float Radius = 6 [0,40] "Blur radius in screen pixels"
//#param float Darken = 0.35 [0,1] "Backdrop darkening toward the edges"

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
    uint width;
    uint height;
    sceneColor.GetDimensions(width, height);
    float2 extent = float2(max(width, 1u), max(height, 1u));
    float intensity = saturate(fx.Values[0].x);
    float radius = max(fx.Values[1].x, 0.0);
    float darken = saturate(fx.Values[2].x);
    float2 uv = input.uv;
    float3 color = sceneColor.SampleLevel(linearSampler, uv, 0).rgb;
    if (intensity <= 0.0001 || radius <= 0.0001)
        return float4(color, 1.0);
    float2 texel = radius / extent;
    float3 accumulated = color * 0.4;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(1.0, 0.0) * texel, 0).rgb;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(-1.0, 0.0) * texel, 0).rgb;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(0.0, 1.0) * texel, 0).rgb;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(0.0, -1.0) * texel, 0).rgb;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(1.55, 1.55) * texel, 0).rgb * 0.6;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(-1.55, 1.55) * texel, 0).rgb * 0.6;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(1.55, -1.55) * texel, 0).rgb * 0.6;
    accumulated += sceneColor.SampleLevel(linearSampler, uv + float2(-1.55, -1.55) * texel, 0).rgb * 0.6;
    float3 blurred = accumulated / 6.8;
    float3 result = lerp(color, blurred, intensity);
    float2 centered = (uv - 0.5) * 2.0;
    float falloff = smoothstep(0.25, 1.25, length(centered));
    result *= 1.0 - darken * intensity * falloff;
    return float4(result, 1.0);
}
