struct BrushExtent
{
    uint width;
    uint height;
    uint2 padding;
};

[[vk::binding(0, 0)]] ConstantBuffer<BrushExtent> extent;
[[vk::binding(1, 0)]] StructuredBuffer<float> heights;
[[vk::binding(2, 0)]] RWStructuredBuffer<float> averaged;

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 thread : SV_DispatchThreadID)
{
    if (thread.x >= extent.width || thread.y >= extent.height)
        return;
    uint stride = extent.width + 2u;
    uint start = thread.y * stride + thread.x;
    float sum = 0.0;
    for (uint row = 0u; row < 3u; row++)
    for (uint column = 0u; column < 3u; column++)
        sum += heights[start + row * stride + column];
    averaged[thread.y * extent.width + thread.x] = sum / 9.0;
}
