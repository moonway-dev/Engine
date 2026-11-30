#include "RtGiReconstruction.slang"

[[vk::binding(0, 0)]] Texture2D<float4> currentColor;
[[vk::binding(1, 0)]] Texture2D<float4> motionDepth;
[[vk::binding(2, 0)]] Texture2D<float> currentDepth;
[[vk::binding(3, 0)]] Texture2D<float4> currentNormals;
[[vk::binding(4, 0)]] Texture2D<float4> previousColor;
[[vk::binding(5, 0)]] Texture2D<float4> previousMoments;
[[vk::binding(6, 0)]] Texture2D<float4> previousGeometry;
[[vk::binding(7, 0)]] Texture2D<float4> validity;
[[vk::binding(8, 0)]] RWTexture2D<float4> outputColor;
[[vk::binding(9, 0)]] RWTexture2D<float4> outputMoments;
[[vk::binding(10, 0)]] RWTexture2D<float4> outputGeometry;

struct DenoiseConstants
{
    uint2 extent;
    uint2 sourceExtent;
    uint historyValid;
    uint effect;
};
[[vk::push_constant]] DenoiseConstants constants;

float luminance(float3 color)
{
    return dot(color, float3(0.2126, 0.7152, 0.0722));
}

uint2 sourcePixel(uint2 pixel)
{
    return min(uint2((float2(pixel) + 0.5) * float2(constants.sourceExtent) / float2(constants.extent)), constants.sourceExtent - 1u);
}

uint2 surfacePixel(uint2 pixel)
{
    return min(uint2((float2(pixel) + 0.5) * float2(constants.extent) / float2(constants.sourceExtent)), constants.extent - 1u);
}

float depthTolerance(float depth)
{
    return max(0.025 * max(1.0 - depth, 1e-5), 2e-6);
}

void gatherGiHistory(int2 tap, float weight, float depth, float2 offset, float2 gradient, float3 normal,
    inout float4 color, inout float4 moments, inout float total)
{
    if (weight <= 0.0 || any(tap < 0) || any(tap >= int2(constants.extent)))
        return;
    float4 geometry = previousGeometry.Load(int3(tap, 0));
    float similarity = dot(normal, geometry.xyz);
    if (similarity < 0.91)
        return;
    weight *= giPlaneWeight(depth, geometry.w, gradient, offset);
    if (weight < 1e-4)
        return;
    float4 sample = previousColor.Load(int3(tap, 0));
    if (sample.a < 0.0)
        return;
    float4 statistics = previousMoments.Load(int3(tap, 0));
    if (statistics.z < 1.0)
        return;
    color += sample * weight;
    moments += statistics * weight;
    total += weight;
}

