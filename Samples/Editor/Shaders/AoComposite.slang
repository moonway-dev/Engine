[[vk::binding(0, 0)]] Texture2D<float4> sourceColor;
[[vk::binding(1, 0)]] Texture2D<float4> ambientOcclusion;
[[vk::binding(2, 0)]] RWTexture2D<float4> outputColor;
[[vk::push_constant]] AoCompositeConstants constants;

struct AoCompositeConstants
{
    uint2 extent;
    float intensity;
    uint enabled;
};

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 pixel = dispatchThreadId.xy;
    if (any(pixel >= constants.extent))
        return;
    float4 color = sourceColor.Load(int3(pixel, 0));
    if (constants.enabled == 0u)
    {
        outputColor[pixel] = color;
        return;
    }
    float ao = saturate(ambientOcclusion.Load(int3(pixel, 0)).r);
    float factor = lerp(1.0, ao, max(constants.intensity, 0.0));
    outputColor[pixel] = float4(max(color.rgb * factor, 0.0), color.a);
}
