#include "ClusteredLighting.slang"

[[vk::binding(0, 0)]] ConstantBuffer<ClusteredLightConstants> grid;
[[vk::binding(1, 0)]] StructuredBuffer<GpuLight> sceneLights;
[[vk::binding(2, 0)]] RWStructuredBuffer<uint> clusterLists;
[[vk::binding(3, 0)]] RWStructuredBuffer<uint4> groupStatistics;

groupshared uint4 statistics[64];

float4 normalizePlane(float4 plane)
{
    return plane / max(length(plane.xyz), 1e-6);
}

uint cullCluster(uint3 cluster, uint2 tiles)
{
    uint tileSize = uint(grid.counts.z);
    float2 minimum = float2(cluster.xy * tileSize) / grid.extentAndTileCounts.xy * 2.0 - 1.0;
    float2 maximum = min(float2((cluster.xy + 1u) * tileSize), grid.extentAndTileCounts.xy) / grid.extentAndTileCounts.xy * 2.0 - 1.0;
    float4 rowX = grid.viewProjection[0];
    float4 rowY = grid.viewProjection[1];
    float4 rowW = grid.viewProjection[3];
    float4 left = normalizePlane(rowX - minimum.x * rowW);
    float4 right = normalizePlane(maximum.x * rowW - rowX);
    float4 bottom = normalizePlane(rowY - minimum.y * rowW);
    float4 top = normalizePlane(maximum.y * rowW - rowY);
    float nearPlane = grid.cameraPositionNear.w;
    float step = log2(grid.cameraForwardFar.w / nearPlane) / float(ClusterSliceCount);
    float minDepth = nearPlane * exp2(step * float(cluster.z));
    float maxDepth = nearPlane * exp2(step * float(cluster.z + 1u));
    uint offset = ((cluster.z * tiles.y + cluster.y) * tiles.x + cluster.x) * (ClusterListCapacity + 1u);
    uint count = 0;
    for (uint index = uint(grid.counts.y); index < uint(grid.counts.x); index++)
    {
        float4 sphere = sceneLights[index].positionRange;
        float radius = max(sphere.w, 0.0) + 1e-3;
        float depth = clusterDepth(grid, sphere.xyz);
        if (depth + radius < minDepth || depth - radius > maxDepth)
            continue;
        float4 center = float4(sphere.xyz, 1);
        if (dot(left, center) < -radius || dot(right, center) < -radius ||
            dot(bottom, center) < -radius || dot(top, center) < -radius)
            continue;
        if (count < ClusterListCapacity)
            clusterLists[offset + 1u + count] = index;
        count++;
        if (count > ClusterListCapacity && grid.counts.w != 2.0)
            break;
    }
    clusterLists[offset] = count > ClusterListCapacity ? count | ClusterOverflow : count;
    return count;
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 cluster : SV_DispatchThreadID, uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    uint2 tiles = uint2(grid.extentAndTileCounts.zw);
    bool valid = all(cluster.xy < tiles);
    uint count = 0u;
    if (valid)
        count = cullCluster(cluster, tiles);
    if (grid.counts.w != 2.0)
        return;

    statistics[lane] = uint4(count, count, uint(count > ClusterListCapacity), uint(valid));
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (lane < stride)
        {
            uint4 other = statistics[lane + stride];
            statistics[lane].xzw += other.xzw;
            statistics[lane].y = max(statistics[lane].y, other.y);
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0u)
    {
        uint2 groups = (tiles + 7u) / 8u;
        uint offset = (group.z * groups.y + group.y) * groups.x + group.x;
        groupStatistics[offset] = statistics[0];
    }
}
