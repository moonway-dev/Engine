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
[[vk::binding(5, 0)]] ConstantBuffer<LightsInput> lights;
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

float3x3 eulerMatrix(float3 angles)
{
    float cx = cos(angles.x);
    float sx = sin(angles.x);
    float cy = cos(angles.y);
    float sy = sin(angles.y);
    float cz = cos(angles.z);
    float sz = sin(angles.z);
    float3x3 rx = float3x3(1.0, 0.0, 0.0, 0.0, cx, -sx, 0.0, sx, cx);
    float3x3 ry = float3x3(cy, 0.0, sy, 0.0, 1.0, 0.0, -sy, 0.0, cy);
    float3x3 rz = float3x3(cz, -sz, 0.0, sz, cz, 0.0, 0.0, 0.0, 1.0);
    return mul(rz, mul(ry, rx));
}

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
    uint count = min(lights.count, 8u);
    for (uint index = 0u; index < count; index++)
    {
        LightInput light = lights.lights[index];
        float3 toLight;
        float attenuation = 1.0;
        if (light.type == 0.0)
        {
            toLight = -light.directionOrPosition;
        }
        else
        {
            float3 offset = light.directionOrPosition - position;
            float distance = length(offset);
            toLight = distance > 1e-5 ? offset / distance : float3(0.0, 1.0, 0.0);
            attenuation = saturate(1.0 - distance / max(light.range, 0.0001));
            attenuation *= attenuation;
        }
        float ndotl = saturate(dot(normal, toLight));
        result += albedo * light.color * (light.intensity * ndotl * attenuation);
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