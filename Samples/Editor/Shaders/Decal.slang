#include "DecalLighting.slang"
struct ParticleFrameData
{
    float4x4 viewProjection;
    float4x4 previousViewProjection;
    float4x4 inverseViewProjection;
    float4 cameraPosition;
    float4 cameraRight;
    float4 cameraUp;
    float4 cameraForward;
    float4 extent;
};

struct DecalPush
{
    float4x4 worldToDecal;
    float4 color;
    float4 projection;
    float4 surface;
    float4 sun;
};

[[vk::binding(0, 0)]] ConstantBuffer<ParticleFrameData> frame;
[[vk::binding(1, 0)]] Texture2D decalTexture;
[[vk::binding(2, 0)]] SamplerState decalSampler;
[[vk::binding(3, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(4, 0)]] Texture2D normalTexture;
[[vk::binding(5, 0)]] Texture2D roughnessTexture;
[[vk::binding(6, 0)]] Texture2D metallicTexture;
[[vk::push_constant]] DecalPush decal;

[shader("vertex")]
float4 vsMain(uint vertexId : SV_VertexID) : SV_Position
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    return float4(uv * 2.0 - 1.0, 0.0, 1.0);
}

[shader("fragment")]
float4 psMain(float4 position : SV_Position) : SV_Target
{
    float depth = sceneDepth.Load(int3(int2(position.xy), 0));
    if (depth >= 1.0)
        discard;
    float2 uv = position.xy / frame.extent.xy;
    float4 world = mul(frame.inverseViewProjection, float4(uv * 2.0 - 1.0, depth, 1.0));
    float3 worldPosition = world.xyz / world.w;
    float3 local = mul(decal.worldToDecal, float4(worldPosition, 1.0)).xyz;
    float4 color = decalTexture.Sample(decalSampler, local.xz + 0.5) * decal.color;
    float3 normal = normalize(cross(ddx(worldPosition), ddy(worldPosition)));
    float alignment = abs(dot(normal, decal.projection.xyz));
    float threshold = min(decal.projection.w, 0.9999);
    float fade = smoothstep(threshold, min(threshold + 0.1, 1.0), alignment);
    if (any(abs(local) > 0.5))
        discard;
    float2 materialUv = local.xz + 0.5;
    float3 mapped = normalTexture.Sample(decalSampler, materialUv).xyz * 2.0 - 1.0;
    if (decal.sun.w > 0.5)
        mapped.z = sqrt(saturate(1.0 - dot(mapped.xy, mapped.xy)));
    mapped.xy *= decal.surface.x;
    float3 tangent = cross(decal.projection.xyz, float3(0.0, 0.0, 1.0));
    if (dot(tangent, tangent) < 0.01) tangent = cross(decal.projection.xyz, float3(1.0, 0.0, 0.0));
    tangent = normalize(tangent);
    float3 bitangent = normalize(cross(decal.projection.xyz, tangent));
    float3 perturbed = normalize(tangent * mapped.x + bitangent * mapped.y + decal.projection.xyz * mapped.z);
    float roughness = saturate(decal.surface.y * roughnessTexture.Sample(decalSampler, materialUv).r);
    float metallic = saturate(decal.surface.z * metallicTexture.Sample(decalSampler, materialUv).r);
    float3 viewDirection = normalize(frame.cameraPosition.xyz - worldPosition);
    color.a *= fade;
    if (color.a <= 0.001) discard;
    float4 baseNormal = surfaceNormalRoughness.Load(int3(int2(position.xy), 0));
    if (decal.surface.w > 0.0 && dot(baseNormal.xyz, baseNormal.xyz) > 0.1)
    {
        color.rgb = shadeSurfaceDecal(worldPosition, normal, perturbed, viewDirection, color.rgb, metallic, roughness, color.a, position.xy);
        color.a = 1.0;
    }
    else color.rgb = lerp(color.rgb, shadeDecal(worldPosition, normal, perturbed, viewDirection, color.rgb, metallic, clamp(roughness, 0.045, 1.0), position.xy), decal.surface.w);
    return color;
}
