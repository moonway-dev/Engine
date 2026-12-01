struct ParticleTrailFrameData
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

struct ParticleTrailPush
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

[[vk::binding(0, 0)]] ConstantBuffer<ParticleTrailFrameData> frame;
[[vk::binding(1, 0)]] Texture2D albedoTexture;
[[vk::binding(2, 0)]] SamplerState materialSampler;
[[vk::binding(3, 0)]] Texture2D<float> sceneDepth;
[[vk::push_constant]] ParticleTrailPush push;

struct TrailVertexInput
{
    float3 position : POSITION;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

struct TrailVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float3 worldPosition : TEXCOORD1;
};

[shader("vertex")]
TrailVertexOutput vsMain(TrailVertexInput input)
{
    TrailVertexOutput output;
    output.position = mul(frame.viewProjection, float4(input.position, 1.0));
    output.uv = input.uv;
    output.color = input.color;
    output.worldPosition = input.position;
    return output;
}

[shader("fragment")]
float4 psMain(TrailVertexOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy);
    float depth = sceneDepth.Load(int3(pixel, 0));
    if (input.position.z > depth + 1e-6)
        discard;

    float4 color = albedoTexture.Sample(materialSampler, input.uv) * input.color;
    color.a *= push.opacity;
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