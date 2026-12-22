import Common;

[[vk::binding(0, 0)]] ConstantBuffer<CameraData> camera;
[[vk::binding(1, 0)]] ConstantBuffer<ShadowData> shadow;
[[vk::binding(2, 0)]] Texture2D shadowMap;
[[vk::binding(3, 0)]] SamplerComparisonState shadowSampler;
[[vk::binding(4, 0)]] StructuredBuffer<GpuLight> lights;
[[vk::binding(11, 0)]] ConstantBuffer<ClusteredLightConstants> lightGrid;
[[vk::binding(12, 0)]] StructuredBuffer<uint> lightLists;
[[vk::binding(5, 0)]] TextureCube irradianceMap;
[[vk::binding(6, 0)]] TextureCube prefilteredEnvironment;
[[vk::binding(7, 0)]] Texture2D brdfLut;
[[vk::binding(8, 0)]] SamplerState iblSampler;
#if defined(RT_SHADOWS) && RT_SHADOWS
[[vk::binding(9, 0)]] Texture2D<float4> rtShadowVisibility;
[[vk::binding(10, 0)]] ConstantBuffer<RtShadowControl> rtShadowControl;
#endif

[[vk::binding(0, 1)]] ConstantBuffer<MaterialData> material;
[[vk::binding(1, 1)]] Texture2D albedoTexture;
[[vk::binding(2, 1)]] Texture2D metallicTexture;
[[vk::binding(3, 1)]] Texture2D roughnessTexture;
[[vk::binding(4, 1)]] Texture2D normalTexture;
[[vk::binding(5, 1)]] Texture2D ambientOcclusionTexture;
[[vk::binding(6, 1)]] SamplerState materialSampler;
[[vk::binding(7, 1)]] Texture2D emissionTexture;
[[vk::binding(8, 1)]] Texture2D heightTexture;

#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
#include "TerrainLayers.slang"
#include "TerrainDetail.slang"
#endif

#if defined(VIRTUALIZED_GEOMETRY) && VIRTUALIZED_GEOMETRY
#include "VirtualizedGeometry.slang"
#endif

[[vk::push_constant]] ModelConstants pushConstants;
#if defined(TERRAIN_FOLIAGE)
#include "TerrainFoliageTransforms.slang"
#endif
#if defined(MESH_INSTANCING) && MESH_INSTANCING
[[vk::binding(0, 3)]] StructuredBuffer<ModelConstants> instanceModels;
#endif

struct FragmentInput
{
    float4 position : SV_Position;
    float3 worldPosition : WORLD_POSITION;
    float3 normal : NORMAL;
    float3 tangent : TANGENT;
    float handedness : TANGENT_HANDEDNESS;
    float2 uv : TEXCOORD;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float3 terrainPosition : TERRAIN_POSITION;
    float3 terrainNormal : TERRAIN_NORMAL;
#endif
    float4 currentClipPosition : CURRENT_CLIP_POSITION;
    float4 previousClipPosition : PREVIOUS_CLIP_POSITION;
};

[shader("vertex")]
FragmentInput vsMain(VertexInput input, uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    morphTerrainVertex(input, vertexId);
#endif
#if defined(TERRAIN_FOLIAGE)
    return shadeVertex(foliageVertex(input, instanceId), pushConstants);
#elif defined(MESH_INSTANCING) && MESH_INSTANCING
    return shadeVertex(input, instanceModels[instanceId]);
#else
    return shadeVertex(input, pushConstants);
#endif
}

#if defined(VIRTUALIZED_GEOMETRY) && VIRTUALIZED_GEOMETRY
[shader("vertex")]
FragmentInput vsVg(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    return shadeVertex(loadClusterVertex(vertexId, instanceId), pushConstants);
}
#endif

