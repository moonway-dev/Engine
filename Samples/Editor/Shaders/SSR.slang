[[vk::binding(0, 0)]] ConstantBuffer<SsrData> ssr;
[[vk::binding(1, 0)]] Texture2D<float4> sceneColor;
[[vk::binding(2, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> normalRoughness;
[[vk::binding(4, 0)]] RWTexture2D<float4> outputColor;

struct SsrData
{
    float4x4 viewProjection;
    float4x4 inverseViewProjection;
    float4 cameraPositionAndMaxDistance;
    float4 extentStepsThickness;
    float4 intensityRoughness;
};

float3 reconstructWorldPosition(float2 uv, float depth)
{
    float4 clip = float4(uv * 2.0 - 1.0, depth, 1.0);
    float4 world = mul(ssr.inverseViewProjection, clip);
    return world.xyz / max(abs(world.w), 1e-6);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 extent = uint2(ssr.extentStepsThickness.xy);
    uint2 pixel = dispatchThreadId.xy;
    if (any(pixel >= extent))
        return;

    float4 source = sceneColor.Load(int3(pixel, 0));
    float depth = sceneDepth.Load(int3(pixel, 0));
    float4 surface = normalRoughness.Load(int3(pixel, 0));
    float roughness = surface.a;
    if (depth >= 0.9999 || roughness > ssr.intensityRoughness.y || dot(surface.xyz, surface.xyz) < 1e-6)
    {
        outputColor[pixel] = source;
        return;
    }

    float2 uv = (float2(pixel) + 0.5) / float2(extent);
    float3 position = reconstructWorldPosition(uv, depth);
    float3 normal = normalize(surface.xyz);
    float3 viewDirection = normalize(ssr.cameraPositionAndMaxDistance.xyz - position);
    float3 rayDirection = normalize(reflect(-viewDirection, normal));
    float maxDistance = ssr.cameraPositionAndMaxDistance.w;
    uint steps = uint(ssr.extentStepsThickness.z);
    float stepDistance = maxDistance / float(steps);
    bool hit = false;
    float3 reflected = 0.0;
    float hitDistance = maxDistance;

    for (uint step = 1; step <= steps; step++)
    {
        float distanceAlongRay = stepDistance * float(step);
        float3 samplePosition = position + rayDirection * distanceAlongRay;
        float4 clip = mul(ssr.viewProjection, float4(samplePosition, 1.0));
        if (clip.w <= 1e-6 || any(abs(clip.xy) > clip.w))
            break;
        float2 sampleUv = clip.xy / clip.w * 0.5 + 0.5;
        uint2 samplePixel = min(uint2(sampleUv * float2(extent)), extent - 1u);
        float sampleDepth = sceneDepth.Load(int3(samplePixel, 0));
        float rayDepth = clip.z / clip.w;
        if (sampleDepth >= rayDepth || sampleDepth >= 0.9999)
            continue;
        float3 hitPosition = reconstructWorldPosition((float2(samplePixel) + 0.5) / float2(extent), sampleDepth);
        float separation = length(hitPosition - samplePosition);
        float thickness = ssr.extentStepsThickness.w * max(1.0, distanceAlongRay * 0.02);
        if (separation > thickness)
            continue;
        hit = true;
        hitDistance = distanceAlongRay;
        reflected = sceneColor.Load(int3(samplePixel, 0)).rgb;
        break;
    }

    if (!hit)
    {
        outputColor[pixel] = source;
        return;
    }

    float fresnel = 0.04 + 0.96 * pow(1.0 - saturate(dot(normal, viewDirection)), 5.0);
    float roughnessFade = saturate(1.0 - roughness / max(ssr.intensityRoughness.y, 0.045));
    float distanceFade = saturate(1.0 - hitDistance / maxDistance);
    float strength = max(ssr.intensityRoughness.x, 0.0) * fresnel * roughnessFade * distanceFade;
    outputColor[pixel] = float4(max(source.rgb + reflected * strength, 0.0), source.a);
}
