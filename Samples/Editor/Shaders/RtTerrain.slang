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

TerrainSurface sampleRayTerrain(uint index, float3 position, float footprint)
{
    RayTracingTerrainData terrain = terrains[index];
    TerrainLayerConstants parameters = terrain.parameters;
    TerrainSurface result = (TerrainSurface)0;
    float2 weightUv = terrainWeightUv(position.xz, parameters);
    float total = 0.0;
    [loop]
    for (uint groupIndex = 0u; groupIndex < (parameters.layerCount + 3u) / 4u; groupIndex++)
    {
        float4 group = float4(0.0);
        if (parameters.autoTexture.w < 0.5)
            group = terrainTextures[NonUniformResourceIndex(terrain.weightTexture)].SampleLevel(materialSampler, float3(weightUv, float(groupIndex)), 0.0);
        [unroll]
        for (uint channel = 0u; channel < 4u; channel++)
        {
            uint layer = groupIndex * 4u + channel;
            float weight = parameters.autoTexture.w > 0.5 ? terrainHeightWeight(position.y, layer, parameters) : group[channel];
            [branch]
            if (layer >= parameters.layerCount || weight <= 0.0)
                continue;
            TerrainLayerData properties = terrainLayers[terrain.layerOffset + layer];
            float2 uv = position.xz * properties.uvScaleOffset.xy + properties.uvScaleOffset.zw;
            float uvFootprint = footprint * max(abs(properties.uvScaleOffset.x), abs(properties.uvScaleOffset.y));
            accumulateTerrain(result, properties, position, weight,
                sampleRayTerrainTexture(properties.textures0.x, uv, uvFootprint),
                sampleRayTerrainTexture(properties.textures0.y, uv, uvFootprint),
                sampleRayTerrainTexture(properties.textures0.z, uv, uvFootprint),
                sampleRayTerrainTexture(properties.textures0.w, uv, uvFootprint),
                sampleRayTerrainTexture(properties.textures1.x, uv, uvFootprint),
                sampleRayTerrainTexture(properties.textures1.y, uv, uvFootprint));
            total += weight;
        }
    }
    return normalizeTerrain(result, total);
}
