import Common;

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

struct ParticlePush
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

struct ParticleInstance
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

[[vk::binding(0, 0)]] ConstantBuffer<ParticleFrameData> frame;
[[vk::binding(1, 0)]] Texture2D albedoTexture;
[[vk::binding(2, 0)]] SamplerState materialSampler;
[[vk::binding(3, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(4, 0)]] StructuredBuffer<ParticleInstance> instances;
[[vk::binding(5, 0)]] StructuredBuffer<GpuLight> lights;
[[vk::binding(6, 0)]] ConstantBuffer<ClusteredLightConstants> grid;
[[vk::binding(7, 0)]] StructuredBuffer<uint> clusterLists;
[[vk::push_constant]] ParticlePush push;

struct ParticleVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float3 worldPosition : TEXCOORD1;
    float2 quad : TEXCOORD2;
};

float3 safeNormalize(float3 value, float3 fallback)
{
    float lengthSquared = dot(value, value);
    return lengthSquared > 1e-10 ? value * rsqrt(lengthSquared) : fallback;
}

[shader("vertex")]
ParticleVertexOutput vsMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    ParticleInstance instance = instances[push.instanceOffset + instanceId];
    float3 center = instance.positionSize.xyz;
    float sizeX = max(instance.sizeRotation.x, 0.0);
    float sizeY = max(instance.sizeRotation.y, 0.0);
    float3 velocity = instance.velocity.xyz;
    float3 toCamera = safeNormalize(frame.cameraPosition.xyz - center, frame.cameraForward.xyz);
    float3 right = frame.cameraRight.xyz;
    float3 up = frame.cameraUp.xyz;

    if (push.alignment == 1)
    {
        right = float3(1.0, 0.0, 0.0);
        up = float3(0.0, 1.0, 0.0);
    }
    else if (push.alignment == 2)
    {
        right = push.emitterRight;
        up = push.emitterUp;
    }
    else if (push.alignment == 4)
    {
        float3 direction = safeNormalize(velocity, frame.cameraUp.xyz);
        right = safeNormalize(cross(direction, toCamera), frame.cameraRight.xyz);
        up = direction;
    }

    if (push.renderMode == 1)
    {
        float speed = length(velocity);
        float3 direction = safeNormalize(velocity, up);
        right = safeNormalize(cross(direction, toCamera), frame.cameraRight.xyz);
        up = direction;
        sizeY = max(sizeX * speed * push.velocityScale * push.lengthScale, sizeY);
        sizeX = max(sizeX * 0.5, 0.0001);
    }
    else if (push.renderMode == 2)
    {
        up = float3(0.0, 1.0, 0.0);
        right = safeNormalize(cross(up, toCamera), frame.cameraRight.xyz);
    }
    else if (push.renderMode == 3)
    {
        up = float3(0.0, 1.0, 0.0);
        right = safeNormalize(cross(up, toCamera), frame.cameraRight.xyz);
    }

    float2 corner = float2((vertexId << 1) & 2, vertexId & 2) - 1.0;
    float2 quad = corner - float2(push.pivotX, push.pivotY) * 2.0 + 1.0;
    float roll = instance.positionSize.w;
    if (push.renderMode == 1)
        roll = 0.0;
    float cosRoll = cos(roll);
    float sinRoll = sin(roll);
    float2 rotated = float2(quad.x * cosRoll - quad.y * sinRoll, quad.x * sinRoll + quad.y * cosRoll);

    float3 world = center
        + right * (rotated.x * sizeX * 0.5)
        + up * (rotated.y * sizeY * 0.5);

    float2 uv = corner * 0.5 + 0.5;
    if (push.flipMode == 1)
        uv.x = 1.0 - uv.x;
    else if (push.flipMode == 2)
        uv.y = 1.0 - uv.y;

    ParticleVertexOutput output;
    output.position = mul(frame.viewProjection, float4(world, 1.0));
    output.uv = instance.uvRect.xy + uv * instance.uvRect.zw;
    output.color = instance.color;
    output.worldPosition = world;
    output.quad = corner;
    return output;
}

float3 billboardNormal(float2 quad, float3 right, float3 up, float3 forward, float normalDirection)
{
    float sphere = sqrt(saturate(1.0 - dot(quad, quad)));
    float3 flatNormal = forward;
    float3 sphereNormal = normalize(right * quad.x + up * quad.y + forward * sphere);
    return normalize(lerp(sphereNormal, flatNormal, saturate(normalDirection)));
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
float4 psMain(ParticleVertexOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy);
    float depth = sceneDepth.Load(int3(pixel, 0));
    if (input.position.z > depth + 1e-6)
        discard;

    float4 color = albedoTexture.Sample(materialSampler, input.uv) * input.color;
    color.a *= push.opacity;
    if (push.lighting == 1)
    {
        float3 normal = billboardNormal(input.quad, frame.cameraRight.xyz, frame.cameraUp.xyz, frame.cameraForward.xyz, push.normalDirection);
        color.rgb = shadeLit(color.rgb, normal, input.worldPosition);
    }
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