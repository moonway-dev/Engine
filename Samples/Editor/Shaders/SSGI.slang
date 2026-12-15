[[vk::binding(0, 0)]] ConstantBuffer<SsgiData> ssgi;
[[vk::binding(1, 0)]] Texture2D<float4> bounceSource;
[[vk::binding(2, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(3, 0)]] RWTexture2D<float4> giOutput;
[[vk::binding(4, 0)]] Texture2D<float4> sceneNormal;

struct SsgiData
{
    float4x4 viewProjection;
    float4x4 inverseViewProjection;
    float4 cameraPositionAndRadius;
    float4 extentAndFrame;
};

static const uint RayCount = 4;
static const uint StepCount = 8;
static const float ThicknessScale = 0.15;
static const float MaxHitDistanceScale = 2.0;

uint hashUInt(uint value)
{
    value ^= value >> 16;
    value *= 0x7feb352du;
    value ^= value >> 15;
    value *= 0x846ca68bu;
    value ^= value >> 16;
    return value;
}

float randomFloat(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    return float(state >> 8) * (1.0 / 16777216.0);
}

float3 reconstructWorldPosition(float2 uv, float depth)
{
    float4 ndc = float4(uv * 2.0 - 1.0, depth, 1.0);
    float4 world = mul(ssgi.inverseViewProjection, ndc);
    return world.xyz / world.w;
}

float3 traceSample(float3 position, float4 clipOrigin, uint2 originPixel, float3 direction, float radius, float skyDepthThreshold, out bool hit)
{
    hit = false;
    float2 extent = ssgi.extentAndFrame.xy;
    float3 stepVector = direction * (radius / float(StepCount));
    float4 clipStep = mul(ssgi.viewProjection, float4(stepVector, 0.0));
    float4 clip = clipOrigin + clipStep;
    float3 rayPosition = position + stepVector;
    float shellWidth = max(ThicknessScale * radius, 0.02);
    float maxDistance = radius * MaxHitDistanceScale;
    for (uint step = 0; step < StepCount; step++, clip += clipStep, rayPosition += stepVector)
    {
        if (clip.w <= 1e-6 || any(abs(clip.xy) > clip.w))
            break;
        float inverseW = rcp(clip.w);
        float2 uv = clip.xy * inverseW * 0.5 + 0.5;
        uint2 pixel = min(uint2(uv * extent), uint2(extent) - 1u);
        float sampleDepth = sceneDepth.Load(int3(pixel, 0));
        if (sampleDepth >= skyDepthThreshold || sampleDepth >= clip.z * inverseW || all(pixel == originPixel))
            continue;
        float3 hitPosition = reconstructWorldPosition((float2(pixel) + 0.5) / extent, sampleDepth);
        float3 error = hitPosition - rayPosition;
        if (dot(error, error) >= shellWidth * shellWidth)
            continue;
        float3 separation = hitPosition - position;
        float distanceSquared = dot(separation, separation);
        if (distanceSquared >= maxDistance * maxDistance)
            continue;
        hit = true;
        return bounceSource.Load(int3(pixel, 0)).rgb * saturate(1.0 - sqrt(distanceSquared) / maxDistance);
    }
    return 0.0;
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 extent = uint2(ssgi.extentAndFrame.xy);
    uint frame = uint(ssgi.extentAndFrame.z);
    uint2 outputExtent;
    giOutput.GetDimensions(outputExtent.x, outputExtent.y);
    uint2 pixel = dispatchThreadId.xy;
    if (outputExtent.x < extent.x)
        pixel.x = pixel.x * 2u + ((pixel.y ^ frame) & 1u);
    if (any(pixel >= extent))
        return;

    float depth = sceneDepth.Load(int3(pixel, 0));
    float skyDepthThreshold = ssgi.extentAndFrame.w;
    if (depth >= skyDepthThreshold)
    {
        giOutput[dispatchThreadId.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float2 uv = (float2(pixel) + 0.5) / float2(extent);
    float4 ndc = float4(uv * 2.0 - 1.0, depth, 1.0);
    float4 world = mul(ssgi.inverseViewProjection, ndc);
    float4 clipOrigin = ndc / world.w;
    float3 position = world.xyz / world.w;
    float3 normal = sceneNormal.Load(int3(pixel, 0)).xyz;
    if (dot(normal, normal) < 1e-6)
    {
        giOutput[dispatchThreadId.xy] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }
    normal = normalize(normal);
    float3 faceDirection = ssgi.cameraPositionAndRadius.xyz - position;
    if (dot(normal, faceDirection) < 0.0)
        normal = -normal;

    float3 axis = abs(normal.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tangent = normalize(cross(axis, normal));
    float3 bitangent = cross(normal, tangent);
    float radius = max(ssgi.cameraPositionAndRadius.w, 0.05);
    uint noiseState = hashUInt(pixel.y * extent.x + pixel.x);
    float2 rotation = float2(randomFloat(noiseState), randomFloat(noiseState));
    rotation = frac(rotation + float(frame) * float2(0.754877666, 0.569840296));
    float angle = rotation.y * 6.2831853;
    float2 azimuth = float2(cos(angle), sin(angle));
    float3 sum = 0.0;
    float hits = 0.0;
    for (uint ray = 0; ray < RayCount; ray++)
    {
        float radial = frac(rotation.x + float(ray) * 0.5 + float(ray >> 1) * 0.25);
        float3 direction = (tangent * azimuth.x + bitangent * azimuth.y) * sqrt(radial) + normal * sqrt(1.0 - radial);
        bool hit;
        sum += traceSample(position, clipOrigin, pixel, direction, radius, skyDepthThreshold, hit);
        azimuth = float2(-azimuth.y, azimuth.x);
        hits += hit ? 1.0 : 0.0;
    }

    giOutput[dispatchThreadId.xy] = float4(sum / float(RayCount), hits / float(RayCount));
}
