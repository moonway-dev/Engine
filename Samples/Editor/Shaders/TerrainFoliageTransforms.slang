struct FoliageInstance
{
    float4 positionScale;
    float4 rotationSize;
};

[[vk::binding(0, 2)]] StructuredBuffer<FoliageInstance> foliageInstances;

static float3 rotateFoliage(float3 position, float2 sineCosine)
{
    return float3(sineCosine.y * position.x + sineCosine.x * position.z, position.y,
        sineCosine.y * position.z - sineCosine.x * position.x);
}

static VertexInput foliageVertex(VertexInput input, uint instanceId)
{
    FoliageInstance instance = foliageInstances[instanceId];
    float3 size = instance.rotationSize.zwz;
    float2 sineCosine = instance.rotationSize.xy;
    input.position = instance.positionScale.xyz
        + rotateFoliage(input.position * size, sineCosine) * instance.positionScale.w;
    input.normal = rotateFoliage(input.normal / size, sineCosine);
    input.tangent.xyz = rotateFoliage(input.tangent.xyz * size, sineCosine);
    return input;
}
