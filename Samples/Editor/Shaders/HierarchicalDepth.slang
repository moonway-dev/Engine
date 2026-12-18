struct OcclusionConstants
{
    float4x4 clip;
    uint4 extent;
    uint4 pass;
};
struct OcclusionBounds
{
    float4 minimum;
    float4 maximum;
};
[[vk::binding(0, 0)]] ConstantBuffer<OcclusionConstants> occlusion;
[[vk::binding(1, 0)]] Texture2D<float> depth;
[[vk::binding(2, 0)]] RWStructuredBuffer<float> pyramid;
[[vk::binding(3, 0)]] StructuredBuffer<OcclusionBounds> bounds;
[[vk::binding(4, 0)]] RWStructuredBuffer<uint> arguments;

[shader("compute")]
[numthreads(8, 8, 1)]
void csBuild(uint3 thread : SV_DispatchThreadID)
{
    uint width = occlusion.extent.x;
    uint height = occlusion.extent.y;
    if (thread.x >= width || thread.y >= height)
        return;
    float value = 0.0;
    if (occlusion.extent.z == 0xffffffffu)
        value = depth.Load(int3(thread.xy, 0));
    else
    {
        uint2 sourceSize = occlusion.pass.xy;
        for (uint y = 0; y < 2; y++)
        for (uint x = 0; x < 2; x++)
        {
            uint2 pixel = min(thread.xy * 2u + uint2(x, y), sourceSize - 1u);
            value = max(value, pyramid[occlusion.extent.z + pixel.y * sourceSize.x + pixel.x]);
        }
    }
    pyramid[occlusion.extent.w + thread.y * width + thread.x] = value;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void csCull(uint3 thread : SV_DispatchThreadID)
{
    if (thread.x >= occlusion.pass.z)
        return;
    OcclusionBounds box = bounds[thread.x];
    float2 lower = float2(1.0);
    float2 upper = float2(0.0);
    float nearest = 1.0;
    for (uint corner = 0; corner < 8; corner++)
    {
        float3 p = float3(corner & 1u ? box.maximum.x : box.minimum.x,
            corner & 2u ? box.maximum.y : box.minimum.y, corner & 4u ? box.maximum.z : box.minimum.z);
        float4 projected = mul(occlusion.clip, float4(p, 1.0));
        if (!all(isfinite(projected)) || projected.w <= 1e-5 || projected.z <= 0.0)
            return;
        float3 ndc = projected.xyz / projected.w;
        if (any(abs(ndc.xy) > 1.0) || ndc.z > 1.0)
            return;
#if defined(HIZ_FLIP_Y) && HIZ_FLIP_Y
        ndc.y = -ndc.y;
#endif
        lower = min(lower, ndc.xy * 0.5 + 0.5);
        upper = max(upper, ndc.xy * 0.5 + 0.5);
        nearest = min(nearest, ndc.z);
    }
    uint2 size = occlusion.extent.xy;
    lower = saturate(lower - 2.0 / float2(size));
    upper = saturate(upper + 2.0 / float2(size));
    uint2 lo = min(uint2(floor(lower * float2(size))), size - 1u);
    uint2 hi = min(uint2(ceil(upper * float2(size))), size - 1u);
    uint offset = 0u;
    while (any(hi - lo > 2u) && any(size > 1u))
    {
        offset += size.x * size.y;
        size = (size + 1u) / 2u;
        lo /= 2u;
        hi /= 2u;
    }
    float farthest = 0.0;
    for (uint y = lo.y; y <= hi.y; y++)
    for (uint x = lo.x; x <= hi.x; x++)
        farthest = max(farthest, pyramid[offset + y * size.x + x]);
    if (nearest > farthest + 2e-5)
        arguments[thread.x * 5u + 1u] = 0u;
}
