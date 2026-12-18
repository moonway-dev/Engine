import Common;
import RtData;

[[vk::binding(0, 0)]] ConstantBuffer<RtViewData> view;
[[vk::binding(1, 0)]] RaytracingAccelerationStructure scene;
[[vk::binding(2, 0)]] Texture2D<float4> giSurface;
[[vk::binding(3, 0)]] Texture2D<float4> normalRoughness;
[[vk::binding(4, 0)]] RWTexture2D<float4> giOutput;
[[vk::binding(7, 0)]] RWTexture2D<float4> validityOutput;
[[vk::binding(6, 0)]] SamplerState iblSampler;
[[vk::binding(8, 0)]] StructuredBuffer<GpuLight> lights;
[[vk::binding(10, 0)]] ConstantBuffer<ClusteredLightConstants> grid;
[[vk::binding(9, 0)]] TextureCube environmentMap;

#include "RtLighting.slang"
#include "RtGiSurface.slang"

float giOriginBias(float3 position)
{
    float3 magnitude = abs(position);
    return max(view.settings.y, 1e-4) + max(max(magnitude.x, magnitude.y), magnitude.z) * 4e-7;
}

float3 giBounceDirection(float3 normal, float3 faceNormal, float2 xi)
{
    float3 direction = rtCosineDirection(normal, xi);
    return dot(direction, faceNormal) > 0.0 ? direction : rtCosineDirection(faceNormal, xi);
}

[shader("raygeneration")]
void rayGen()
{
    uint2 pixel = DispatchRaysIndex().xy;
    uint2 extent = DispatchRaysDimensions().xy;
    uint2 sourceExtent = uint2(view.extentAndFrame.xy);
    uint frame = uint(view.extentAndFrame.z);
    uint phase = (frame + (rtHash(pixel.x ^ rtHash(pixel.y)) & 3u)) & 3u;
    float2 subpixel = select(extent < sourceExtent, (float2(phase & 1u, phase >> 1u) + 0.5) * 0.5, float2(0.5));
    uint2 sourcePixel = min(uint2((float2(pixel) + subpixel) * float2(sourceExtent) / float2(extent)), sourceExtent - 1u);
    float4 surface = normalRoughness.Load(int3(sourcePixel, 0));
    if (dot(surface.xyz, surface.xyz) < 1e-6 || !all(isfinite(surface.xyz)))
    {
        giOutput[pixel] = float4(0.0, 0.0, 0.0, -1.0);
        validityOutput[pixel] = 0.0;
        return;
    }
    float4 guide = giSurface.Load(int3(sourcePixel, 0));
    float3 position = guide.xyz;
    float3 faceNormal = giUnpackFaceNormal(guide.w);
    float3 normal = normalize(surface.xyz);
    if (dot(normal, faceNormal) <= 0.0)
        normal = faceNormal;
    float normalOffset = rtSurfaceOffset(position, faceNormal, view);
    uint state = rtHash(pixel.y * extent.x + pixel.x + frame * 0x9e3779b9u);
    uint scramble = rtHash(pixel.x ^ rtHash(pixel.y + 9733u));
    float2 rotation = float2(float(scramble >> 8), float(rtHash(scramble) >> 8)) / 16777216.0;
    uint sampleCount = rtSampleCount(view, 2u);
    uint maximumBounces = view.giQuality.w >= 0.75 ? 2u : 1u;
    float3 radiance = float3(0.0);
    float3 environment = environmentLighting(lights, grid);
    float occlusion = 0.0;
    for (uint sample = 0; sample < sampleCount; sample++)
    {
        RayDesc ray;
        ray.Origin = position + faceNormal * normalOffset;
        uint index = (frame & 4095u) * sampleCount + sample;
        ray.Direction = giBounceDirection(normal, faceNormal, frac(rotation + float2(0.754877666, 0.569840296) * float(index + 1u)));
        ray.TMin = normalOffset;
        ray.TMax = view.cameraPositionAndMaxDistance.w;
        float3 throughput = float3(1.0);
        float footprint = 0.0;
        for (uint bounce = 0; bounce < maximumBounces; bounce++)
        {
            RtHitPayload hit = (RtHitPayload)0;
            hit.footprint = footprint;
            TraceRay(scene, RAY_FLAG_FORCE_OPAQUE, RtSurfaceRayMask, 0, 0, 0, ray, hit);
            if (hit.distance < 0.0)
            {
                if (bounce != 0u)
                    radiance += throughput * environmentMap.SampleLevel(iblSampler, ray.Direction, 0).rgb * environment;
                break;
            }
            if (bounce == 0u)
                occlusion += 1.0;
            radiance += throughput * (rtDirectLighting(hit, -ray.Direction, state, true) + hit.emission);
            throughput *= hit.albedo * (1.0 - hit.metallic) * hit.ambientOcclusion;
            if (max(max(throughput.x, throughput.y), throughput.z) < 0.001)
                break;
            float offset = giOriginBias(hit.position);
            ray.Origin = hit.position + hit.geometryNormal * offset;
            ray.Direction = giBounceDirection(hit.normal, hit.geometryNormal, float2(rtRandom(state), rtRandom(state)));
            ray.TMin = offset;
            footprint = hit.footprint;
        }
    }
    giOutput[pixel] = float4(radiance, occlusion) / float(sampleCount);
    uint2 center = min(uint2((float2(pixel) + 0.5) * float2(sourceExtent) / float2(extent)), sourceExtent - 1u);
    validityOutput[pixel] = float4(1.0, float2(int2(sourcePixel) - int2(center)), 0.0);
}

[shader("miss")]
void missMain(inout RtHitPayload payload)
{
    payload.distance = -1.0;
}
