// Zoom-style radial blur pulling samples toward a configurable screen-space center.
//#param float Strength = 0.35 [0,1] "Radial blur amount"
//#param float2 Center = (0.5,0.5) [0,1] "Blur origin in UV coordinates"
//#param float Samples = 12.0 [4,24] "Number of radial samples"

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
    float2 center = fx.Values[1].xy;
    float2 delta = center - input.uv;
    int sampleCount = (int)clamp(round(fx.Values[2].x), 4.0, 24.0);

    float3 accumulated = float3(0.0, 0.0, 0.0);
    float weightSum = 0.0;

    for (int i = 0; i < 24; ++i)
    {
        if (i >= sampleCount)
            break;

        float t = (float)i / max((float)(sampleCount - 1), 1.0);
        float weight = 1.0 - 0.35 * t;
        float2 sampleUv = input.uv + delta * (t * saturate(fx.Values[0].x));
        accumulated += sceneColor.SampleLevel(linearSampler, sampleUv, 0).rgb * weight;
        weightSum += weight;
    }

    return float4(accumulated / max(weightSum, 1e-5), 1.0);
}
