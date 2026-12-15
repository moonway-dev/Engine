float shadowViewDepth(float3 worldPosition)
{
    return dot(worldPosition - shadow.cameraPositionAndNear.xyz, shadow.cameraForwardAndDistance.xyz);
}

uint shadowCascade(float depth)
{
    return depth > shadow.splitDepths.z ? 3u : depth > shadow.splitDepths.y ? 2u : depth > shadow.splitDepths.x ? 1u : 0u;
}

float2 shadowAtlasUv(uint cascade, float2 localUv, float2 offset)
{
    float4 tile = shadow.atlasTiles[cascade];
    float texel = shadow.biasParameters.z;
    return clamp(tile.xy + localUv * tile.zw + offset * texel, tile.xy + texel * 0.5, tile.xy + tile.zw - texel * 0.5);
}

float sampleShadowCascade(uint cascade, float3 worldPosition, float3 geometryNormal)
{
    float4 metrics = shadow.cascadeMetrics[cascade];
    float nDotL = saturate(dot(geometryNormal, -shadow.lightDirectionAndStrength.xyz));
    float normalOffset = shadow.biasParameters.y * metrics.x * sqrt(saturate(1.0 - nDotL * nDotL));
    float4 lightPosition = mul(shadow.lightViewProjections[cascade], float4(worldPosition + geometryNormal * normalOffset, 1.0));
    float3 projected = lightPosition.xyz / lightPosition.w;
    float2 localUv = float2(projected.x * 0.5 + 0.5, projected.y * 0.5 + 0.5);
    if (any(localUv < 0.0) || any(localUv > 1.0) || projected.z < 0.0 || projected.z > 1.0)
        return 1.0;
    float receiverDepth = projected.z - shadow.biasParameters.x * metrics.x / metrics.y;
    float radius = shadow.quality == 0u ? 1.0 : shadow.quality == 1u ? 2.0 : 3.0;
    if (shadow.quality == 3u)
    {
        float blockerDepth = 0.0;
        float blockers = 0.0;
        float searchRadius = min(shadow.filterParameters.w, max(1.0, tan(shadow.filterParameters.z) * metrics.y * receiverDepth / metrics.x));
        for (uint index = 0u; index < 16u; index++)
        {
            float angle = float(index) * 2.39996323;
            float2 offset = float2(cos(angle), sin(angle)) * sqrt((float(index) + 0.5) / 16.0) * searchRadius;
            float2 atlasUv = shadowAtlasUv(cascade, localUv, offset);
            uint2 pixel = uint2(atlasUv / shadow.biasParameters.z);
            float sampleDepth = shadowMap.Load(int3(pixel, 0)).x;
            if (sampleDepth < receiverDepth)
            {
                blockerDepth += sampleDepth;
                blockers += 1.0;
            }
        }
        if (blockers == 0.0)
            return 1.0;
        float separation = max(0.0, receiverDepth - blockerDepth / blockers) * metrics.y;
        radius = clamp(tan(shadow.filterParameters.z) * separation / metrics.x, 1.0, shadow.filterParameters.w);
    }
    if (shadow.quality == 2u)
    {
        float4 tile = shadow.atlasTiles[cascade];
        float texel = shadow.biasParameters.z;
        float2 uv = tile.xy + localUv * tile.zw;
        if (all(uv >= tile.xy + 3.5 * texel) && all(uv <= tile.xy + tile.zw - 3.5 * texel))
        {
            float2 f = frac(uv / texel - 0.5);
            float2 base = uv - f * texel;
            float4 wx = float4(3.0 - 2.0 * f.x, 7.0 - 2.0 * f.x, 5.0 + 2.0 * f.x, 1.0 + 2.0 * f.x);
            float4 wy = float4(3.0 - 2.0 * f.y, 7.0 - 2.0 * f.y, 5.0 + 2.0 * f.y, 1.0 + 2.0 * f.y);
            float4 pairs = float4(-3.0, -1.0, 1.0, 3.0);
            float4 u = base.x + texel * (pairs + float4(2.0 - f.x, 4.0 - f.x, 2.0 + f.x, f.x) / wx);
            float4 v = base.y + texel * (pairs + float4(2.0 - f.y, 4.0 - f.y, 2.0 + f.y, f.y) / wy);
            float sum = 0.0;
            [unroll]
            for (int j = 0; j < 4; j++)
            [unroll]
            for (int i = 0; i < 4; i++)
                sum += shadowMap.SampleCmpLevelZero(shadowSampler, float2(u[i], v[j]), receiverDepth) * wx[i] * wy[j];
            return sum * (1.0 / 256.0);
        }
    }
    int kernel = shadow.quality == 0u ? 1 : shadow.quality == 1u ? 2 : 3;
    float visibility = 0.0;
    float totalWeight = 0.0;
    for (int y = -kernel; y <= kernel; y++)
    for (int x = -kernel; x <= kernel; x++)
    {
        float weight = float((kernel + 1 - abs(x)) * (kernel + 1 - abs(y)));
        float2 offset = float2(x, y) * radius / float(kernel);
        visibility += shadowMap.SampleCmpLevelZero(shadowSampler, shadowAtlasUv(cascade, localUv, offset), receiverDepth) * weight;
        totalWeight += weight;
    }
    return visibility / totalWeight;
}

float sampleCascadedVisibility(float3 worldPosition, float3 geometryNormal)
{
    if (shadow.lightIndex < 0 || shadow.lightDirectionAndStrength.w <= 0.0)
        return 1.0;
    float depth = shadowViewDepth(worldPosition);
    if (depth < shadow.cameraPositionAndNear.w || depth >= shadow.cameraForwardAndDistance.w)
        return 1.0;
    uint cascade = shadowCascade(depth);
    float visibility = sampleShadowCascade(cascade, worldPosition, geometryNormal);
    if (cascade < 3u && shadow.filterParameters.x > 0.0)
    {
        float nearDepth = cascade == 0u ? shadow.cameraPositionAndNear.w : shadow.splitDepths[cascade - 1u];
        float farDepth = shadow.splitDepths[cascade];
        float blend = saturate((depth - farDepth + (farDepth - nearDepth) * shadow.filterParameters.x) / ((farDepth - nearDepth) * shadow.filterParameters.x));
        if (blend > 0.0)
            visibility = lerp(visibility, sampleShadowCascade(cascade + 1u, worldPosition, geometryNormal), blend);
    }
    float fadeWidth = max(0.001, shadow.cameraForwardAndDistance.w * shadow.filterParameters.y);
    float fade = saturate((shadow.cameraForwardAndDistance.w - depth) / fadeWidth);
    return saturate(1.0 - (1.0 - visibility) * fade);
}
