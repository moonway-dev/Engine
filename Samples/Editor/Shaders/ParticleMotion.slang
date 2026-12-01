struct ParticleMotionFrameData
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

struct ParticleMotionPush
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

struct ParticleMotionInstance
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

[[vk::binding(0, 0)]] ConstantBuffer<ParticleMotionFrameData> frame;
[[vk::binding(1, 0)]] Texture2D albedoTexture;
[[vk::binding(2, 0)]] SamplerState materialSampler;
[[vk::binding(3, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(4, 0)]] StructuredBuffer<ParticleMotionInstance> instances;
[[vk::push_constant]] ParticleMotionPush push;

struct ParticleMotionOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float4 currentClip : TEXCOORD0;
    float3 previousWorld : TEXCOORD1;
    float3 world : TEXCOORD2;
    float2 uv : TEXCOORD3;
};

float3 motionSafeNormalize(float3 value, float3 fallback)
{
    float lengthSquared = dot(value, value);
    return lengthSquared > 1e-10 ? value * rsqrt(lengthSquared) : fallback;
}

[shader("vertex")]
ParticleMotionOutput vsMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    ParticleMotionInstance instance = instances[push.instanceOffset + instanceId];
    float3 center = instance.positionSize.xyz;
    float sizeX = max(instance.sizeRotation.x, 0.0);
    float sizeY = max(instance.sizeRotation.y, 0.0);
    float3 velocity = instance.velocity.xyz;
    float3 toCamera = motionSafeNormalize(frame.cameraPosition.xyz - center, frame.cameraForward.xyz);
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
        float3 direction = motionSafeNormalize(velocity, frame.cameraUp.xyz);
        right = motionSafeNormalize(cross(direction, toCamera), frame.cameraRight.xyz);
        up = direction;
    }

    if (push.renderMode == 1)
    {
        float speed = length(velocity);
        float3 direction = motionSafeNormalize(velocity, up);
        right = motionSafeNormalize(cross(direction, toCamera), frame.cameraRight.xyz);
        up = direction;
        sizeY = max(sizeX * speed * push.velocityScale * push.lengthScale, sizeY);
        sizeX = max(sizeX * 0.5, 0.0001);
    }
    else if (push.renderMode == 2 || push.renderMode == 3)
    {
        up = float3(0.0, 1.0, 0.0);
        right = motionSafeNormalize(cross(up, toCamera), frame.cameraRight.xyz);
    }

    float2 corner = float2((vertexId << 1) & 2, vertexId & 2) - 1.0;
    float2 quad = corner - float2(push.pivotX, push.pivotY) * 2.0 + 1.0;
    float roll = push.renderMode == 1 ? 0.0 : instance.positionSize.w;
    float cosRoll = cos(roll);
    float sinRoll = sin(roll);
    float2 rotated = float2(quad.x * cosRoll - quad.y * sinRoll, quad.x * sinRoll + quad.y * cosRoll);

    float3 world = center
        + right * (rotated.x * sizeX * 0.5)
        + up * (rotated.y * sizeY * 0.5);
    float3 previousCenter = instance.previousPosition.xyz;
    float3 previousWorld = previousCenter
        + right * (rotated.x * sizeX * 0.5)
        + up * (rotated.y * sizeY * 0.5);

    ParticleMotionOutput output;
    output.position = mul(frame.viewProjection, float4(world, 1.0));
    output.color = instance.color;
    output.currentClip = output.position;
    output.previousWorld = previousWorld;
    output.world = world;
    output.uv = instance.uvRect.xy + (corner * 0.5 + 0.5) * instance.uvRect.zw;
    return output;
}

[shader("fragment")]
float4 psMain(ParticleMotionOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy);
    float depth = sceneDepth.Load(int3(pixel, 0));
    if (input.position.z > depth + 1e-6)
        discard;

    float4 color = albedoTexture.Sample(materialSampler, input.uv) * input.color;
    color.a *= push.opacity;
    if (color.a < 0.1)
        discard;

    float4 previousClip = mul(frame.previousViewProjection, float4(input.previousWorld, 1.0));
    float2 currentNdc = input.currentClip.xy / max(abs(input.currentClip.w), 1e-6);
    float2 previousNdc = previousClip.xy / max(abs(previousClip.w), 1e-6);
    float previousDepth = previousClip.z / max(abs(previousClip.w), 1e-6);
    float linearDepth = length(input.world - frame.cameraPosition.xyz);
    return float4((currentNdc - previousNdc) * 0.5, previousDepth, linearDepth);
}