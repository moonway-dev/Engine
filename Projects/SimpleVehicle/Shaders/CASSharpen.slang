// Bounded cross-kernel adaptive sharpening.
//#param float Strength = 0.5 [0,1] "Sharpening amount"
//#param float Limit = 0.08 [0,0.25] "Allowed local overshoot"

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
    float2 texel = 1.0 / extent;

    float3 center = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float3 north = sceneColor.SampleLevel(linearSampler, input.uv + float2(0.0, -texel.y), 0).rgb;
    float3 south = sceneColor.SampleLevel(linearSampler, input.uv + float2(0.0,  texel.y), 0).rgb;
    float3 east  = sceneColor.SampleLevel(linearSampler, input.uv + float2( texel.x, 0.0), 0).rgb;
    float3 west  = sceneColor.SampleLevel(linearSampler, input.uv + float2(-texel.x, 0.0), 0).rgb;

    float3 localMin = min(center, min(min(north, south), min(east, west)));
    float3 localMax = max(center, max(max(north, south), max(east, west)));
    float3 average = (north + south + east + west) * 0.25;
    float3 sharpened = center + (center - average) * saturate(fx.Values[0].x);
    float limit = max(fx.Values[1].x, 0.0);
    sharpened = clamp(sharpened, localMin - limit, localMax + limit);

    return float4(max(sharpened, float3(0.0, 0.0, 0.0)), 1.0);
}
