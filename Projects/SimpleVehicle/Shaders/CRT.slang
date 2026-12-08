// CRT-style curved screen with scanlines, subtle RGB fringing and edge falloff.
//#param float Curvature = 0.08 [0,0.25] "Barrel curvature"
//#param float ScanlineStrength = 0.22 [0,1] "Scanline darkness"
//#param float Chromatic = 0.002 [0,0.02] "RGB channel separation"
//#param float Vignette = 0.25 [0,1] "Edge darkening"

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
    float2 warped = p * (1.0 + fx.Values[0].x * radiusSquared);
    float2 uv = warped * 0.5 + float2(0.5, 0.5);

    if (any(uv < float2(0.0, 0.0)) || any(uv > float2(1.0, 1.0)))
        return float4(0.0, 0.0, 0.0, 1.0);

    float2 channelOffset = (uv - float2(0.5, 0.5)) * fx.Values[2].x;
    float3 color = sceneColor.SampleLevel(linearSampler, uv, 0).rgb;
    color.r = sceneColor.SampleLevel(linearSampler, uv + channelOffset, 0).r;
    color.b = sceneColor.SampleLevel(linearSampler, uv - channelOffset, 0).b;

    float scanPhase = input.uv.y * max(fx.Globals.z, 1.0) * 3.14159265;
    float scan = 1.0 - saturate(fx.Values[1].x) * (0.5 + 0.5 * cos(scanPhase));
    float edge = saturate(1.0 - radiusSquared * 0.45);
    edge = edge * edge;
    color *= scan * lerp(1.0, edge, saturate(fx.Values[3].x));

    return float4(color, 1.0);
}
