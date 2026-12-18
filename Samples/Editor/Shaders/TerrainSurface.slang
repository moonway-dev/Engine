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
    float4 surface;
    float4 slope;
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

float4 terrainAtlasTexel(Texture2DArray<float4> atlas, uint2 texel, uint group, TerrainLayerConstants parameters)
{
    uint columns = (parameters.weightResolution + 63u) / 64u;
    uint groups = (parameters.layerCount + 3u) / 4u;
    uint2 block = texel / 64u;
    uint blockIndex = block.y * columns + block.x;
    uint entry = blockIndex * groups + group;
    uint3 metadata = uint3(round(atlas.Load(int4(int2(entry % 1024u, entry / 1024u), 0, 0)).rgb * 255.0));
    uint address = metadata.x | (metadata.y << 8u);
    if (address == 0u)
        return float4(group == 0u && metadata.z == 0u ? 1.0 : 0.0, 0.0, 0.0, 0.0);
    uint index = address - 1u;
    uint rows = (columns * columns * groups + 1023u) / 1024u;
    uint2 address2D = uint2(index % 16u * 64u, rows + index / 16u * 64u) + texel % 64u;
    return atlas.Load(int4(int2(address2D), 0, 0));
}

float4 terrainSampleWeightGroup(Texture2DArray<float4> map, SamplerState sampler, float2 uv, uint group, TerrainLayerConstants parameters)
{
    if (parameters.surface.w < 0.5)
        return map.SampleLevel(sampler, float3(uv, float(group)), 0.0);
    float2 samplePosition = clamp(uv * float(parameters.weightResolution) - 0.5, 0.0, float(parameters.weightResolution - 1u));
    uint2 lo = uint2(samplePosition);
    uint2 hi = min(lo + 1u, parameters.weightResolution - 1u);
    float2 fraction = samplePosition - float2(lo);
    float4 a = lerp(terrainAtlasTexel(map, lo, group, parameters), terrainAtlasTexel(map, uint2(hi.x, lo.y), group, parameters), fraction.x);
    float4 b = lerp(terrainAtlasTexel(map, uint2(lo.x, hi.y), group, parameters), terrainAtlasTexel(map, hi, group, parameters), fraction.x);
    return lerp(a, b, fraction.y);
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

float3 terrainProjection(float3 normal, float influence)
{
    float3 axes = pow(abs(normal), 4.0);
    return lerp(float3(0.0, 1.0, 0.0), axes / max(dot(axes, float3(1.0)), 1e-6), influence);
}

float terrainSlopeBlend(float3 normal, TerrainLayerConstants parameters)
{
    if (parameters.slope.w < 0.5)
        return 0.0;
    return smoothstep(parameters.slope.x, parameters.slope.y, degrees(acos(saturate(normal.y))));
}

float terrainMicroWeight(float weight, float height, float influence)
{
    return weight * exp2((saturate(height) - 0.5) * 6.0 * influence);
}

float2 terrainProjectionUv(float3 position, uint axis)
{
    return axis == 0u ? position.zy : axis == 1u ? position.xz : position.xy;
}

float2 terrainRotateUv(float2 uv)
{
    return float2(-uv.y, uv.x) * 0.73;
}

float terrainVariation(float2 uv, float influence)
{
    return influence * (0.5 + 0.5 * sin(dot(uv, float2(0.53, 0.31))));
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
    float3 normal = decodeNormalMap(normalSample.xyz, properties.normalAoEmissionLegacy.x, properties.textures1.z != 0u);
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
