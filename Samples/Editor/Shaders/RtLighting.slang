import Common;
import RtData;

[[vk::binding(0, 1)]] StructuredBuffer<RayTracingSurfaceData> surfaces;
[[vk::binding(1, 1)]] StructuredBuffer<RayTracingVertexData> vertices;
[[vk::binding(2, 1)]] StructuredBuffer<uint> indices;
[[vk::binding(3, 1)]] Texture2D materialTextures[RtMaterialTextureCount];
[[vk::binding(4, 1)]] SamplerState materialSampler;

#include "RtTerrain.slang"

struct RtHitPayload
{
    float3 position;
    float distance;
    float3 normal;
    float roughness;
    float3 geometryNormal;
    float metallic;
    float3 albedo;
    float ambientOcclusion;
    float3 emission;
    float footprint;
};

float rtVisibility(RtHitPayload hit, float3 direction, float maximumDistance)
{
    float offset = max(view.settings.y, 1e-4) + max(max(abs(hit.position.x), abs(hit.position.y)), abs(hit.position.z)) * 2e-7;
    float3 normal = dot(hit.geometryNormal, direction) >= 0.0 ? hit.geometryNormal : -hit.geometryNormal;
    RayDesc ray;
    ray.Origin = hit.position + normal * offset;
    ray.Direction = direction;
    ray.TMin = offset;
    ray.TMax = max(maximumDistance - offset * 2.0, offset);
    RtHitPayload payload = (RtHitPayload)0;
    TraceRay(scene, RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_SKIP_CLOSEST_HIT_SHADER,
        RtShadowRayMask, 0, 0, 0, ray, payload);
    return payload.distance < 0.0 ? 1.0 : 0.0;
}

float3 rtEvaluateVisibleLight(RtHitPayload hit, float3 viewDirection, float3 direction,
    float3 radiance, float distance, bool diffuseOnly)
{
    float nDotL = saturate(dot(hit.normal, direction));
    if (nDotL <= 0.0 || rtVisibility(hit, direction, distance) <= 0.0)
        return float3(0.0);
    float3 halfVector = rtSafeNormal(viewDirection + direction, hit.normal);
    float nDotV = saturate(dot(hit.normal, viewDirection));
    float3 fresnelBase = lerp(float3(0.04), hit.albedo, hit.metallic);
    float3 fresnel = fresnelSchlick(saturate(dot(viewDirection, halfVector)), fresnelBase);
    float3 diffuse = (1.0 - fresnel) * (1.0 - hit.metallic) * hit.albedo / 3.14159265;
    float3 specular = diffuseOnly ? float3(0.0)
        : distributionGGX(hit.normal, halfVector, hit.roughness) * geometrySmith(nDotV, nDotL, hit.roughness)
            * fresnel / max(4.0 * nDotV * nDotL, 1e-4);
    return (diffuse + specular) * radiance * nDotL;
}

float3 rtDirectLighting(RtHitPayload hit, float3 viewDirection, inout uint state, bool diffuseOnly)
{
    float3 result = float3(0.0);
    float total = 0.0;
    float selectedWeight = 0.0;
    float3 selectedDirection = float3(0.0);
    float3 selectedRadiance = float3(0.0);
    float selectedDistance = 0.0;
    for (uint index = 0; index < uint(grid.counts.x); index++)
    {
        GpuLight light = lights[index];
        if (light.colorIntensity.w <= 0.0)
            continue;
        float3 direction;
        float attenuation;
        evaluateGpuLight(light, hit.position, direction, attenuation);
        float3 radiance = light.colorIntensity.rgb * light.colorIntensity.w * attenuation;
        if (light.parameters.y < 0.5)
        {
            direction = rtConeDirection(rtSafeNormal(direction, hit.normal), view.lightDirectionAndAngularRadius.w,
                float2(rtRandom(state), rtRandom(state)));
            result += rtEvaluateVisibleLight(hit, viewDirection, direction, radiance,
                view.cameraPositionAndMaxDistance.w, diffuseOnly);
            continue;
        }
        float weight = max(max(abs(radiance.x), abs(radiance.y)), abs(radiance.z)) * saturate(dot(hit.normal, direction));
        if (weight <= 0.0)
            continue;
        total += weight;
        if (rtRandom(state) * total < weight)
        {
            selectedWeight = weight;
            selectedDirection = direction;
            selectedRadiance = radiance;
            selectedDistance = length(light.positionRange.xyz - hit.position);
        }
    }
    if (selectedWeight > 0.0)
        result += rtEvaluateVisibleLight(hit, viewDirection, selectedDirection,
            (selectedRadiance / selectedWeight) * total, selectedDistance, diffuseOnly);
    return result;
}

float4 rtSampleMaterial(uint index, float2 uv, float footprint)
{
    uint resource = NonUniformResourceIndex(index);
    uint width, height, levels;
    materialTextures[resource].GetDimensions(0u, width, height, levels);
    float lod = clamp(log2(max(1.0, footprint * float(max(width, height)))), 0.0, float(levels - 1u));
    return materialTextures[resource].SampleLevel(materialSampler, uv, lod);
}

