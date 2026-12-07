import Common;

struct ParticleMeshFrameData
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

struct ParticleMeshPush
{
    uint instanceOffset;
    uint renderMode;
    uint alignment;
    uint lighting;
    float velocityScale;
    float lengthScale;
    float softDistance;
    float opacity;
    float minParticleSize;
    float maxParticleSize;
    float pivotX;
    float pivotY;
    float cameraScale;
    uint flipMode;
    float normalDirection;
    uint padding0;
    float3 emitterRight;
    float padding1;
    float3 emitterUp;
    float padding2;
    float3 emitterForward;
    float padding3;
};

struct ParticleMeshInstance
{
    float4 positionSize;
    float4 sizeRotation;
    float4 color;
    float4 uvRect;
    float4 velocity;
    float4 rotationEuler;
    float4 custom0;
    float4 custom1;
    float4 previousPosition;
};

[[vk::binding(0, 0)]] ConstantBuffer<ParticleMeshFrameData> frame;
[[vk::binding(1, 0)]] Texture2D albedoTexture;
[[vk::binding(2, 0)]] SamplerState materialSampler;
[[vk::binding(3, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(4, 0)]] StructuredBuffer<ParticleMeshInstance> instances;
[[vk::binding(5, 0)]] StructuredBuffer<GpuLight> lights;
[[vk::binding(6, 0)]] ConstantBuffer<ClusteredLightConstants> grid;
[[vk::binding(7, 0)]] StructuredBuffer<uint> clusterLists;
[[vk::push_constant]] ParticleMeshPush push;

struct MeshVertexInput
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float2 uv : TEXCOORD0;
    float4 tangent : TANGENT;
};

struct MeshVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float3 worldPosition : TEXCOORD1;
    float3 normal : NORMAL;
};

#include "ParticleMeshRotation.slang"

[shader("vertex")]
MeshVertexOutput vsMain(MeshVertexInput input, uint instanceId : SV_InstanceID)
{
    ParticleMeshInstance instance = instances[push.instanceOffset + instanceId];
    float3 angles = instance.rotationEuler.xyz;
    float3x3 rotation = eulerMatrix(angles);
    float3 local = input.position * instance.sizeRotation.xyz;
    float3 world = instance.positionSize.xyz + mul(rotation, local);

    MeshVertexOutput output;
    output.position = mul(frame.viewProjection, float4(world, 1.0));
    output.uv = instance.uvRect.xy + input.uv * instance.uvRect.zw;
    output.color = instance.color;
    output.worldPosition = world;
    output.normal = normalize(mul(rotation, input.normal));
    return output;
}

float3 shadeLit(float3 albedo, float3 normal, float3 position)
{
    float3 result = albedo * 0.12;
    uint offset = clusterListOffset(grid, position);
    uint count = grid.counts.w > 0.5 ? ClusterOverflow : clusterLists[offset];
    uint directionalCount = uint(grid.counts.y);
    uint totalCount = uint(grid.counts.x);
    uint iterations = (count & ClusterOverflow) != 0u ? totalCount : directionalCount + count;
    for (uint index = 0u; index < iterations; index++)
    {
        uint lightIndex = (count & ClusterOverflow) != 0u || index < directionalCount
            ? index : clusterLists[offset + 1u + index - directionalCount];
        GpuLight light = lights[lightIndex];
        float3 toLight;
        float attenuation;
        evaluateGpuLight(light, position, toLight, attenuation);
        float ndotl = saturate(dot(normal, toLight));
        result += albedo * light.colorIntensity.rgb * (light.colorIntensity.w * ndotl * attenuation);
    }
    return result;
}

[shader("fragment")]
float4 psMain(MeshVertexOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy);
    float depth = sceneDepth.Load(int3(pixel, 0));
    if (input.position.z > depth + 1e-6)
        discard;

    float4 color = albedoTexture.Sample(materialSampler, input.uv) * input.color;
    color.a *= push.opacity;
    if (push.lighting == 1)
        color.rgb = shadeLit(color.rgb, normalize(input.normal), input.worldPosition);
    if (push.softDistance > 1e-5)
    {
        float2 screenUv = input.position.xy / frame.extent.xy;
        float4 ndc = float4(screenUv * 2.0 - 1.0, depth, 1.0);
        float4 world = mul(frame.inverseViewProjection, ndc);
        float3 sceneWorld = world.xyz / world.w;
        float sceneDistance = length(sceneWorld - frame.cameraPosition.xyz);
        float particleDistance = length(input.worldPosition - frame.cameraPosition.xyz);
        color.a *= saturate((sceneDistance - particleDistance) / push.softDistance);
    }
    color.a = saturate(color.a);
    return color;
}