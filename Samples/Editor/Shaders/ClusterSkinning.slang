struct ClusterVertexSource
{
    float4 positionNormalX;
    float4 normalYzUv;
    float4 tangent;
};

struct ClusterSkinVertex
{
    float4 joints;
    float4 weights;
};

struct SkinPaletteEntry
{
    float4 row0;
    float4 row1;
    float4 row2;
    float4 row3;
};

struct ClusterSkinningPush
{
    uint vertexCount;
    uint padding0;
    uint padding1;
    uint padding2;
};

[[vk::binding(0, 0)]] StructuredBuffer<ClusterVertexSource> clusterSource;
[[vk::binding(1, 0)]] RWStructuredBuffer<float4> clusterOutput;
[[vk::binding(2, 0)]] StructuredBuffer<ClusterSkinVertex> clusterSkin;
[[vk::binding(3, 0)]] StructuredBuffer<SkinPaletteEntry> skinPalette;
[[vk::push_constant]] ClusterSkinningPush push;

float4x4 LoadPalette(uint index)
{
    SkinPaletteEntry entry = skinPalette[index];
    return float4x4(entry.row0, entry.row1, entry.row2, entry.row3);
}

[shader("compute")]
[numthreads(64, 1, 1)]
void csMain(uint3 id : SV_DispatchThreadID)
{
    uint vertexIndex = id.x;
    if (vertexIndex >= push.vertexCount)
        return;

    ClusterVertexSource source = clusterSource[vertexIndex];
    ClusterSkinVertex skin = clusterSkin[vertexIndex];
    float3 position = source.positionNormalX.xyz;
    float3 normal = float3(source.positionNormalX.w, source.normalYzUv.xy);
    float2 uv = source.normalYzUv.zw;
    float4 tangent = source.tangent;
    uint4 boneIndices = uint4(
        (uint)(skin.joints.x + 0.5),
        (uint)(skin.joints.y + 0.5),
        (uint)(skin.joints.z + 0.5),
        (uint)(skin.joints.w + 0.5));
    float4 weights = skin.weights;

    float4x4 blend = weights.x * LoadPalette(boneIndices.x)
        + weights.y * LoadPalette(boneIndices.y)
        + weights.z * LoadPalette(boneIndices.z)
        + weights.w * LoadPalette(boneIndices.w);

    float4 skinnedPosition = mul(blend, float4(position, 1.0));
    float3 skinnedNormal = mul((float3x3)blend, normal);
    float3 skinnedTangent = mul((float3x3)blend, tangent.xyz);
    skinnedNormal = dot(skinnedNormal, skinnedNormal) > 1e-12 ? normalize(skinnedNormal) : normal;
    skinnedTangent = dot(skinnedTangent, skinnedTangent) > 1e-12 ? normalize(skinnedTangent) : tangent.xyz;

    uint base = vertexIndex * 3u;
    clusterOutput[base + 0u] = float4(skinnedPosition.xyz, skinnedNormal.x);
    clusterOutput[base + 1u] = float4(skinnedNormal.y, skinnedNormal.z, uv.x, uv.y);
    clusterOutput[base + 2u] = float4(skinnedTangent, tangent.w);
}
