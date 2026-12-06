import Common;

#include "ParticleMeshRotation.slang"

struct ParticleShadowPush
{
    float4x4 lightViewProjection;
    uint instanceOffset;
    float alphaCutoff;
    float opacity;
    uint padding1;
    float3 lightRight;
    float padding2;
    float3 lightUp;
    float padding3;
};

struct ParticleShadowInstance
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

[[vk::binding(0, 0)]] Texture2D albedoTexture;
[[vk::binding(1, 0)]] SamplerState materialSampler;
[[vk::binding(2, 0)]] StructuredBuffer<ParticleShadowInstance> instances;
[[vk::push_constant]] ParticleShadowPush push;

struct ParticleShadowOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

[shader("vertex")]
ParticleShadowOutput vsMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    ParticleShadowInstance instance = instances[push.instanceOffset + instanceId];
    float3 center = instance.positionSize.xyz;
    float sizeX = max(instance.sizeRotation.x, 0.0);
    float sizeY = max(instance.sizeRotation.y, 0.0);
    float2 corner = float2((vertexId << 1) & 2, vertexId & 2) - 1.0;
    float roll = instance.positionSize.w;
    float cosRoll = cos(roll);
    float sinRoll = sin(roll);
    float2 rotated = float2(corner.x * cosRoll - corner.y * sinRoll, corner.x * sinRoll + corner.y * cosRoll);
    float3 world = center
        + push.lightRight * (rotated.x * sizeX * 0.5)
        + push.lightUp * (rotated.y * sizeY * 0.5);

    ParticleShadowOutput output;
    output.position = mul(push.lightViewProjection, float4(world, 1.0));
    output.color = instance.color;
    output.uv = instance.uvRect.xy + (corner * 0.5 + 0.5) * instance.uvRect.zw;
    return output;
}

[shader("vertex")]
ParticleShadowOutput vsMesh(VertexInput input, uint instanceId : SV_InstanceID)
{
    ParticleShadowInstance instance = instances[push.instanceOffset + instanceId];
    float3 world = instance.positionSize.xyz
        + mul(eulerMatrix(instance.rotationEuler.xyz), input.position * instance.sizeRotation.xyz);
    ParticleShadowOutput output;
    output.position = mul(push.lightViewProjection, float4(world, 1.0));
    output.color = instance.color;
    output.uv = instance.uvRect.xy + input.uv * instance.uvRect.zw;
    return output;
}

struct ParticleShadowTrailVertex
{
    float3 position : POSITION;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

[shader("vertex")]
ParticleShadowOutput vsTrail(ParticleShadowTrailVertex input)
{
    ParticleShadowOutput output;
    output.position = mul(push.lightViewProjection, float4(input.position, 1.0));
    output.color = input.color;
    output.uv = input.uv;
    return output;
}

[shader("fragment")]
void psMain(ParticleShadowOutput input)
{
    float4 color = albedoTexture.Sample(materialSampler, input.uv) * input.color;
    if (color.a * push.opacity < push.alphaCutoff)
        discard;
}