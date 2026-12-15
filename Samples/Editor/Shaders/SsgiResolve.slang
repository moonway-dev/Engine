#include "RtGiReconstruction.slang"

[[vk::binding(0, 0)]] Texture2D<float4> currentGi;
[[vk::binding(1, 0)]] Texture2D<float4> motionVectors;
[[vk::binding(2, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> sceneNormal;
[[vk::binding(4, 0)]] Texture2D<float4> previousGi;
[[vk::binding(5, 0)]] Texture2D<float4> previousGeometry;
[[vk::binding(6, 0)]] RWTexture2D<float4> resolvedGi;
[[vk::binding(7, 0)]] RWTexture2D<float4> resolvedGeometry;

struct SsgiResolveConstants
{
    uint2 extent;
    uint flags;
    float historyWeight;
};
[[vk::push_constant]] SsgiResolveConstants constants;

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    int2 pixel = int2(dispatchThreadId.xy);
    int2 extent = int2(constants.extent);
    if (any(pixel >= extent))
        return;
    float rawDepth = sceneDepth.Load(int3(pixel, 0));
    float depth = 1.0 - rawDepth;
    float4 surface = sceneNormal.Load(int3(pixel, 0));
    if (rawDepth >= 0.9999 || dot(surface.xyz, surface.xyz) < 1e-6)
    {
        resolvedGi[pixel] = float4(0.0, 0.0, 0.0, -1.0);
        resolvedGeometry[pixel] = 0.0;
        return;
    }

    float3 normal = normalize(surface.xyz);
    resolvedGeometry[pixel] = float4(normal, depth);
    float2 gradient = giSurfaceGradient(sceneDepth, pixel, extent, depth);
    bool interleaved = (constants.flags & 2u) != 0u;
    int parity = int(constants.flags >> 2u);
    float4 sum = 0.0;
    float4 squares = 0.0;
    float total = 0.0;
    for (int y = -2; y <= 2; y++)
    for (int x = -2; x <= 2; x++)
    {
        int2 offset = int2(x, y);
        int2 tap = pixel + offset;
        int distanceSquared = x * x + y * y;
        if (distanceSquared > 4 || any(tap < 0) || any(tap >= extent))
            continue;
        if (interleaved && ((tap.x ^ tap.y) & 1) != parity)
            continue;
        float3 tapNormal = sceneNormal.Load(int3(tap, 0)).xyz;
        float similarity = saturate(dot(normal, tapNormal));
        float tapDepth = 1.0 - sceneDepth.Load(int3(tap, 0));
        float weight = giPlaneWeight(depth, tapDepth, gradient, float2(offset));
        weight *= smoothstep(0.8, 1.0, similarity) * exp2(-0.5 * distanceSquared);
        float4 sample = currentGi.Load(int3(interleaved ? tap.x / 2 : tap.x, tap.y, 0));
        sum += sample * weight;
        squares += sample * sample * weight;
        total += weight;
    }
    float4 current = sum / max(total, 1e-5);
    float2 motion = motionVectors.Load(int3(pixel, 0)).xy * float2(extent);
    float2 previousPixel = float2(pixel) - motion;
    float previousDepth = surface.w;
    if ((constants.flags & 1u) == 0u || previousDepth <= 0.0 || previousDepth > 1.0 ||
        any(previousPixel < -0.5) || any(previousPixel >= float2(extent) - 0.5))
    {
        resolvedGi[pixel] = current;
        return;
    }

    int2 origin = int2(floor(previousPixel));
    float2 fraction = frac(previousPixel);
    float2 previousGradient = gradient * (previousDepth / depth);
    float4 history = 0.0;
    float coverage = 0.0;
    for (int y = 0; y <= 1; y++)
    for (int x = 0; x <= 1; x++)
    {
        int2 tap = origin + int2(x, y);
        if (any(tap < 0) || any(tap >= extent))
            continue;
        float4 geometry = previousGeometry.Load(int3(tap, 0));
        if (dot(normal, geometry.xyz) < 0.9)
            continue;
        float weight = (x == 0 ? 1.0 - fraction.x : fraction.x) * (y == 0 ? 1.0 - fraction.y : fraction.y);
        weight *= giPlaneWeight(previousDepth, geometry.w, previousGradient, float2(tap) - previousPixel);
        history += previousGi.Load(int3(tap, 0)) * weight;
        coverage += weight;
    }
    if (coverage < 1e-4)
    {
        resolvedGi[pixel] = current;
        return;
    }
    history /= coverage;
    if (total < 1e-5)
    {
        resolvedGi[pixel] = history;
        return;
    }
    float4 spread = sqrt(max(squares / max(total, 1e-5) - current * current, 0.0));
    float speed = saturate(length(motion) / 24.0);
    float4 margin = spread * lerp(2.0, 1.25, speed) + float4(0.025, 0.025, 0.025, 0.12);
    history = clamp(history, current - margin, current + margin);
    float weight = constants.historyWeight * saturate(coverage * 2.0) * lerp(1.0, 0.85, speed);
    resolvedGi[pixel] = lerp(current, history, weight);
}
