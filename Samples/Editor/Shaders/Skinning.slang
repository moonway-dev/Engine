
struct SkinnedVertexSource
{
    float4 positionUv;
    float4 normalUv;
    float4 tangent;
    float4 boneIndices;
    float4 boneWeights;
};

struct SkinPaletteEntry
{
    float4 row0;
    float4 row1;
    float4 row2;
    float4 row3;
};

struct SkinningPush
{
    uint vertexCount;
    uint padding0;
    uint padding1;
    uint padding2;
};

[[vk::binding(0, 0)]] StructuredBuffer<SkinnedVertexSource> skinSource;
[[vk::binding(1, 0)]] RWStructuredBuffer<float4> skinOutput;
[[vk::binding(2, 0)]] StructuredBuffer<SkinPaletteEntry> skinPalette;
[[vk::push_constant]] SkinningPush push;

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

    SkinnedVertexSource source = skinSource[vertexIndex];
    uint4 boneIndices = uint4(
        (uint)(source.boneIndices.x + 0.5),
        (uint)(source.boneIndices.y + 0.5),
        (uint)(source.boneIndices.z + 0.5),
        (uint)(source.boneIndices.w + 0.5));
    float4 weights = source.boneWeights;

    float4x4 skin = weights.x * LoadPalette(boneIndices.x)
        + weights.y * LoadPalette(boneIndices.y)
        + weights.z * LoadPalette(boneIndices.z)
        + weights.w * LoadPalette(boneIndices.w);

    float4 position = mul(skin, float4(source.positionUv.xyz, 1.0));
    float3 normal = mul((float3x3)skin, source.normalUv.xyz);
    float3 tangent = mul((float3x3)skin, source.tangent.xyz);
    normal = dot(normal, normal) > 1e-12 ? normalize(normal) : source.normalUv.xyz;
    tangent = dot(tangent, tangent) > 1e-12 ? normalize(tangent) : source.tangent.xyz;

    uint base = vertexIndex * 3;
    skinOutput[base + 0] = float4(position.xyz, normal.x);
    skinOutput[base + 1] = float4(normal.y, normal.z, source.positionUv.w, source.normalUv.w);
    skinOutput[base + 2] = float4(tangent, source.tangent.w);
}