static FragmentInput shadeVertex(VertexInput input, ModelConstants transforms)
{
    FragmentInput output;
    float4 worldPosition = mul(transforms.model, float4(input.position, 1.0));
    output.worldPosition = worldPosition.xyz;
    output.position = mul(camera.viewProjection, worldPosition);
    output.currentClipPosition = output.position;
    output.previousClipPosition = mul(camera.previousViewProjection, mul(transforms.previousModel, float4(input.position, 1.0)));
    float3x3 modelBasis = (float3x3)transforms.model;
    float3 basisX = float3(modelBasis[0][0], modelBasis[1][0], modelBasis[2][0]);
    float3 basisY = float3(modelBasis[0][1], modelBasis[1][1], modelBasis[2][1]);
    float3 basisZ = float3(modelBasis[0][2], modelBasis[1][2], modelBasis[2][2]);
    float3 transformedNormal = cross(basisY, basisZ) * input.normal.x + cross(basisZ, basisX) * input.normal.y + cross(basisX, basisY) * input.normal.z;
    transformedNormal *= determinant(modelBasis) < 0.0 ? -1.0 : 1.0;
    output.normal = dot(transformedNormal, transformedNormal) > 1e-12 ? normalize(transformedNormal) : input.normal;
    float3 worldTangent = mul((float3x3)transforms.model, input.tangent.xyz);
    float3 orthogonalTangent = worldTangent - output.normal * dot(output.normal, worldTangent);
    if (dot(orthogonalTangent, orthogonalTangent) < 1e-8)
    {
        float3 tangentAxis = abs(output.normal.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
        orthogonalTangent = cross(tangentAxis, output.normal);
    }
    output.tangent = normalize(orthogonalTangent);
    output.handedness = input.tangent.w;
    output.uv = input.uv * material.uvScale + material.uvOffset;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    output.terrainPosition = input.position;
    output.terrainNormal = input.normal;
#endif
    return output;
}

#include "CascadedShadowSampling.slang"

float sampleShadowMap(float3 worldPosition, float3 geometryNormal)
{
    float visibility = sampleCascadedVisibility(worldPosition, geometryNormal);
    return saturate(1.0 - (1.0 - visibility) * shadow.lightDirectionAndStrength.w);
}

struct FragmentOutput
{
    float4 color : SV_Target0;
#if defined(TEMPORAL_MRT) && TEMPORAL_MRT && !defined(TRANSPARENT_PASS)
    float4 motion : SV_Target1;
#endif
#if defined(SPECULAR_MRT) && SPECULAR_MRT && !defined(TRANSPARENT_PASS)
#if defined(TEMPORAL_MRT) && TEMPORAL_MRT && !defined(TRANSPARENT_PASS)
    float4 specular : SV_Target2;
    float4 specularResponse : SV_Target3;
    float4 diffuseResponse : SV_Target4;
#else
    float4 specular : SV_Target1;
    float4 specularResponse : SV_Target2;
    float4 diffuseResponse : SV_Target3;
#endif
#endif
#if defined(SSGI_MRT) && SSGI_MRT
#if defined(SPECULAR_MRT) && SPECULAR_MRT
    float4 bounceSource : SV_Target5;
    float4 bounceNormal : SV_Target6;
#else
    float4 diffuseResponse : SV_Target2;
    float4 bounceSource : SV_Target3;
    float4 bounceNormal : SV_Target4;
#endif
#endif
#if defined(SSR_MRT) && SSR_MRT && !defined(TRANSPARENT_PASS)
#if defined(SPECULAR_MRT) && SPECULAR_MRT
#if defined(TEMPORAL_MRT) && TEMPORAL_MRT
#if defined(SSGI_MRT) && SSGI_MRT
    float4 reflectionSurface : SV_Target7;
#else
    float4 reflectionSurface : SV_Target5;
#endif
#else
    float4 reflectionSurface : SV_Target4;
#endif
#else
#if defined(TEMPORAL_MRT) && TEMPORAL_MRT
#if defined(SSGI_MRT) && SSGI_MRT
    float4 reflectionSurface : SV_Target5;
#else
    float4 reflectionSurface : SV_Target2;
#endif
#else
    float4 reflectionSurface : SV_Target1;
#endif
#endif
#endif
};

[shader("fragment")]
FragmentOutput psMain(FragmentInput input, bool isFrontFace : SV_IsFrontFace)
{
    float3 geometryNormal = normalize(input.normal);
    float3 tangent = normalize(input.tangent - geometryNormal * dot(geometryNormal, input.tangent));
    float3 bitangent = normalize(cross(geometryNormal, tangent)) * input.handedness;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    TerrainSurface terrain = sampleTerrain(input.terrainPosition, normalize(input.terrainNormal));
    float3 tangentNormal = terrain.normal;
#else
    float3 tangentNormal = decodeNormalMap(normalTexture.Sample(materialSampler, input.uv).xyz, material.normalScale, material.padding0 > 0.5);
#endif
    float3 normal = normalize(tangent * tangentNormal.x + bitangent * tangentNormal.y + geometryNormal * tangentNormal.z);
#if defined(TERRAIN_FOLIAGE)
    if (!isFrontFace)
#else
    if (!isFrontFace && (material.transparent != 0u || material.opacity < 0.999))
#endif
    {
        geometryNormal = -geometryNormal;
        normal = -normal;
    }
    float3 viewDirection = normalize(camera.cameraPosition - input.worldPosition);

#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float4 albedoSample = float4(terrain.albedo, 1.0);
#else
    float4 albedoSample = albedoTexture.Sample(materialSampler, input.uv);
#endif
#if defined(TERRAIN_FOLIAGE)
    if (material.opacity * albedoSample.a < material.padding1.x)
        discard;
    float baseAlpha = 1.0;
#else
    float baseAlpha = material.transparent != 0u || material.opacity < 0.999
        ? saturate(material.opacity * albedoSample.a) : 1.0;
#if defined(TRANSPARENT_PASS) && TRANSPARENT_PASS
    if (baseAlpha <= 0.0 || baseAlpha >= 0.999)
        discard;
#else
    if (baseAlpha < 0.999)
        discard;
#endif
#endif
    float alpha = baseAlpha;
    float3 albedo = material.albedoColor * albedoSample.rgb;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float metallic = terrain.metallic;
    float roughness = terrain.roughness;
    float ambientOcclusion = terrain.ambientOcclusion;
#else
    float metallic = saturate(material.metallic * metallicTexture.Sample(materialSampler, input.uv)[min(material.metallicChannel, 3u)]);
    float roughness = clamp(material.roughness * roughnessTexture.Sample(materialSampler, input.uv)[min(material.roughnessChannel, 3u)], 0.045, 1.0);
    float sampledAo = ambientOcclusionTexture.Sample(materialSampler, input.uv)[min(material.ambientOcclusionChannel, 3u)];
    float ambientOcclusion = lerp(1.0, sampledAo, saturate(material.aoStrength));
#endif
    float3 fresnelBase = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float fresnel = fresnelBase.r + (1.0 - fresnelBase.r) * pow(1.0 - saturate(dot(normal, viewDirection)), 5.0);
    alpha = saturate(baseAlpha + fresnel * (1.0 - baseAlpha));

    float shadowVisibility = 1.0;
#if defined(RT_SHADOWS) && RT_SHADOWS
    if (rtShadowControl.rasterDisabled == 0u)
#endif
        shadowVisibility = sampleShadowMap(input.worldPosition, geometryNormal);
    float pointShadowVisibility = 1.0;
    uint2 rtPixel = uint2(0u);
#if defined(RT_SHADOWS) && RT_SHADOWS
    if (rtShadowControl.extentX > 0u && rtShadowControl.extentY > 0u)
    {
        uint visibilityWidth;
        uint visibilityHeight;
        rtShadowVisibility.GetDimensions(visibilityWidth, visibilityHeight);
        rtPixel = min(uint2(input.position.xy * float2(visibilityWidth, visibilityHeight) / float2(rtShadowControl.extentX, rtShadowControl.extentY)), uint2(visibilityWidth, visibilityHeight) - 1u);
    }
    if (rtShadowControl.enabled != 0u && shadow.lightIndex >= 0)
    {
        float rtVisibility = rtShadowVisibility.Load(int3(rtPixel, 0)).r;
        rtVisibility = rtVisibility * rtVisibility * (3.0 - 2.0 * rtVisibility);
        shadowVisibility = saturate(1.0 - (1.0 - rtVisibility) * shadow.lightDirectionAndStrength.w);
    }
    if (rtShadowControl.pointLightEnabled != 0u)
        pointShadowVisibility = rtShadowVisibility.Load(int3(rtPixel, 0)).g;
#endif

    float nDotV = saturate(dot(normal, viewDirection));
    float3 environment = environmentLighting(lights, lightGrid);
    float3 irradiance = irradianceMap.SampleLevel(iblSampler, normal, 0).rgb * environment;
    float3 diffuseIndirect = irradiance * albedo * (1.0 - metallic) / 3.14159265;
    float3 reflectionDirection = reflect(-viewDirection, normal);
    float3 prefiltered = prefilteredEnvironment.SampleLevel(iblSampler, reflectionDirection, roughness * 6.0).rgb * environment;
    float2 brdf = brdfLut.SampleLevel(iblSampler, float2(nDotV, roughness), 0).rg;
    float3 specularIndirect = prefiltered * (fresnelBase * brdf.x + brdf.y);
    float3 indirect = diffuseIndirect * ambientOcclusion + specularIndirect;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float3 emissive = terrain.emission;
#else
    float3 emission = material.legacyEmission != 0 ? albedo : material.emissionColor * emissionTexture.Sample(materialSampler, input.uv).rgb;
    float3 emissive = emission * material.emissiveIntensity;
#endif
    float3 diffuseLighting;
    float3 direct = applyLighting(
        input.worldPosition,
        normal,
        viewDirection,
        albedo,
        metallic,
        roughness,
        fresnelBase,
        lights,
        lightLists,
        lightGrid,
        shadow.lightIndex,
        shadowVisibility,
#if defined(RT_SHADOWS) && RT_SHADOWS
        rtShadowControl.pointLightEnabled != 0u ? int(rtShadowControl.pointLightIndex) : -1,
        pointShadowVisibility,
#else
        -1,
        1.0,
#endif
        diffuseLighting);

    float ambientShadowFactor = 1.0;
    float shadowAmount = shadow.lightDirectionAndStrength.w;
    if (shadow.lightIndex >= 0 && shadowAmount > 1.0)
        ambientShadowFactor = saturate(1.0 - (shadowAmount - 1.0) * (1.0 - shadowVisibility) * 0.6);
    float3 color = indirect * ambientShadowFactor + emissive + direct;
    if (lightGrid.counts.w == 2.0)
    {
        uint header = lightLists[clusterListOffset(lightGrid, input.worldPosition)];
        float occupancy = saturate(float(header & ~ClusterOverflow) / float(ClusterListCapacity));
        float3 heat = (header & ClusterOverflow) != 0u
            ? float3(1.0, 0.02, 0.02)
            : lerp(float3(0.02, 0.14, 0.6), float3(1.0, 0.65, 0.02), occupancy);
        color = lerp(color, heat, 0.65);
    }
    if (shadow.debugCascades != 0u && shadowViewDepth(input.worldPosition) < shadow.cameraForwardAndDistance.w)
    {
        uint cascade = shadowCascade(shadowViewDepth(input.worldPosition));
        float3 cascadeColor = cascade == 0u ? float3(1.0, 0.15, 0.15) : cascade == 1u ? float3(0.15, 1.0, 0.15) : cascade == 2u ? float3(0.15, 0.3, 1.0) : float3(1.0, 0.8, 0.15);
        color = lerp(color, cascadeColor, 0.35);
    }
    float2 currentNdc = input.currentClipPosition.xy / max(abs(input.currentClipPosition.w), 1e-6);
    float2 previousNdc = input.previousClipPosition.xy / max(abs(input.previousClipPosition.w), 1e-6);
    FragmentOutput output;
    output.color = float4(color, alpha);
    float linearDepth = length(camera.cameraPosition - input.worldPosition);
#if defined(TEMPORAL_MRT) && TEMPORAL_MRT && !defined(TRANSPARENT_PASS)
    float previousDepth = input.previousClipPosition.z / max(abs(input.previousClipPosition.w), 1e-6);
    output.motion = float4((currentNdc - previousNdc) * 0.5, previousDepth, linearDepth);
#endif
#if defined(SPECULAR_MRT) && SPECULAR_MRT && !defined(TRANSPARENT_PASS)
    output.specular = float4(specularIndirect, ambientOcclusion);
    output.specularResponse = float4(fresnelBase * brdf.x + brdf.y, baseAlpha);
#endif
#if defined(SSGI_MRT) && SSGI_MRT
    output.bounceSource = float4(diffuseLighting + emissive, ambientShadowFactor);
    float previousW = input.previousClipPosition.w;
    float previousReversedDepth = previousW > 0.0 ? (previousW - input.previousClipPosition.z) / previousW : -1.0;
    output.bounceNormal = float4(normal, previousReversedDepth);
#endif
#if (defined(SPECULAR_MRT) && SPECULAR_MRT && !defined(TRANSPARENT_PASS)) || (defined(SSGI_MRT) && SSGI_MRT)
    float3 diffuseAlbedo = albedo * (1.0 - metallic);
    output.diffuseResponse = ambientOcclusion > 0.0
        ? float4(diffuseAlbedo * ambientOcclusion, ambientShadowFactor)
        : float4(diffuseAlbedo, -1.0);
#endif
#if defined(SSR_MRT) && SSR_MRT && !defined(TRANSPARENT_PASS)
    output.reflectionSurface = float4(normalize(normal), roughness);
#endif
    return output;
}
