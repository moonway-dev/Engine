[[vk::binding(0, 3)]] ConstantBuffer<float4> terrainDetail;
[[vk::binding(1, 3)]] StructuredBuffer<float> terrainMorphOffsets;

void morphTerrainVertex(inout VertexInput input, uint vertexId)
{
    input.position.y += terrainMorphOffsets[vertexId] * terrainDetail.x;
}
