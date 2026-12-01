//#param float Intensity = 0.3 [0,1] "Film grain strength"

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

float noise(float2 seed)
{
    return frac(sin(dot(seed, float2(12.9898, 78.233))) * 43758.5453);
}

[shader("fragment")]
float4 psMain(FullscreenVertexOutput input) : SV_Target
{
    uint width;
    uint height;
    sceneColor.GetDimensions(width, height);
    float intensity = saturate(fx.Values[0].x);
    float3 color = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float grain = noise(input.uv * float2(width, height) + fx.Globals.x * 137.0) - 0.5;
    color += grain * intensity * 0.12;
    return float4(color, 1.0);
}
