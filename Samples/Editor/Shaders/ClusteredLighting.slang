struct GpuLight
{
    float4 positionRange;
    float4 directionOuterCos;
    float4 colorIntensity;
    float4 parameters;
};

struct ClusteredLightConstants
{
    float4 cameraPositionNear;
    float4 cameraForwardFar;
    float4 extentAndTileCounts;
    float4 counts;
    float4x4 viewProjection;
};

static const uint ClusterSliceCount = 16u;
static const uint ClusterListCapacity = 32u;
static const uint ClusterOverflow = 0x80000000u;

float clusterDepth(ClusteredLightConstants grid, float3 position)
{
    return dot(position - grid.cameraPositionNear.xyz, grid.cameraForwardFar.xyz);
}

uint clusterListOffset(ClusteredLightConstants grid, float3 position)
{
    float4 clip = mul(grid.viewProjection, float4(position, 1));
    float2 pixel = saturate(clip.xy / max(clip.w, 1e-6) * 0.5 + 0.5) * grid.extentAndTileCounts.xy;
    uint2 tiles = uint2(grid.extentAndTileCounts.zw);
    uint2 tile = min(uint2(pixel) / max(uint(grid.counts.z), 1u), tiles - 1u);
    float nearPlane = grid.cameraPositionNear.w;
    float farPlane = grid.cameraForwardFar.w;
    float depth = clamp(clusterDepth(grid, position), nearPlane, farPlane);
    uint slice = min(uint(log2(depth / nearPlane) * (float(ClusterSliceCount) / log2(farPlane / nearPlane))), ClusterSliceCount - 1u);
    return ((slice * tiles.y + tile.y) * tiles.x + tile.x) * (ClusterListCapacity + 1u);
}

float3 environmentLighting(StructuredBuffer<GpuLight> lights, ClusteredLightConstants grid)
{
    float3 radiance = float3(0.0);
    for (uint index = 0u; index < uint(grid.counts.y); index++)
        radiance += max(lights[index].colorIntensity.rgb, float3(0.0)) * max(lights[index].colorIntensity.w, 0.0);
    return saturate(radiance);
}

void evaluateGpuLight(GpuLight light, float3 position, out float3 direction, out float attenuation)
{
    if (light.parameters.y < 0.5)
    {
        direction = -normalize(light.directionOuterCos.xyz);
        attenuation = 1.0;
        return;
    }
    float3 delta = light.positionRange.xyz - position;
    float distanceSquared = dot(delta, delta);
    float distanceToLight = sqrt(distanceSquared);
    direction = delta / max(distanceToLight, 1e-4);
    float normalizedDistanceSquared = distanceSquared / max(light.positionRange.w * light.positionRange.w, 1e-8);
    float rangeFactor = saturate(1.0 - normalizedDistanceSquared * normalizedDistanceSquared);
    attenuation = rangeFactor * rangeFactor / max(distanceSquared, 1.0);
    if (light.parameters.y > 1.5)
    {
        float cone = dot(-direction, light.directionOuterCos.xyz);
        attenuation *= saturate((cone - light.directionOuterCos.w) / max(light.parameters.x - light.directionOuterCos.w, 1e-5));
    }
}