[shader("closesthit")]
void closestHitMain(inout RtHitPayload payload, BuiltInTriangleIntersectionAttributes attributes)
{
    RayTracingSurfaceData surface = surfaces[InstanceID()];
    uint indexBase = surface.indexOffset + PrimitiveIndex() * 3u;
    RayTracingVertexData v0 = vertices[surface.vertexOffset + indices[indexBase]];
    RayTracingVertexData v1 = vertices[surface.vertexOffset + indices[indexBase + 1u]];
    RayTracingVertexData v2 = vertices[surface.vertexOffset + indices[indexBase + 2u]];
    float3 barycentric = float3(1.0 - attributes.barycentrics.x - attributes.barycentrics.y, attributes.barycentrics);
    float2 uv = (v0.uv.xy * barycentric.x + v1.uv.xy * barycentric.y + v2.uv.xy * barycentric.z) * surface.material.uvScale + surface.material.uvOffset;
    float3 p0 = mul(surface.model, float4(v0.position.xyz, 1.0)).xyz;
    float3 p1 = mul(surface.model, float4(v1.position.xyz, 1.0)).xyz;
    float3 p2 = mul(surface.model, float4(v2.position.xyz, 1.0)).xyz;
    float3 faceNormal = rtSafeNormal(cross(p1 - p0, p2 - p0), -WorldRayDirection());
    float3 hitPosition = WorldRayOrigin() + WorldRayDirection() * RayTCurrent();
    float projectionScale = max(view.extentAndFrame.y * abs(view.viewProjection[1][1]), 1.0);
    float footprint = max(payload.footprint, 2.0 * length(hitPosition - view.cameraPositionAndMaxDistance.xyz) / projectionScale);
    float3 edge0 = p1 - p0;
    float3 edge1 = p2 - p0;
    float2 uv0 = (v1.uv.xy - v0.uv.xy) * surface.material.uvScale;
    float2 uv1 = (v2.uv.xy - v0.uv.xy) * surface.material.uvScale;
    float area = length(cross(edge0, edge1));
    float uvRate = area > 1e-10 ? (length(uv0) * length(edge1) + length(uv1) * length(edge0)) / area : 0.0;
    float uvFootprint = footprint * uvRate / max(0.2, abs(dot(faceNormal, WorldRayDirection())));
    float3 localNormal = v0.normal.xyz * barycentric.x + v1.normal.xyz * barycentric.y + v2.normal.xyz * barycentric.z;
    float3 geometryNormal = rtSafeNormal(mul(transpose((float3x3)surface.inverseModel), localNormal), faceNormal);
    float4 localTangent = v0.tangent * barycentric.x + v1.tangent * barycentric.y + v2.tangent * barycentric.z;
    float3 transformedTangent = mul((float3x3)surface.model, localTangent.xyz);
    float3 fallbackTangent;
    float3 fallbackBitangent;
    rtBasis(geometryNormal, fallbackTangent, fallbackBitangent);
    float3 tangent = rtSafeNormal(transformedTangent - geometryNormal * dot(geometryNormal, transformedTangent), fallbackTangent);
    float handedness = localTangent.w < 0.0 ? -1.0 : 1.0;
    float3 bitangent = normalize(cross(geometryNormal, tangent)) * handedness;
    TerrainSurface terrain = (TerrainSurface)0;
    bool terrainSurface = surface.padding != 0u;
    if (terrainSurface)
    {
        float3 localPosition = v0.position.xyz * barycentric.x + v1.position.xyz * barycentric.y + v2.position.xyz * barycentric.z;
        float3 inverseX = mul((float3x3)surface.inverseModel, float3(1.0, 0.0, 0.0));
        float3 inverseY = mul((float3x3)surface.inverseModel, float3(0.0, 1.0, 0.0));
        float3 inverseZ = mul((float3x3)surface.inverseModel, float3(0.0, 0.0, 1.0));
        float localScale = max(length(inverseX), max(length(inverseY), length(inverseZ)));
        terrain = sampleRayTerrain(surface.padding - 1u, localPosition, normalize(localNormal), footprint * localScale);
    }
    float3 tangentNormal = terrainSurface ? terrain.normal : decodeNormalMap(rtSampleMaterial(surface.textureOffset + 3u, uv, uvFootprint).xyz, surface.material.normalScale, surface.material.padding0 > 0.5);
    float3 normal = rtSafeNormal(tangent * tangentNormal.x + bitangent * tangentNormal.y + geometryNormal * tangentNormal.z, geometryNormal);
    if (dot(normal, -WorldRayDirection()) < 0.0)
        normal = -normal;
    if (dot(faceNormal, -WorldRayDirection()) < 0.0)
        faceNormal = -faceNormal;
    payload.position = hitPosition;
    payload.footprint = footprint;
    payload.distance = RayTCurrent();
    payload.normal = normal;
    payload.geometryNormal = faceNormal;
    if (!terrainSurface)
    {
    payload.albedo = surface.material.albedoColor * rtSampleMaterial(surface.textureOffset, uv, uvFootprint).rgb;
    payload.metallic = saturate(surface.material.metallic * rtSampleMaterial(surface.textureOffset + 1u, uv, uvFootprint)[min(surface.material.metallicChannel, 3u)]);
    payload.roughness = clamp(surface.material.roughness * rtSampleMaterial(surface.textureOffset + 2u, uv, uvFootprint)[min(surface.material.roughnessChannel, 3u)], 0.045, 1.0);
    float sampledAo = rtSampleMaterial(surface.textureOffset + 4u, uv, uvFootprint)[min(surface.material.ambientOcclusionChannel, 3u)];
    payload.ambientOcclusion = lerp(1.0, sampledAo, saturate(surface.material.aoStrength));
    float3 emission = surface.material.legacyEmission != 0u ? payload.albedo
        : surface.material.emissionColor * rtSampleMaterial(surface.textureOffset + 5u, uv, uvFootprint).rgb;
    payload.emission = emission * surface.material.emissiveIntensity;
    }
    else
    {
        payload.albedo = terrain.albedo;
        payload.metallic = terrain.metallic;
        payload.roughness = terrain.roughness;
        payload.ambientOcclusion = terrain.ambientOcclusion;
        payload.emission = terrain.emission;
    }
}
