#include "RtGiReconstruction.slang"

[[vk::binding(0, 0)]] Texture2D<float4> currentAo;
[[vk::binding(1, 0)]] Texture2D<float4> motionVectors;
[[vk::binding(2, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> sceneNormal;
[[vk::binding(4, 0)]] Texture2D<float4> previousAo;
[[vk::binding(5, 0)]] Texture2D<float4> previousGeometry;
[[vk::binding(6, 0)]] RWTexture2D<float4> resolvedAo;
[[vk::binding(7, 0)]] RWTexture2D<float4> resolvedGeometry;

struct AoTemporalConstants
{
    uint2 extent;
    uint flags;
    float historyWeight;
};
[[vk::push_constant]] AoTemporalConstants constants;

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    int2 pixel = int2(dispatchThreadId.xy);
    int2 extent = int2(constants.extent);
    if (any(pixel >= extent))
        return;

    float rawDepth = sceneDepth.Load(int3(pixel, 0));
    float4 surface = sceneNormal.Load(int3(pixel, 0));
    if (rawDepth >= 0.9999 || rawDepth <= 0.0 || dot(surface.xyz, surface.xyz) < 1e-6)
    {
        resolvedAo[pixel] = float4(1.0, 0.0, 0.0, rawDepth);
        resolvedGeometry[pixel] = float4(0.0, 0.0, 0.0, 0.0);
        return;
    }

    float3 normal = normalize(surface.xyz);
    float reversedDepth = 1.0 - rawDepth;
    resolvedGeometry[pixel] = float4(normal, rawDepth);
    float2 gradient = giSurfaceGradient(sceneDepth, pixel, extent, reversedDepth);

    float sum = 0.0;
    float squares = 0.0;
    float total = 0.0;
    for (int y = -2; y <= 2; y++)
    for (int x = -2; x <= 2; x++)
    {
        int2 offset = int2(x, y);
        int2 tap = pixel + offset;
        int distanceSquared = x * x + y * y;
        if (distanceSquared > 6 || any(tap < 0) || any(tap >= extent))
            continue;
        float tapDepth = sceneDepth.Load(int3(tap, 0));
        if (tapDepth >= 0.9999 || tapDepth <= 0.0)
            continue;
        float3 tapNormal = sceneNormal.Load(int3(tap, 0)).xyz;
        if (dot(tapNormal, tapNormal) < 1e-6)
            continue;
        float similarity = saturate(dot(normal, normalize(tapNormal)));
        if (similarity < 0.8)
            continue;
        float weight = giPlaneWeight(reversedDepth, 1.0 - tapDepth, gradient, float2(offset));
        weight *= pow(similarity, 16.0) * exp2(-0.5 * float(distanceSquared));
        float sample = saturate(currentAo.Load(int3(tap, 0)).r);
        sum += sample * weight;
        squares += sample * sample * weight;
        total += weight;
    }

    float current = total > 1e-5 ? sum / total : saturate(currentAo.Load(int3(pixel, 0)).r);
    float4 motionSample = motionVectors.Load(int3(pixel, 0));
    float2 motion = motionSample.xy * float2(extent);
    float2 previousPixel = float2(pixel) - motion;
    bool reversedPrevDepth = (constants.flags & 2u) != 0u;
    float previousDepth = reversedPrevDepth ? (1.0 - motionSample.z) : motionSample.z;

    if ((constants.flags & 1u) == 0u || previousDepth <= 0.0 || previousDepth >= 0.9999 ||
        dot(motion, motion) > 4096.0 || any(previousPixel < -0.5) || any(previousPixel >= float2(extent) - 0.5))
    {
        resolvedAo[pixel] = float4(current, 0.0, 0.0, rawDepth);
        return;
    }

    int2 origin = int2(floor(previousPixel));
    float2 fraction = frac(previousPixel);
    float previousReversedDepth = 1.0 - previousDepth;
    float2 previousGradient = gradient * (previousReversedDepth / max(reversedDepth, 1e-5));
    float history = 0.0;
    float coverage = 0.0;
    for (int y = 0; y <= 1; y++)
    for (int x = 0; x <= 1; x++)
    {
        int2 tap = origin + int2(x, y);
        if (any(tap < 0) || any(tap >= extent))
            continue;
        float4 geometry = previousGeometry.Load(int3(tap, 0));
        if (geometry.w <= 0.0 || geometry.w >= 0.9999 || dot(geometry.xyz, geometry.xyz) < 1e-6)
            continue;
        float similarity = dot(normal, normalize(geometry.xyz));
        if (similarity < 0.88)
            continue;
        float weight = (x == 0 ? 1.0 - fraction.x : fraction.x) * (y == 0 ? 1.0 - fraction.y : fraction.y);
        weight *= giPlaneWeight(previousReversedDepth, 1.0 - geometry.w, previousGradient, float2(tap) - previousPixel);
        if (weight <= 1e-5)
            continue;
        history += saturate(previousAo.Load(int3(tap, 0)).r) * weight;
        coverage += weight;
    }

    if (coverage < 1e-4)
    {
        resolvedAo[pixel] = float4(current, 0.0, 0.0, rawDepth);
        return;
    }

    history /= coverage;
    if (total > 1e-5)
    {
        float spread = sqrt(max(squares / total - current * current, 0.0));
        float speed = saturate(length(motion) / 20.0);
        float margin = spread * lerp(2.25, 1.35, speed) + 0.035;
        history = clamp(history, max(current - margin, 0.0), min(current + margin, 1.0));
    }
    float speedFactor = lerp(1.0, 0.8, saturate(length(motion) / 24.0));
    float blend = saturate(constants.historyWeight) * saturate(coverage * 2.0) * speedFactor;
    resolvedAo[pixel] = float4(lerp(current, history, blend), 0.0, 0.0, rawDepth);
}
