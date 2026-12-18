#include "TerrainSurface.slang"

#ifndef RT_TERRAIN_TEXTURE_COUNT
#define RT_TERRAIN_TEXTURE_COUNT 32
#endif

struct RayTracingTerrainData
{
    TerrainLayerConstants parameters;
    uint layerOffset;
    uint weightTexture;
    uint2 padding;
};

[[vk::binding(5, 1)]] StructuredBuffer<TerrainLayerData> terrainLayers;
[[vk::binding(6, 1)]] StructuredBuffer<RayTracingTerrainData> terrains;
[[vk::binding(7, 1)]] Texture2DArray<float4> terrainTextures[RT_TERRAIN_TEXTURE_COUNT];

float4 sampleRayTerrainTexture(uint reference, float2 uv, float footprint)
{
    uint bank = NonUniformResourceIndex(reference >> 16u);
    uint width, height, slices, levels;
    terrainTextures[bank].GetDimensions(0u, width, height, slices, levels);
    float mip = clamp(log2(max(footprint * float(max(width, height)), 1.0)), 0.0, float(levels - 1u));
    return terrainTextures[bank].SampleLevel(materialSampler, float3(uv, float(reference & 65535u)), mip);
}

float4 sampleRayTerrainProjected(uint reference, float3 position, float3 axes, float4 mapping, float variation, float footprint)
{
    float4 result = float4(0.0);
    for (uint axis = 0u; axis < 3u; axis++)
    {
        if (axes[axis] <= 0.0)
            continue;
        float2 uv = terrainProjectionUv(position, axis) * mapping.xy + mapping.zw;
        float4 value = sampleRayTerrainTexture(reference, uv, footprint);
        if (variation > 0.0)
            value = lerp(value, sampleRayTerrainTexture(reference, terrainRotateUv(uv) + float2(0.314, 0.617), footprint * 0.73), terrainVariation(uv, variation));
        result += value * axes[axis];
    }
    return result;
}

TerrainSurface sampleRayTerrain(uint index, float3 position, float3 normal, float footprint)
{
    RayTracingTerrainData terrain = terrains[index];
    TerrainLayerConstants parameters = terrain.parameters;
    TerrainSurface result = (TerrainSurface)0;
    float2 weightUv = terrainWeightUv(position.xz, parameters);
    float3 axes = terrainProjection(normal, parameters.surface.y);
    float slope = terrainSlopeBlend(normal, parameters);
    float total = 0.0;
    [loop]
    for (uint groupIndex = 0u; groupIndex < (parameters.layerCount + 3u) / 4u; groupIndex++)
    {
        float4 group = float4(0.0);
        if (parameters.autoTexture.w < 0.5)
            group = terrainSampleWeightGroup(terrainTextures[NonUniformResourceIndex(terrain.weightTexture)], materialSampler, weightUv, groupIndex, parameters);
        [unroll]
        for (uint channel = 0u; channel < 4u; channel++)
        {
            uint layer = groupIndex * 4u + channel;
            float weight = parameters.autoTexture.w > 0.5 ? terrainHeightWeight(position.y, layer, parameters) : group[channel];
            weight = lerp(weight, layer == uint(parameters.slope.z) ? 1.0 : 0.0, slope);
            [branch]
            if (layer >= parameters.layerCount || weight <= 0.0)
                continue;
            TerrainLayerData properties = terrainLayers[terrain.layerOffset + layer];
            float uvFootprint = footprint * max(abs(properties.uvScaleOffset.x), abs(properties.uvScaleOffset.y));
            if (parameters.surface.x > 0.0)
                weight = terrainMicroWeight(weight, sampleRayTerrainProjected(properties.textures1.w, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint).r, parameters.surface.x);
            accumulateTerrain(result, properties, position, weight,
                sampleRayTerrainProjected(properties.textures0.x, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint),
                sampleRayTerrainProjected(properties.textures0.y, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint),
                sampleRayTerrainProjected(properties.textures0.z, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint),
                sampleRayTerrainProjected(properties.textures0.w, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint),
                sampleRayTerrainProjected(properties.textures1.x, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint),
                sampleRayTerrainProjected(properties.textures1.y, position, axes, properties.uvScaleOffset, parameters.surface.z, uvFootprint));
            total += weight;
        }
    }
    return normalizeTerrain(result, total);
}
