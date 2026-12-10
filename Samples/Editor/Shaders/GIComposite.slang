[[vk::binding(0, 0)]] Texture2D<float4> sceneColor;
[[vk::binding(1, 0)]] Texture2D<float4> giColor;
[[vk::binding(2, 0)]] RWTexture2D<float4> compositeOutput;
[[vk::binding(3, 0)]] Texture2D<float4> diffuseResponse;
[[vk::binding(4, 0)]] Texture2D<float4> normalRoughness;
[[vk::binding(5, 0)]] TextureCube<float4> irradianceMap;
[[vk::binding(6, 0)]] SamplerState iblSampler;

struct GiCompositeConstants
{
    uint2 extent;
    float intensity;
    uint mode;
};
[[vk::push_constant]] GiCompositeConstants constants;

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 pixel = dispatchThreadId.xy;
    if (any(pixel >= constants.extent))
        return;
    float4 color = sceneColor.Load(int3(pixel, 0));
    if (constants.mode == 2u)
    {
        compositeOutput[pixel] = color;
        return;
    }
    float4 gi = giColor.Load(int3(pixel, 0));
    if (constants.mode == 1u)
    {
        float3 normal = normalRoughness.Load(int3(pixel, 0)).xyz;
        if (gi.a < 0.0 || !all(isfinite(gi)) || !(dot(normal, normal) > 1e-6))
        {
            compositeOutput[pixel] = color;
            return;
        }
        float4 material = diffuseResponse.Load(int3(pixel, 0));
        if (material.a < 0.0)
        {
            compositeOutput[pixel] = float4(max(color.rgb, 0.0), color.a);
            return;
        }
        float3 sky = irradianceMap.SampleLevel(iblSampler, normalize(normal), 0).rgb * (1.0 / 3.14159265);
        float3 skyContribution = min(max(color.rgb, 0.0), sky * material.rgb * material.a);
        float3 bounce = max(gi.rgb, 0.0) * material.rgb * max(constants.intensity, 0.0);
        compositeOutput[pixel] = float4(max(color.rgb - skyContribution * saturate(gi.a * constants.intensity), 0.0) + bounce, color.a);
        return;
    }
    compositeOutput[pixel] = float4(max(color.rgb + gi.rgb * constants.intensity, float3(0.0)), color.a);
}
