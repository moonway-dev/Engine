// CRT scanlines with optional low-amplitude animated flicker.
//#param float Strength = 0.25 [0,1] "Scanline darkness"
//#param float Frequency = 1.0 [0.25,4] "Scanline density multiplier"
//#param float Flicker = 0.0 [0,0.2] "Animated brightness variation"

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
    float scanPhase = input.uv.y * max(fx.Globals.z, 1.0) * max(fx.Values[1].x, 0.01) * 3.14159265;
    float scan = 0.5 + 0.5 * cos(scanPhase);
    float scanFactor = 1.0 - saturate(fx.Values[0].x) * (1.0 - scan);

    float flickerWave = 0.5 + 0.5 * sin(fx.Globals.x * 31.0);
    float flickerFactor = 1.0 - saturate(fx.Values[2].x) * flickerWave;

    return float4(color * scanFactor * flickerFactor, 1.0);
}
