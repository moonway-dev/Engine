struct TerrainLayerData
{
    float4 albedoMetallic;
    float4 emissionRoughness;
    float4 uvScaleOffset;
    float4 normalAoEmissionLegacy;
    uint4 channels;
    uint4 textures0;
    uint4 textures1;
};

struct TerrainLayerConstants
{
    float2 size;
    uint layerCount;
    uint weightResolution;
    float4 autoTexture;
};

struct TerrainSurface
{
    float3 albedo;
    float metallic;
    float3 normal;
    float roughness;
    float ambientOcclusion;
    float3 emission;
};

float2 terrainWeightUv(float2 position, TerrainLayerConstants parameters)
{
    float resolution = float(parameters.weightResolution);
    return saturate(position / max(parameters.size, float2(1e-6))) * ((resolution - 1.0) / resolution) + 0.5 / resolution;
}

float terrainHeightWeight(float height, uint layer, TerrainLayerConstants parameters)
{
    float position = (height - parameters.autoTexture.x) / parameters.autoTexture.y;
    uint lower = uint(clamp(floor(position), 0.0, float(parameters.layerCount - 1u)));
    uint upper = min(lower + 1u, parameters.layerCount - 1u);
    float fraction = saturate((height - (parameters.autoTexture.x + float(lower + 1u) * parameters.autoTexture.y)
        + parameters.autoTexture.z) / parameters.autoTexture.z);
    return layer == lower ? 1.0 - (upper == lower ? 0.0 : fraction) : layer == upper ? fraction : 0.0;
}

void accumulateTerrain(inout TerrainSurface result, TerrainLayerData properties, float3 position, float weight,
    float4 albedoSample, float4 metallicSample, float4 roughnessSample, float4 normalSample, float4 aoSample, float4 emissionSample)
{
    float3 albedo = albedoSample.rgb * properties.albedoMetallic.rgb;
    if (properties.channels.w != 0u)
    {
        float checker = fmod(floor(position.x / 8.0) + floor(position.z / 8.0), 2.0) == 0.0 ? 0.97 : 0.78;
        albedo = float3(checker);
    }
    float metallic = metallicSample[min(properties.channels.x, 3u)] * properties.albedoMetallic.a;
    float roughness = roughnessSample[min(properties.channels.y, 3u)] * properties.emissionRoughness.a;
    float3 normal = decodeNormalMap(normalSample.xyz, properties.normalAoEmissionLegacy.x);
    float ao = aoSample[min(properties.channels.z, 3u)];
    float3 emission = properties.normalAoEmissionLegacy.w > 0.5 ? albedo : properties.emissionRoughness.rgb * emissionSample.rgb;
    result.albedo += albedo * weight;
    result.metallic += metallic * weight;
    result.roughness += roughness * weight;
    result.normal += normal * weight;
    result.ambientOcclusion += lerp(1.0, ao, saturate(properties.normalAoEmissionLegacy.y)) * weight;
    result.emission += emission * properties.normalAoEmissionLegacy.z * weight;
}

TerrainSurface normalizeTerrain(TerrainSurface result, float total)
{
    float inverse = rcp(max(total, 1e-6));
    result.albedo *= inverse;
    result.metallic = saturate(result.metallic * inverse);
    result.roughness = clamp(result.roughness * inverse, 0.045, 1.0);
    result.normal = normalize(result.normal * inverse + float3(0.0, 0.0, 1e-6));
    result.ambientOcclusion *= inverse;
    result.emission *= inverse;
    return result;
}
