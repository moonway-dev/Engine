struct VertexRecord
{
    float4 a;
    float4 b;
    float4 c;
};

struct RtVertexData
{
    float4 position;
    float4 normal;
    float4 tangent;
    float4 uv;
};

struct RtShadingPush
{
    uint vertexOffset;
    uint vertexCount;
    uint padding0;
    uint padding1;
};

[[vk::binding(0, 0)]] StructuredBuffer<VertexRecord> deformedVertices;
[[vk::binding(1, 0)]] RWStructuredBuffer<RtVertexData> shadingVertices;
[[vk::push_constant]] RtShadingPush push;

[shader("compute")]
[numthreads(64, 1, 1)]
void csMain(uint3 id : SV_DispatchThreadID)
{
    uint vertexIndex = id.x;
    if (vertexIndex >= push.vertexCount)
        return;

    VertexRecord source = deformedVertices[vertexIndex];
    RtVertexData vertex;
    vertex.position = float4(source.a.xyz, 1.0);
    vertex.normal = float4(source.a.w, source.b.xy, 0.0);
    vertex.uv = float4(source.b.zw, 0.0, 0.0);
    vertex.tangent = source.c;
    shadingVertices[push.vertexOffset + vertexIndex] = vertex;
}
