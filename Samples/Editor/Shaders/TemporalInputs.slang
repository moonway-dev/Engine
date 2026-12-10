[[vk::binding(0, 0)]] Texture2D<float4> engineMotion;
[[vk::binding(1, 0)]] RWTexture2D<float2> vendorMotion;

struct MotionConstants
{
    float4x4 previousSkyFromCurrentClip;
    float4 jitterAndDelta;
    float screenYSign;
    uint reset;
    float2 padding;
};
[[vk::push_constant]] MotionConstants motionConstants;

[shader("compute")]
[numthreads(8, 8, 1)]
void motionMain(uint3 thread : SV_DispatchThreadID)
{
    uint2 extent;
    engineMotion.GetDimensions(extent.x, extent.y);
    if (any(thread.xy >= extent))
        return;

    float2 result = 0.0;
    if (motionConstants.reset == 0)
    {
        float4 stored = engineMotion.Load(int3(thread.xy, 0));
        float2 screen = float2(1.0, motionConstants.screenYSign);
        if (stored.w > 0.0)
            result = -stored.xy * screen * float2(extent) + motionConstants.jitterAndDelta.zw;
        else
        {
            float2 uv = (float2(thread.xy) + 0.5 - motionConstants.jitterAndDelta.xy) / float2(extent);
            float2 ndc = (uv * 2.0 - 1.0) * screen;
            float4 previous = mul(motionConstants.previousSkyFromCurrentClip, float4(ndc, 1.0, 1.0));
            if (previous.w > 1e-6)
                result = (previous.xy / previous.w - ndc) * screen * float2(extent) * 0.5;
        }
    }
    vendorMotion[thread.xy] = all(isfinite(result)) ? clamp(result, -65504.0, 65504.0) : float2(0.0);
}

[[vk::binding(2, 0)]] Texture2D<float4> reflectionMetadata;
[[vk::binding(3, 0)]] RWTexture2D<float> hitDistance;
[[vk::binding(10, 0)]] Texture2D<float4> diffuseResponse;
[[vk::binding(11, 0)]] Texture2D<float4> specularAndOcclusion;
[[vk::binding(12, 0)]] RWTexture2D<float4> diffuseAlbedo;

[shader("compute")]
[numthreads(8, 8, 1)]
void rayGuidesMain(uint3 thread : SV_DispatchThreadID)
{
    uint2 extent;
    reflectionMetadata.GetDimensions(extent.x, extent.y);
    if (any(thread.xy >= extent))
        return;
    int3 pixel = int3(thread.xy, 0);
    float4 material = diffuseResponse.Load(pixel);
    float occlusion = specularAndOcclusion.Load(pixel).a;
    float3 albedo = material.a < 0.0 ? material.rgb : material.rgb / max(occlusion, 1e-8);
    diffuseAlbedo[thread.xy] = float4(albedo, 1.0);
    hitDistance[thread.xy] = reflectionMetadata.Load(pixel).y;
}

[[vk::binding(4, 0)]] Texture2D<float4> opaqueColor;
[[vk::binding(5, 0)]] Texture2D<float4> compositedColor;
[[vk::binding(6, 0)]] RWTexture2D<float> reactiveMask;

[shader("compute")]
[numthreads(8, 8, 1)]
void reactiveMaskMain(uint3 thread : SV_DispatchThreadID)
{
    uint2 extent;
    opaqueColor.GetDimensions(extent.x, extent.y);
    if (any(thread.xy >= extent))
        return;
    float3 opaque = opaqueColor.Load(int3(thread.xy, 0)).rgb;
    float3 composited = compositedColor.Load(int3(thread.xy, 0)).rgb;
    float3 difference = abs(composited - opaque) / (1.0 + max(composited, opaque));
    reactiveMask[thread.xy] = min(0.9, max(difference.r, max(difference.g, difference.b)));
}

[[vk::binding(7, 0)]] Texture2D<float4> fallbackColor;
[[vk::binding(8, 0)]] SamplerState fallbackSampler;
[[vk::binding(9, 0)]] RWTexture2D<float4> fallbackOutput;
struct FallbackConstants
{
    uint2 outputExtent;
    float2 jitter;
};
[[vk::push_constant]] FallbackConstants fallbackConstants;

[shader("compute")]
[numthreads(8, 8, 1)]
void fallbackMain(uint3 thread : SV_DispatchThreadID)
{
    if (any(thread.xy >= fallbackConstants.outputExtent))
        return;
    uint2 sourceExtent;
    fallbackColor.GetDimensions(sourceExtent.x, sourceExtent.y);
    float2 uv = (float2(thread.xy) + 0.5) / float2(fallbackConstants.outputExtent);
    uv += fallbackConstants.jitter / float2(sourceExtent);
    float2 halfTexel = 0.5 / float2(sourceExtent);
    fallbackOutput[thread.xy] = fallbackColor.SampleLevel(fallbackSampler, clamp(uv, halfTexel, 1.0 - halfTexel), 0);
}
