import Common;
[[vk::binding(0,1)]] ConstantBuffer<ShadowData> shadow;
[[vk::binding(1,1)]] Texture2D shadowMap;
[[vk::binding(2,1)]] SamplerComparisonState shadowSampler;
[[vk::binding(3,1)]] StructuredBuffer<GpuLight> lights;
[[vk::binding(4,1)]] ConstantBuffer<ClusteredLightConstants> lightGrid;
[[vk::binding(5,1)]] StructuredBuffer<uint> lightLists;
[[vk::binding(6,1)]] TextureCube irradianceMap;
[[vk::binding(7,1)]] TextureCube prefilteredEnvironment;
[[vk::binding(8,1)]] Texture2D brdfLut;
[[vk::binding(9,1)]] SamplerState iblSampler;
#if defined(DECAL_RT) && DECAL_RT
[[vk::binding(10,1)]] Texture2D<float4> rtShadowVisibility;
[[vk::binding(11,1)]] ConstantBuffer<RtShadowControl> rtShadowControl;
#endif
[[vk::binding(12,1)]] Texture2D<float4> surfaceNormalRoughness;
[[vk::binding(13,1)]] Texture2D<float4> surfaceAlbedoMetallic;
#include "CascadedShadowSampling.slang"
float3 shadeDecal(float3 worldPosition, float3 geometryNormal, float3 normal, float3 viewDirection, float3 albedo, float metallic, float roughness, float2 pixel)
{
    float shadowVisibility = saturate(1.0 - (1.0 - sampleCascadedVisibility(worldPosition, geometryNormal)) * shadow.lightDirectionAndStrength.w);
    int pointIndex = -1;
    float pointVisibility = 1.0;
#if defined(DECAL_RT) && DECAL_RT
    if (rtShadowControl.rasterDisabled != 0u) shadowVisibility = 1.0;
    if (rtShadowControl.extentX > 0u && rtShadowControl.extentY > 0u)
    {
        uint width, height;
        rtShadowVisibility.GetDimensions(width, height);
        uint2 coord = min(uint2(pixel * float2(width, height) / float2(rtShadowControl.extentX, rtShadowControl.extentY)), uint2(width, height) - 1u);
        float4 visibility = rtShadowVisibility.Load(int3(coord, 0));
        if (rtShadowControl.enabled != 0u && shadow.lightIndex >= 0)
        {
            float v = visibility.r * visibility.r * (3.0 - 2.0 * visibility.r);
            shadowVisibility = saturate(1.0 - (1.0 - v) * shadow.lightDirectionAndStrength.w);
        }
        if (rtShadowControl.pointLightEnabled != 0u) { pointIndex = int(rtShadowControl.pointLightIndex); pointVisibility = visibility.g; }
    }
#endif
    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float3 diffuseLighting;
    float3 direct = applyLighting(worldPosition, normal, viewDirection, albedo, metallic, roughness, f0, lights, lightLists, lightGrid, shadow.lightIndex, shadowVisibility, pointIndex, pointVisibility, diffuseLighting);
    float ndv = saturate(dot(normal, viewDirection));
    float3 diffuse = irradianceMap.SampleLevel(iblSampler, normal, 0).rgb * albedo * (1.0 - metallic) / 3.14159265;
    float3 reflected = prefilteredEnvironment.SampleLevel(iblSampler, reflect(-viewDirection, normal), roughness * 6.0).rgb;
    float2 brdf = brdfLut.SampleLevel(iblSampler, float2(ndv, roughness), 0).rg;
    return direct + (diffuse + reflected * (f0 * brdf.x + brdf.y)) * environmentLighting(lights, lightGrid);
}

float3 shadeSurfaceDecal(float3 worldPosition, float3 geometryNormal, float3 decalNormal, float3 viewDirection, float3 decalAlbedo, float decalMetallic, float decalRoughness, float alpha, float2 pixel)
{
    float4 baseNormalRoughness = surfaceNormalRoughness.Load(int3(int2(pixel), 0));
    float4 baseAlbedoMetallic = surfaceAlbedoMetallic.Load(int3(int2(pixel), 0));
    float3 baseNormal = dot(baseNormalRoughness.xyz, baseNormalRoughness.xyz) > 0.1 ? normalize(baseNormalRoughness.xyz) : geometryNormal;
    float3 mixedNormal = normalize(lerp(baseNormal, decalNormal, alpha));
    float3 mixedAlbedo = lerp(baseAlbedoMetallic.rgb, decalAlbedo, alpha);
    float mixedMetallic = lerp(baseAlbedoMetallic.a, decalMetallic, alpha);
    float mixedRoughness = lerp(baseNormalRoughness.a, decalRoughness, alpha);
    return shadeDecal(worldPosition, geometryNormal, mixedNormal, viewDirection, mixedAlbedo, mixedMetallic, clamp(mixedRoughness, 0.045, 1.0), pixel);
}
