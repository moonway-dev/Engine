// Stylized green phosphor night vision with screen-space sensor noise.
//#param float Intensity = 1.0 [0,1] "Effect blend"
//#param float Gain = 1.8 [0.5,4] "Luminance gain"
//#param float Noise = 0.04 [0,0.2] "Sensor noise strength"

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
    float3 source = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float luminance = dot(source, float3(0.2126, 0.7152, 0.0722)) * fx.Values[1].x;

    float2 pixel = floor(input.uv * float2(max(fx.Globals.y, 1.0), max(fx.Globals.z, 1.0)));
    float seed = dot(pixel + fx.Globals.w, float2(12.9898, 78.233));
    float noise = frac(sin(seed) * 43758.5453) - 0.5;

    float2 centered = (input.uv - float2(0.5, 0.5)) * 2.0;
    float vignette = saturate(1.0 - dot(centered, centered) * 0.35);
    float signal = saturate(luminance + noise * fx.Values[2].x) * vignette;
    float3 vision = signal * float3(0.12, 1.0, 0.28);

    return float4(lerp(source, vision, saturate(fx.Values[0].x)), 1.0);
}
