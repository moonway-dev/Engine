// Pixel-block quantization in screen-pixel units.
//#param float PixelSize = 4.0 [1,32] "Pixel block size in screen pixels"
//#param float Blend = 1.0 [0,1] "Blend with the original image"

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
    float2 extent = float2(max(fx.Globals.y, 1.0), max(fx.Globals.z, 1.0));
    float pixelSize = max(fx.Values[0].x, 1.0);
    float2 blockSize = float2(pixelSize, pixelSize);
    float2 snapped = (floor(input.uv * extent / blockSize) + float2(0.5, 0.5)) * blockSize / extent;
    snapped = saturate(snapped);

    float3 original = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    float3 pixelated = sceneColor.SampleLevel(linearSampler, snapped, 0).rgb;

    return float4(lerp(original, pixelated, saturate(fx.Values[1].x)), 1.0);
}
