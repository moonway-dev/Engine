struct Cluster
{
    float3 center;
    float radius;
    float error;
    uint vertexOffset;
    uint vertexCount;
    uint indexOffset;
    uint indexCount;
    int childGroup;
    uint groupIndex;
    uint padding;
};

struct Group
{
    float3 center;
    float radius;
    float error;
    uint first;
    uint count;
    int parent;
};

struct Selection
{
    float4x4 model;
    float4x4 clip;
    float4 positionNear;
    float4 forwardProjection;
    float4 settings;
    uint4 range;
};

[[vk::binding(0, 0)]] ConstantBuffer<Selection> selection;
[[vk::binding(1, 0)]] StructuredBuffer<Cluster> clusters;
[[vk::binding(2, 0)]] StructuredBuffer<Group> groups;
[[vk::binding(3, 0)]] RWStructuredBuffer<uint> visible;
[[vk::binding(4, 0)]] RWStructuredBuffer<uint> arguments;

bool isVisible(float3 center, float radius)
{
    float4 point = mul(selection.clip, float4(center, 1.0));
    float4 x = selection.clip[0], y = selection.clip[1], z = selection.clip[2], w = selection.clip[3];
    float3 one = float3(1.0);
    float margin = max(radius, 1e-4) + selection.settings.z;
    float epsilon = 1e-5 * max(1.0, max(abs(point.w), max(abs(point.z), max(abs(point.x), abs(point.y)))));
    return !(point.w + point.x < -margin * dot(abs((w + x).xyz), one) - epsilon
        || point.w - point.x < -margin * dot(abs((w - x).xyz), one) - epsilon
        || point.w + point.y < -margin * dot(abs((w + y).xyz), one) - epsilon
        || point.w - point.y < -margin * dot(abs((w - y).xyz), one) - epsilon
        || point.z < -margin * dot(abs(z.xyz), one) - epsilon
        || point.w - point.z < -margin * dot(abs((w - z).xyz), one) - epsilon);
}

Cluster refinementParent(uint index)
{
    Cluster parent = clusters[index];
    uint start = groups[parent.groupIndex].first;
    while (index > start && clusters[index - 1u].childGroup == parent.childGroup)
        index--;
    return clusters[index];
}

bool descend(Cluster parent, Group child, int level)
{
    if (selection.settings.x >= 0.0)
        return level < int(selection.settings.x);
    if (selection.settings.y > 0.5)
        return true;
    float3 center = mul(selection.model, float4(child.center, 1.0)).xyz;
    float depth = max(dot(center - selection.positionNear.xyz, selection.forwardProjection.xyz)
        - (child.radius + selection.settings.z) * selection.settings.w, selection.positionNear.w);
    return parent.error * selection.forwardProjection.w / depth > asfloat(selection.range.w);
}

[numthreads(64, 1, 1)]
[shader("compute")]
void csMain(uint3 thread : SV_DispatchThreadID)
{
    if (thread.x >= selection.range.x)
        return;
    Cluster candidate = clusters[thread.x];
    if (!isVisible(candidate.center, candidate.radius))
        return;
    uint groupIndex = candidate.groupIndex;
    int level = 0;
    while (groupIndex != 0u && level < 32)
    {
        int parent = groups[groupIndex].parent;
        if (parent < 0)
            return;
        groupIndex = clusters[parent].groupIndex;
        level++;
    }
    if (groupIndex != 0u || (candidate.childGroup >= 0 && descend(refinementParent(thread.x), groups[candidate.childGroup], level)))
        return;
    groupIndex = candidate.groupIndex;
    for (int depth = level; depth >= 0; depth--)
    {
        Group group = groups[groupIndex];
        if (!isVisible(group.center, group.radius))
            return;
        if (depth == 0)
            break;
        Cluster parent = refinementParent(uint(group.parent));
        if (!descend(parent, group, depth - 1))
            return;
        groupIndex = parent.groupIndex;
    }
    uint instance;
    InterlockedAdd(arguments[selection.range.z + 1u], 1u, instance);
    InterlockedMax(arguments[selection.range.z], candidate.indexCount);
    visible[selection.range.y + instance] = thread.x;
}
