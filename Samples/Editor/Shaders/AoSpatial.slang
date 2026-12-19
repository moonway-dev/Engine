#include "RtGiReconstruction.slang"

[[vk::binding(0, 0)]] Texture2D<float4> inputAo;
[[vk::binding(1, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(2, 0)]] Texture2D<float4> sceneNormal;
[[vk::binding(3, 0)]] RWTexture2D<float4> outputAo;

struct AoSpatialConstants
{
    uint2 extent;
    uint stepWidth;
    float normalPower;
};
[[vk::push_constant]] AoSpatialConstants constants;

static const float KernelWeights[3] = { 1.0, 0.75, 0.5 };

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    int2 pixel = int2(dispatchThreadId.xy);
    int2 extent = int2(constants.extent);
    if (any(pixel >= extent))
        return;

    float rawDepth = sceneDepth.Load(int3(pixel, 0));
    float4 centerSurface = sceneNormal.Load(int3(pixel, 0));
    if (rawDepth >= 0.9999 || rawDepth <= 0.0 || dot(centerSurface.xyz, centerSurface.xyz) < 1e-6)
    {
        outputAo[pixel] = float4(1.0, 0.0, 0.0, rawDepth);
        return;
    }

    float3 normal = normalize(centerSurface.xyz);
    float reversedDepth = 1.0 - rawDepth;
    float2 gradient = giSurfaceGradient(sceneDepth, pixel, extent, reversedDepth);
    int stepWidth = int(clamp(constants.stepWidth, 1u, 8u));
    float centerValue = saturate(inputAo.Load(int3(pixel, 0)).r);
    float sum = centerValue;
    float total = 1.0;

    for (int y = -2; y <= 2; y++)
    for (int x = -2; x <= 2; x++)
    {
        if (x == 0 && y == 0)
            continue;
        int2 tap = pixel + int2(x, y) * stepWidth;
        if (any(tap < 0) || any(tap >= extent))
            continue;
        float tapDepth = sceneDepth.Load(int3(tap, 0));
        if (tapDepth >= 0.9999 || tapDepth <= 0.0)
            continue;
        float3 tapNormal = sceneNormal.Load(int3(tap, 0)).xyz;
        if (dot(tapNormal, tapNormal) < 1e-6)
            continue;
        float similarity = saturate(dot(normal, normalize(tapNormal)));
        if (similarity < 0.82)
            continue;
        float2 pixelOffset = float2(tap - pixel);
        float planeWeight = giPlaneWeight(reversedDepth, 1.0 - tapDepth, gradient, pixelOffset);
        if (planeWeight <= 1e-5)
            continue;
        float tapValue = saturate(inputAo.Load(int3(tap, 0)).r);
        float spatialWeight = KernelWeights[abs(x)] * KernelWeights[abs(y)];
        float valueDelta = abs(tapValue - centerValue);
        float edgeStop = exp(-valueDelta * valueDelta * 8.0);
        float weight = spatialWeight * planeWeight * pow(similarity, constants.normalPower) * edgeStop;
        sum += tapValue * weight;
        total += weight;
    }

    outputAo[pixel] = float4(saturate(sum / max(total, 1e-5)), 0.0, 0.0, rawDepth);
}
