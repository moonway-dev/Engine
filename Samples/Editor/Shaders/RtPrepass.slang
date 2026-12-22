import Common;

#ifdef RT_GI_SURFACE
#include "RtGiSurface.slang"
#endif

[[vk::binding(0, 0)]] ConstantBuffer<CameraData> camera;
[[vk::binding(0, 1)]] ConstantBuffer<MaterialData> material;
#if defined(TERRAIN_FOLIAGE)
[[vk::binding(1, 1)]] Texture2D albedoTexture;
#endif
[[vk::binding(3, 1)]] Texture2D roughnessTexture;
[[vk::binding(4, 1)]] Texture2D normalTexture;
[[vk::binding(6, 1)]] SamplerState materialSampler;
#if defined(VIRTUALIZED_GEOMETRY) && VIRTUALIZED_GEOMETRY
[[vk::binding(8, 1)]] Texture2D heightTexture;
#include "VirtualizedGeometry.slang"
#endif

#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
#include "TerrainLayers.slang"
#include "TerrainDetail.slang"
#endif

[[vk::push_constant]] ModelConstants pushConstants;
#if defined(TERRAIN_FOLIAGE)
#include "TerrainFoliageTransforms.slang"
#endif

struct FragmentInput
{
    float4 position : SV_Position;
    float3 normal : NORMAL;
    float3 tangent : TANGENT;
    float handedness : TANGENT_HANDEDNESS;
    float2 uv : TEXCOORD;
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float3 terrainPosition : TERRAIN_POSITION;
    float3 terrainNormal : TERRAIN_NORMAL;
#endif
    float3 worldPosition : WORLD_POSITION;
    float4 currentClipPosition : CURRENT_CLIP_POSITION;
    float4 previousClipPosition : PREVIOUS_CLIP_POSITION;
};

struct FragmentOutput
{
    float4 normalRoughness : SV_Target0;
    float4 motion : SV_Target1;
#ifdef RT_GI_SURFACE
    float4 giSurface : SV_Target2;
#endif
};

static FragmentInput shadeVertex(VertexInput input)
{
    FragmentInput output;
    float4 worldPosition = mul(pushConstants.model, float4(input.position, 1.0));
    output.position = mul(camera.viewProjection, worldPosition);
    output.worldPosition = worldPosition.xyz;
    output.currentClipPosition = output.position;
    output.previousClipPosition = mul(camera.previousViewProjection, mul(pushConstants.previousModel, float4(input.position, 1.0)));
    float3x3 modelBasis = (float3x3)pushConstants.model;
    float3 basisX = float3(modelBasis[0][0], modelBasis[1][0], modelBasis[2][0]);
    float3 basisY = float3(modelBasis[0][1], modelBasis[1][1], modelBasis[2][1]);
    float3 basisZ = float3(modelBasis[0][2], modelBasis[1][2], modelBasis[2][2]);
    float3 transformedNormal = cross(basisY, basisZ) * input.normal.x + cross(basisZ, basisX) * input.normal.y + cross(basisX, basisY) * input.normal.z;
    transformedNormal *= determinant(modelBasis) < 0.0 ? -1.0 : 1.0;
    output.normal = dot(transformedNormal, transformedNormal) > 1e-12 ? normalize(transformedNormal) : input.normal;
    float3 worldTangent = mul(modelBasis, input.tangent.xyz);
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

[shader("vertex")]
FragmentInput vsMain(VertexInput input, uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    morphTerrainVertex(input, vertexId);
#endif
#if defined(TERRAIN_FOLIAGE)
    return shadeVertex(foliageVertex(input, instanceId));
#else
    return shadeVertex(input);
#endif
}

#if defined(VIRTUALIZED_GEOMETRY) && VIRTUALIZED_GEOMETRY
[shader("vertex")]
FragmentInput vsVg(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    return shadeVertex(loadClusterVertex(vertexId, instanceId));
}
#endif

[shader("fragment")]
#if defined(TERRAIN_FOLIAGE)
FragmentOutput psMain(FragmentInput input, bool isFrontFace : SV_IsFrontFace)
#else
FragmentOutput psMain(FragmentInput input)
#endif
{
#if defined(TERRAIN_FOLIAGE)
    if (material.opacity * albedoTexture.Sample(materialSampler, input.uv).a < material.padding1.x)
        discard;
#endif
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
    {
        geometryNormal = -geometryNormal;
        normal = -normal;
    }
#endif
#if defined(TERRAIN_LAYERED) && TERRAIN_LAYERED
    float roughness = terrain.roughness;
#else
    float roughness = clamp(material.roughness * roughnessTexture.Sample(materialSampler, input.uv)[min(material.roughnessChannel, 3u)], 0.045, 1.0);
#endif
    FragmentOutput output;
    output.normalRoughness = float4(normal, roughness);
    float2 currentNdc = input.currentClipPosition.xy / max(abs(input.currentClipPosition.w), 1e-6);
    float2 previousNdc = input.previousClipPosition.xy / max(abs(input.previousClipPosition.w), 1e-6);
    float previousW = input.previousClipPosition.w;
    float previousDepth = previousW > 0.0 ? (previousW - input.previousClipPosition.z) / previousW : -1.0;
    output.motion = float4((currentNdc - previousNdc) * 0.5, previousDepth, length(camera.cameraPosition - input.worldPosition));
#ifdef RT_GI_SURFACE
    float3 faceNormal = cross(ddx(input.worldPosition), ddy(input.worldPosition));
    float normalLengthSquared = dot(faceNormal, faceNormal);
    faceNormal = normalLengthSquared > 1e-24 ? faceNormal * rsqrt(normalLengthSquared) : geometryNormal;
    if (dot(faceNormal, camera.cameraPosition - input.worldPosition) < 0.0)
        faceNormal = -faceNormal;
    output.giSurface = float4(input.worldPosition, giPackFaceNormal(faceNormal));
#endif
    return output;
}
