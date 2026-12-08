// Radial barrel or pincushion lens distortion with zoom compensation.
//#param float Distortion = 0.12 [-0.5,0.5] "Positive barrel, negative pincushion"
//#param float Zoom = 1.0 [0.8,1.3] "Zoom compensation for warped borders"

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
    float2 p = (input.uv - float2(0.5, 0.5)) * 2.0;
    float radiusSquared = dot(p, p);
    float zoom = max(fx.Values[1].x, 0.01);
    float2 warped = p * (1.0 + fx.Values[0].x * radiusSquared) / zoom;
    float2 uv = warped * 0.5 + float2(0.5, 0.5);

    if (any(uv < float2(0.0, 0.0)) || any(uv > float2(1.0, 1.0)))
        return float4(0.0, 0.0, 0.0, 1.0);

    return float4(sceneColor.SampleLevel(linearSampler, uv, 0).rgb, 1.0);
}
