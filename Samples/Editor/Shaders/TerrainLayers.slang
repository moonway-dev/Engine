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

TerrainSurface sampleTerrain(float3 position)
{
    TerrainSurface result = (TerrainSurface)0;
    float2 weightUv = terrainWeightUv(position.xz, terrainConstants);
    float2 positionDx = ddx(position.xz);
    float2 positionDy = ddy(position.xz);
    float total = 0.0;
    [loop]
    for (uint groupIndex = 0u; groupIndex < (terrainConstants.layerCount + 3u) / 4u; groupIndex++)
    {
        float4 group = float4(0.0);
        if (terrainConstants.autoTexture.w < 0.5)
            group = terrainWeights.SampleLevel(terrainSampler, float3(weightUv, float(groupIndex)), 0.0);
        [ForceUnroll]
        for (uint channel = 0u; channel < 4u; channel++)
        {
            uint layer = groupIndex * 4u + channel;
            float weight = terrainConstants.autoTexture.w > 0.5
                ? terrainHeightWeight(position.y, layer, terrainConstants) : group[channel];
            [branch]
            if (layer >= terrainConstants.layerCount || weight <= 0.0)
                continue;
            TerrainLayerData properties = terrainLayers[layer];
            float2 uv = position.xz * properties.uvScaleOffset.xy + properties.uvScaleOffset.zw;
            float2 uvDx = positionDx * properties.uvScaleOffset.xy;
            float2 uvDy = positionDy * properties.uvScaleOffset.xy;
            accumulateTerrain(result, properties, position, weight,
                sampleTerrainTexture(properties.textures0.x, uv, uvDx, uvDy),
                sampleTerrainTexture(properties.textures0.y, uv, uvDx, uvDy),
                sampleTerrainTexture(properties.textures0.z, uv, uvDx, uvDy),
                sampleTerrainTexture(properties.textures0.w, uv, uvDx, uvDy),
                sampleTerrainTexture(properties.textures1.x, uv, uvDx, uvDy),
                sampleTerrainTexture(properties.textures1.y, uv, uvDx, uvDy));
            total += weight;
        }
    }
    return normalizeTerrain(result, total);
}
