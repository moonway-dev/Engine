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

float2 projectToUv(float3 worldPosition, out bool onScreen)
{
    float4 clip = mul(ssgi.viewProjection, float4(worldPosition, 1.0));
    onScreen = clip.w > 1e-6;
    float2 uv = clip.xy / max(clip.w, 1e-6) * 0.5 + 0.5;
    onScreen = onScreen && all(uv >= 0.0) && all(uv <= 1.0);
    return uv;
}

float3 reconstructedNormal(uint2 pixel, float3 centerPosition)
{
    uint2 extent = uint2(ssgi.extentAndFrame.xy);
    uint2 rightPixel = min(pixel + uint2(1, 0), extent - 1);
    uint2 downPixel = min(pixel + uint2(0, 1), extent - 1);
    float3 rightPosition = reconstructWorldPosition((float2(rightPixel) + 0.5) / float2(extent), sceneDepth.Load(int3(rightPixel, 0)));
    float3 downPosition = reconstructWorldPosition((float2(downPixel) + 0.5) / float2(extent), sceneDepth.Load(int3(downPixel, 0)));
    float3 normal = cross(rightPosition - centerPosition, downPosition - centerPosition);
    if (dot(normal, normal) < 1e-12)
        return float3(0.0, 0.0, 0.0);
    normal = normalize(normal);
    float3 viewDirection = ssgi.cameraPositionAndRadius.xyz - centerPosition;
    return dot(normal, viewDirection) < 0.0 ? -normal : normal;
}

float3 cosineHemisphereDirection(float3 normal, float2 xi)
{
    float radius = sqrt(xi.x);
    float phi = 6.2831853 * xi.y;
    float3 tangentAxis = abs(normal.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tangent = normalize(cross(tangentAxis, normal));
    float3 bitangent = cross(normal, tangent);
    return normalize(tangent * (radius * cos(phi)) + bitangent * (radius * sin(phi)) + normal * sqrt(max(0.0, 1.0 - xi.x)));
}

float3 traceSample(float3 position, float3 direction, float radius, float skyDepthThreshold, out bool hit)
{
    hit = false;
    float3 contribution = float3(0.0, 0.0, 0.0);
    float shellWidth = max(ThicknessScale * radius, 0.02);
    float maxDistance = radius * MaxHitDistanceScale;
    for (uint step = 1; step <= StepCount; step++)
    {
        float t = float(step) / float(StepCount);
        float3 rayPosition = position + direction * (radius * t);
        bool onScreen;
        float2 uv = projectToUv(rayPosition, onScreen);
        if (!onScreen)
            break;
        uint2 pixel = min(uint2(uv * float2(ssgi.extentAndFrame.xy)), uint2(ssgi.extentAndFrame.xy) - 1u);
        float sampleDepth = sceneDepth.Load(int3(pixel, 0));
        if (sampleDepth >= skyDepthThreshold)
            continue;
        float4 clip = mul(ssgi.viewProjection, float4(rayPosition, 1.0));
        float rayNdcDepth = clip.z / max(clip.w, 1e-6);
        if (sampleDepth >= rayNdcDepth)
            continue;
        float3 hitPosition = reconstructWorldPosition(uv, sampleDepth);
        if (length(hitPosition - rayPosition) >= shellWidth)
            continue;
        float distance = length(hitPosition - position);
        if (distance >= maxDistance)
            break;
        contribution = bounceSource.Load(int3(pixel, 0)).rgb * saturate(1.0 - distance / maxDistance);
        hit = true;
        break;
    }
    return contribution;
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 pixel = dispatchThreadId.xy;
    uint2 extent = uint2(ssgi.extentAndFrame.xy);
    if (any(pixel >= extent))
        return;

    float depth = sceneDepth.Load(int3(pixel, 0));
    float skyDepthThreshold = ssgi.extentAndFrame.w;
    if (depth >= skyDepthThreshold)
    {
        giOutput[pixel] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float2 uv = (float2(pixel) + 0.5) / float2(extent);
    float3 position = reconstructWorldPosition(uv, depth);
    float3 normal = sceneNormal.Load(int3(pixel, 0)).xyz;
    if (dot(normal, normal) < 1e-6)
        normal = reconstructedNormal(pixel, position);
    if (dot(normal, normal) < 1e-6)
    {
        giOutput[pixel] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }
    normal = normalize(normal);
    float3 faceDirection = ssgi.cameraPositionAndRadius.xyz - position;
    if (dot(normal, faceDirection) < 0.0)
        normal = -normal;

    float radius = max(ssgi.cameraPositionAndRadius.w, 0.05);
    uint noiseState = hashUInt(pixel.y * extent.x + pixel.x);
    float2 rotation = float2(randomFloat(noiseState), randomFloat(noiseState));
    rotation = frac(rotation + float(uint(ssgi.extentAndFrame.z) & 4095u) * float2(0.754877666, 0.569840296));
    float3 sum = float3(0.0, 0.0, 0.0);
    float hits = 0.0;
    for (uint ray = 0; ray < RayCount; ray++)
    {
        float2 xi = float2(frac(rotation.x + float(ray) * 0.5 + float(ray >> 1) * 0.25),
            rotation.y + float(ray) / float(RayCount));
        float3 direction = cosineHemisphereDirection(normal, xi);
        bool hit;
        sum += traceSample(position, direction, radius, skyDepthThreshold, hit);
        hits += hit ? 1.0 : 0.0;
    }

    giOutput[pixel] = float4(sum / float(RayCount), hits / float(RayCount));
}