void resolveGi(uint2 pixel, float4 current, float3 normal, float depth, float4 motion)
{
    float reversedDepth = 1.0 - depth;
    if (reversedDepth <= 0.0 || dot(normal, normal) < 1e-6)
    {
        outputColor[pixel] = float4(0.0, 0.0, 0.0, -1.0);
        outputMoments[pixel] = 0.0;
        outputGeometry[pixel] = 0.0;
        return;
    }
    normal = normalize(normal);
    outputGeometry[pixel] = float4(normal, reversedDepth);
    int2 extent = int2(constants.extent);
    float2 gradient = giSurfaceGradient(currentDepth, int2(pixel), extent, reversedDepth);
    float4 history = float4(0.0);
    float4 moments = float4(0.0);
    float coverage = 0.0;
    float reliability = 1.0;
    float2 previousPixel = float2(pixel) - motion.xy * float2(extent);
    if (constants.historyValid != 0u && motion.z > 0.0 && motion.z <= 1.0
        && all(previousPixel >= -0.5) && all(previousPixel < float2(extent) - 0.5))
    {
        int2 origin = int2(floor(previousPixel));
        float2 fraction = frac(previousPixel);
        float2 previousGradient = gradient * (motion.z / reversedDepth);
        for (int y = 0; y <= 1; y++)
        for (int x = 0; x <= 1; x++)
        {
            int2 tap = origin + int2(x, y);
            float weight = (x == 0 ? 1.0 - fraction.x : fraction.x) * (y == 0 ? 1.0 - fraction.y : fraction.y);
            gatherGiHistory(tap, weight, motion.z, float2(tap) - previousPixel, previousGradient, normal, history, moments, coverage);
        }
        reliability = saturate(coverage * 2.0);
        if (coverage < 0.15)
        {
            history = 0.0;
            moments = 0.0;
            coverage = 0.0;
            int2 nearest = int2(floor(previousPixel + 0.5));
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                int2 tap = nearest + int2(x, y);
                float2 offset = float2(tap) - previousPixel;
                gatherGiHistory(tap, 1.0 / (1.0 + dot(offset, offset)), motion.z, offset, previousGradient, normal, history, moments, coverage);
            }
            reliability = 0.25 * saturate(coverage);
        }
        if (coverage > 1e-4)
        {
            history /= coverage;
            moments /= coverage;
        }
    }
    if (current.a < 0.0)
    {
        float age = moments.y + 1.0;
        float fade = 1.0 - smoothstep(3.0, 7.0, age);
        float previousFade = 1.0 - smoothstep(3.0, 7.0, moments.y);
        bool keepHistory = moments.z >= 1.0 && fade > 0.0;
        outputColor[pixel] = keepHistory ? history * (fade / max(previousFade, 1e-4)) : current;
        outputMoments[pixel] = keepHistory ? float4(moments.x, age, max(1.0, moments.z * 0.75), moments.w) : float4(0.0);
        return;
    }
    float4 minimum = current;
    float4 maximum = current;
    float2 sum = 0.0;
    float2 squaredSum = 0.0;
    float highest = 0.0;
    float secondHighest = 0.0;
    float samples = 0.0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int2 offset = int2(x, y);
        int2 tap = int2(pixel) + offset;
        if (any(tap < 0) || any(tap >= extent))
            continue;
        float4 sample = currentColor.Load(int3(tap, 0));
        if (sample.a < 0.0 || dot(normal, currentNormals.Load(int3(tap, 0)).xyz) < 0.9)
            continue;
        float tapDepth = 1.0 - currentDepth.Load(int3(tap, 0));
        if (giPlaneWeight(reversedDepth, tapDepth, gradient, float2(offset)) < 0.2)
            continue;
        minimum = min(minimum, sample);
        maximum = max(maximum, sample);
        float2 signal = float2(giLuminance(sample.rgb), sample.a);
        sum += signal;
        squaredSum += signal * signal;
        secondHighest = max(secondHighest, min(highest, signal.x));
        highest = max(highest, signal.x);
        samples++;
    }
    float2 signal = float2(giLuminance(current.rgb), current.a);
    float2 mean = sum / max(samples, 1.0);
    float2 spread = sqrt(max(squaredSum / max(samples, 1.0) - mean * mean, 0.0));
    if (samples >= 5.0)
    {
        float limit = secondHighest * 2.0 + 0.003;
        if (signal.x > limit)
        {
            current.rgb *= limit / signal.x;
            signal.x = limit;
        }
    }
    float2 historySignal = float2(giLuminance(history.rgb), history.a);
    float2 error = min(abs(signal - historySignal), abs(mean - historySignal));
    float2 tolerance = float2(0.002, 0.04) + mean * float2(0.08, 0.0) + spread * 0.85;
    float speed = length(motion.xy * float2(extent));
    float count = min(moments.z, lerp(63.0, 11.0, saturate(speed / 32.0))) * reliability;
    float floorCount = min(moments.z, 6.0) * reliability * 0.35;
    if (samples >= 3.0)
    {
        float2 mismatch = error / tolerance;
        float change = smoothstep(2.0, 4.5, max(mismatch.x, mismatch.y));
        count = max(count * (1.0 - 0.85 * change), floorCount);
        float margin = tolerance.x + 0.5 * moments.w * rsqrt(max(count, 1.0));
        history.rgb = clamp(history.rgb, max(0.0, minimum.rgb - margin), maximum.rgb + margin);
        history.a = clamp(history.a, minimum.a - tolerance.y, maximum.a + tolerance.y);
    }
    else
        count = min(max(count, floorCount), 7.0);
    float weight = count / (1.0 + count);
    float noise = max(spread.x + 0.2 * spread.y, 0.45 * (error.x + 0.2 * error.y) * saturate(count));
    outputColor[pixel] = lerp(current, history, weight);
    outputMoments[pixel] = float4(lerp(signal.x, moments.x, weight), 0.0, count + 1.0,
        lerp(noise, moments.w, weight * 0.85));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 pixel = dispatchThreadId.xy;
    if (any(pixel >= constants.extent))
        return;
    uint2 sampledPixel = sourcePixel(pixel);
    float4 sample = currentColor.Load(int3(sampledPixel, 0));
    float4 geometry = currentNormals.Load(int3(pixel, 0));
    float depth = currentDepth.Load(int3(pixel, 0));
    float4 motion = motionDepth.Load(int3(pixel, 0));
    if (constants.effect == 2u)
    {
        resolveGi(pixel, sample, geometry.xyz, depth, motion);
        return;
    }
    float hitDistance = constants.effect == 1u ? validity.Load(int3(sampledPixel, 0)).y : 0.0;
    float3 current = sample.rgb;
    bool shadow = constants.effect == 0u;
    if (depth >= 1.0 || dot(geometry.xyz, geometry.xyz) < 1e-6 || (constants.effect == 1u && sample.a <= 0.0))
    {
        outputColor[pixel] = float4(current, depth);
        outputMoments[pixel] = float4(0.0);
        outputGeometry[pixel] = geometry;
        return;
    }
    float3 normal = normalize(geometry.xyz);
    float3 minimumColor = current;
    float3 maximumColor = current;
    float sum = 0.0;
    float sumSquared = 0.0;
    float maximumLuminance = -1e20;
    float neighbors = 0.0;
    int radius = shadow ? 2 : 1;
    for (int y = -radius; y <= radius; y++)
    for (int x = -radius; x <= radius; x++)
    {
        int2 neighbor = int2(sampledPixel) + int2(x, y);
        if (any(neighbor < 0) || any(neighbor >= int2(constants.sourceExtent)))
            continue;
        uint2 tap = uint2(neighbor);
        uint2 surface = surfacePixel(tap);
        float4 tapNormal = currentNormals.Load(int3(surface, 0));
        if (dot(tapNormal.xyz, tapNormal.xyz) < 1e-6 || dot(normal, normalize(tapNormal.xyz)) < 0.85
            || abs(currentDepth.Load(int3(surface, 0)) - depth) > depthTolerance(depth) * 2.0)
            continue;
        float4 tapColor = currentColor.Load(int3(tap, 0));
        float3 color = tapColor.rgb;
        float value = shadow ? color.r : luminance(color);
        minimumColor = min(minimumColor, color);
        maximumColor = max(maximumColor, color);
        sum += value;
        sumSquared += value * value;
        maximumLuminance = max(maximumLuminance, value);
        neighbors += 1.0;
    }
    float mean = sum / max(neighbors, 1.0);
    float variance = max(sumSquared / max(neighbors, 1.0) - mean * mean, 0.0);
    float3 history = float3(0.0);
    float4 historyMoments = float4(0.0);
    float totalWeight = 0.0;
    float2 previousCoordinate = (float2(pixel) + 0.5 - motion.xy * float2(constants.extent)) - 0.5;
    int2 previousOrigin = int2(floor(previousCoordinate));
    float2 fraction = frac(previousCoordinate);
    float expectedDepth = saturate(1.0 - motion.z);
    float depthStep = exp2(floor(log2(max(expectedDepth, 0.00006103515625))) - 10.0);
    expectedDepth = round(expectedDepth / depthStep) * depthStep;
    if (constants.historyValid != 0u && motion.z > 0.0 && motion.z <= 1.0)
    {
        for (int y = 0; y <= 1; y++)
        for (int x = 0; x <= 1; x++)
        {
            int2 tap = previousOrigin + int2(x, y);
            if (any(tap < 0) || any(tap >= int2(constants.extent)))
                continue;
            float4 oldColor = previousColor.Load(int3(tap, 0));
            float4 oldGeometry = previousGeometry.Load(int3(tap, 0));
            float4 oldMoments = previousMoments.Load(int3(tap, 0));
            if (oldMoments.z < 1.0 || abs(oldColor.a - expectedDepth) > depthTolerance(expectedDepth)
                || dot(oldGeometry.xyz, oldGeometry.xyz) < 1e-6 || dot(normal, normalize(oldGeometry.xyz)) < 0.9
                || (constants.effect != 0u && abs(oldGeometry.w - geometry.w) > 0.1))
                continue;
            if (constants.effect == 1u && abs(oldMoments.w - hitDistance) > max(0.1, max(hitDistance, oldMoments.w) * lerp(0.04, 0.5, geometry.w)))
                continue;
            float weight = (x == 0 ? 1.0 - fraction.x : fraction.x) * (y == 0 ? 1.0 - fraction.y : fraction.y);
            history += oldColor.rgb * weight;
            historyMoments += oldMoments * weight;
            totalWeight += weight;
        }
    }
    bool historyValid = totalWeight > 0.1;
    if (historyValid)
    {
        history /= totalWeight;
        historyMoments /= totalWeight;
    }
    float historyVariance = max(historyMoments.y - historyMoments.x * historyMoments.x, 0.0);
    float velocity = length(motion.xy * float2(constants.extent));
    if (shadow)
    {
        float count = historyValid ? min(historyMoments.z, 4.0) : 0.0;
        float spread = sqrt(variance);
        float clamped = clamp(history.r, max(minimumColor.r, mean - 1.5 * spread), min(maximumColor.r, mean + 1.5 * spread));
        float mismatch = abs(history.r - current.r);
        float consistentChange = smoothstep(0.04, 0.24, min(mismatch, abs(history.r - mean)) - 0.75 * spread);
        count *= (1.0 - consistentChange) * saturate(1.0 - velocity / 16.0);
        count *= saturate(1.0 - 2.0 * abs(clamped - history.r));
        outputColor[pixel] = float4(lerp(current.r, clamped, count / (1.0 + count)), current.g, 0.0, depth);
        outputMoments[pixel] = float4(0.0, 0.0, min(count + 1.0, 4.0), 0.0);
        outputGeometry[pixel] = geometry;
        return;
    }
    float currentLuminance = luminance(current);
    if (geometry.w >= 0.15)
    {
        float trimmedMean = (sum - maximumLuminance) / max(neighbors - 1.0, 1.0);
        float trimmedVariance = max((sumSquared - maximumLuminance * maximumLuminance) / max(neighbors - 1.0, 1.0) - trimmedMean * trimmedMean, 0.0);
        float signalScale = max(abs(trimmedMean), 1e-4);
        float limit = trimmedMean + 3.0 * sqrt(trimmedVariance) + max(0.002, signalScale * 0.5);
        if (historyValid)
            limit = max(limit, historyMoments.x + 3.0 * sqrt(historyVariance) + max(0.002, abs(historyMoments.x) * 0.5));
        if (neighbors >= 5.0 && currentLuminance > max(limit, 0.004))
        {
            float target = max(limit, 0.0);
            current = current * (target / max(currentLuminance, 1e-5));
            currentLuminance = target;
        }
    }
    float count = historyValid ? min(historyMoments.z, 63.0) : 0.0;
    if (historyValid)
    {
        float deviation = abs(mean - historyMoments.x) / (3.0 * sqrt(variance / max(neighbors, 1.0) + historyVariance / max(count, 1.0)) + 0.02 * abs(mean) + 1e-4);
        if (deviation > 0.6)
            count = min(count, 2.0);
        if (deviation > 1.5)
            count = 0.0;
        float margin = sqrt(max(historyVariance, variance)) + 0.02;
        history = clamp(history, minimumColor - margin, maximumColor + margin);
    }
    float weight = count / (count + 1.0) * saturate(1.0 - velocity / 48.0);
    float3 result = lerp(current, history, weight);
    float moment1 = lerp(currentLuminance, historyMoments.x, weight);
    float moment2 = lerp(currentLuminance * currentLuminance, historyMoments.y, weight);
    outputColor[pixel] = float4(result, depth);
    outputMoments[pixel] = float4(moment1, min(moment2, 65000.0), count + 1.0, hitDistance);
    outputGeometry[pixel] = geometry;
}
