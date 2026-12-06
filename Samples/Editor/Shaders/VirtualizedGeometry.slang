struct ClusterData
{
    float3 boundsCenter;
    float boundsRadius;
    float error;
    uint vertexOffset;
    uint vertexCount;
    uint indexOffset;
    uint indexCount;
    int childGroup;
    uint groupIndex;
    uint padding;
};

struct MeshClusterConstants
{
    uint indexStride;
    uint visibleBase;
    uint clusterCount;
    uint tessellation;
    float displacementScale;
    float maxDisplacement;
    float2 padding;
};

[[vk::binding(0, 2)]] ConstantBuffer<MeshClusterConstants> meshClusters;
[[vk::binding(1, 2)]] StructuredBuffer<ClusterData> clusterData;
[[vk::binding(2, 2)]] StructuredBuffer<float4> clusterDeformed;
[[vk::binding(3, 2)]] StructuredBuffer<uint> clusterIndices;
[[vk::binding(4, 2)]] StructuredBuffer<uint> clusterVisible;

static VertexInput loadClusterVertex(uint vertexId, uint instanceId)
{
    uint clusterIndex = clusterVisible[meshClusters.visibleBase + instanceId];
    ClusterData cluster = clusterData[clusterIndex];
    uint index = clusterIndices[cluster.indexOffset + (vertexId < cluster.indexCount ? vertexId : 0u)];
    uint vertex = cluster.vertexOffset + index;
    float4 packed0 = clusterDeformed[vertex * 3u + 0u];
    float4 packed1 = clusterDeformed[vertex * 3u + 1u];
    float4 packed2 = clusterDeformed[vertex * 3u + 2u];
    VertexInput input;
    input.position = packed0.xyz;
    input.normal = float3(packed0.w, packed1.xy);
    input.uv = packed1.zw;
    input.tangent = packed2;
    if (meshClusters.tessellation != 0u)
    {
        float2 uv = input.uv * material.uvScale + material.uvOffset;
        float height = heightTexture.SampleLevel(materialSampler, uv, 0.0).r;
        float displacement = clamp((height - 0.5) * 2.0 * meshClusters.displacementScale,
            -meshClusters.maxDisplacement, meshClusters.maxDisplacement);
        if (dot(input.normal, input.normal) > 1e-12)
            input.position += normalize(input.normal) * displacement;
    }
    return input;
}
