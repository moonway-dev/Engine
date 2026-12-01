//#param float Strength = 0.6 [0,1] "Trail strength from camera and object motion"
//#param float MaxLength = 24 [1,64] "Longest trail in screen pixels"
//#require motion

[[vk::binding(0, 0)]] Texture2D<float4> sceneColor;
[[vk::binding(2, 0)]] Texture2D<float4> sceneMotion;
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
    float2 extent = float2(max(width, 1u), max(height, 1u));
    float strength = saturate(fx.Values[0].x);
    float maxLength = max(fx.Values[1].x, 0.0);
    float2 uv = input.uv;
    float3 color = sceneColor.SampleLevel(linearSampler, uv, 0).rgb;
    float2 motionPixels = sceneMotion.SampleLevel(linearSampler, uv, 0).xy * extent * strength;
    if (!all(isfinite(motionPixels)))
        return float4(color, 1.0);
    float pixelLength = length(motionPixels);
    if (pixelLength > maxLength && pixelLength > 1e-6)
        motionPixels *= maxLength / pixelLength;
    if (pixelLength > 0.25)
    {
        const int taps = 8;
        float2 trail = motionPixels / extent;
        float dither = noise(uv * extent + fx.Globals.x * 71.0);
        float3 accumulated = color;
        for (int tap = 0; tap < taps; tap++)
        {
            float t = (tap + 0.5 + dither * 0.5) / taps;
            accumulated += sceneColor.SampleLevel(linearSampler, uv - trail * t, 0).rgb;
        }
        color = accumulated / (taps + 1);
    }
    return float4(color, 1.0);
}
