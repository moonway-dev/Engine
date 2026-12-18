#include "TerrainSurface.slang"

[[vk::binding(0, 2)]] Texture2DArray<float4> terrainWeights;
[[vk::binding(1, 2)]] StructuredBuffer<TerrainLayerData> terrainLayers;
[[vk::binding(2, 2)]] Texture2DArray<float4> terrainTextures[TERRAIN_TEXTURE_COUNT];
[[vk::binding(3, 2)]] SamplerState terrainSampler;
[[vk::binding(4, 2)]] ConstantBuffer<TerrainLayerConstants> terrainConstants;

float4 sampleTerrainTexture(uint reference, float2 uv, float2 uvDx, float2 uvDy)
{
    uint selected = reference >> 16u;
    float slice = float(reference & 65535u);
    float4 result = float4(0.0);
    [ForceUnroll]
    for (uint bank = 0u; bank < TERRAIN_TEXTURE_COUNT; bank++)
    {
        [branch]
        if (bank == selected)
            result = terrainTextures[bank].SampleGrad(terrainSampler, float3(uv, slice), uvDx, uvDy);
    }
    return result;
}

float4 sampleTerrainProjected(uint reference, float3 position, float3 axes, float4 mapping, float variation, float3 dx, float3 dy)
{
    float4 result = float4(0.0);
    for (uint axis = 0u; axis < 3u; axis++)
    {
        if (axes[axis] <= 0.0)
            continue;
        float2 uv = terrainProjectionUv(position, axis) * mapping.xy + mapping.zw;
        float4 value = sampleTerrainTexture(reference, uv, terrainProjectionUv(dx, axis) * mapping.xy, terrainProjectionUv(dy, axis) * mapping.xy);
        if (variation > 0.0)
            value = lerp(value, sampleTerrainTexture(reference, terrainRotateUv(uv) + float2(0.314, 0.617), terrainRotateUv(terrainProjectionUv(dx, axis) * mapping.xy), terrainRotateUv(terrainProjectionUv(dy, axis) * mapping.xy)), terrainVariation(uv, variation));
        result += value * axes[axis];
    }
    return result;
}

TerrainSurface sampleTerrain(float3 position, float3 normal)
{
    TerrainSurface result = (TerrainSurface)0;
    float2 weightUv = terrainWeightUv(position.xz, terrainConstants);
    float3 positionDx = ddx(position);
    float3 positionDy = ddy(position);
    float3 axes = terrainProjection(normal, terrainConstants.surface.y);
    float slope = terrainSlopeBlend(normal, terrainConstants);
    float total = 0.0;
    [loop]
    for (uint groupIndex = 0u; groupIndex < (terrainConstants.layerCount + 3u) / 4u; groupIndex++)
    {
        float4 group = float4(0.0);
        if (terrainConstants.autoTexture.w < 0.5)
            group = terrainSampleWeightGroup(terrainWeights, terrainSampler, weightUv, groupIndex, terrainConstants);
        [ForceUnroll]
        for (uint channel = 0u; channel < 4u; channel++)
        {
            uint layer = groupIndex * 4u + channel;
            float weight = terrainConstants.autoTexture.w > 0.5
                ? terrainHeightWeight(position.y, layer, terrainConstants) : group[channel];
            weight = lerp(weight, layer == uint(terrainConstants.slope.z) ? 1.0 : 0.0, slope);
            [branch]
            if (layer >= terrainConstants.layerCount || weight <= 0.0)
                continue;
            TerrainLayerData properties = terrainLayers[layer];
            if (terrainConstants.surface.x > 0.0)
                weight = terrainMicroWeight(weight, sampleTerrainProjected(properties.textures1.w, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy).r, terrainConstants.surface.x);
            accumulateTerrain(result, properties, position, weight,
                sampleTerrainProjected(properties.textures0.x, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy),
                sampleTerrainProjected(properties.textures0.y, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy),
                sampleTerrainProjected(properties.textures0.z, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy),
                sampleTerrainProjected(properties.textures0.w, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy),
                sampleTerrainProjected(properties.textures1.x, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy),
                sampleTerrainProjected(properties.textures1.y, position, axes, properties.uvScaleOffset, terrainConstants.surface.z, positionDx, positionDy));
            total += weight;
        }
    }
    return normalizeTerrain(result, total);
}
