[[vk::binding(0, 0)]] ConstantBuffer<SsaoData> data;
[[vk::binding(1, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(2, 0)]] Texture2D<float4> sceneNormal;
[[vk::binding(3, 0)]] RWTexture2D<float4> aoOutput;

struct SsaoData
{
    float4x4 viewProjection;
    float4x4 inverseViewProjection;
    float4 cameraPositionAndRadius;
    float4 extentSamplesFrame;
};

float3 reconstructWorld(uint2 pixel, float depth, uint2 extent)
{
    float2 uv = (float2(pixel) + 0.5) / float2(extent);
    float4 world = mul(data.inverseViewProjection, float4(uv * 2.0 - 1.0, depth, 1.0));
    return world.xyz / max(abs(world.w), 1e-6);
}

float interleavedGradientNoise(uint2 pixel, uint frame)
{
    float2 shifted = float2(pixel) + float(frame & 63u) * float2(5.588238, 5.588238);
    return frac(52.9829189 * frac(0.06711056 * shifted.x + 0.00583715 * shifted.y));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void csMain(uint3 dispatchThreadId : SV_DispatchThreadID)
{
    uint2 extent = uint2(data.extentSamplesFrame.xy);
    uint2 pixel = dispatchThreadId.xy;
    if (any(pixel >= extent))
        return;
    float depth = sceneDepth.Load(int3(pixel, 0));
    float4 surface = sceneNormal.Load(int3(pixel, 0));
    if (depth >= 0.9999 || depth <= 0.0 || dot(surface.xyz, surface.xyz) < 1e-6)
    {
        aoOutput[pixel] = float4(1.0, 0.0, 0.0, depth);
        return;
    }
    float3 position = reconstructWorld(pixel, depth, extent);
    float3 normal = normalize(surface.xyz);
    float3 toCamera = data.cameraPositionAndRadius.xyz - position;
    if (dot(normal, toCamera) < 0.0)
        normal = -normal;
    float3 axis = abs(normal.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tangent = normalize(cross(axis, normal));
    float3 bitangent = cross(normal, tangent);
    float radius = max(data.cameraPositionAndRadius.w, 0.05);
    uint samples = clamp(uint(data.extentSamplesFrame.z), 1u, 64u);
    uint frame = uint(data.extentSamplesFrame.w);
    float rotation = interleavedGradientNoise(pixel, frame) * 6.2831853;
    float occlusion = 0.0;
    float validSamples = 0.0;
    for (uint sampleIndex = 0; sampleIndex < samples; sampleIndex++)
    {
        float fraction = (float(sampleIndex) + 0.5) / float(samples);
        float angle = rotation + float(sampleIndex) * 2.39996323;
        float sinTheta = sqrt(fraction);
        float cosTheta = sqrt(saturate(1.0 - fraction));
        float scale = lerp(0.12, 1.0, fraction * fraction);
        float3 sampleDirection = tangent * (cos(angle) * sinTheta) + bitangent * (sin(angle) * sinTheta) + normal * cosTheta;
        float3 samplePosition = position + sampleDirection * (radius * scale);
        float4 clip = mul(data.viewProjection, float4(samplePosition, 1.0));
        if (clip.w <= 1e-6 || any(abs(clip.xy) > clip.w))
            continue;
        float2 uv = clip.xy / clip.w * 0.5 + 0.5;
        uint2 samplePixel = min(uint2(uv * float2(extent)), extent - 1u);
        if (all(samplePixel == pixel))
            continue;
        float sampleDepth = sceneDepth.Load(int3(samplePixel, 0));
        if (sampleDepth >= 0.9999 || sampleDepth <= 0.0 || sampleDepth >= clip.z / clip.w)
            continue;
        float3 occluderPosition = reconstructWorld(samplePixel, sampleDepth, extent);
        float distanceToOccluder = length(occluderPosition - position);
        float rangeWeight = smoothstep(0.0, 1.0, saturate(1.0 - distanceToOccluder / radius));
        if (rangeWeight <= 0.0)
            continue;
        float3 occluderDelta = occluderPosition - position;
        float hemisphere = saturate(dot(normal, occluderDelta / max(distanceToOccluder, 1e-5)));
        occlusion += hemisphere * rangeWeight;
        validSamples += 1.0;
    }
    float ao = validSamples > 0.0 ? saturate(1.0 - occlusion / validSamples) : 1.0;
    aoOutput[pixel] = float4(ao, 0.0, 0.0, depth);
}
