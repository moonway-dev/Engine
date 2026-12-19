import RtData;

[[vk::binding(0, 0)]] ConstantBuffer<RtViewData> view;
[[vk::binding(1, 0)]] RaytracingAccelerationStructure scene;
[[vk::binding(2, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> normalRoughness;
[[vk::binding(4, 0)]] RWTexture2D<float4> aoOutput;
[[vk::binding(5, 0)]] ConstantBuffer<RtAoData> ao;

struct RtAoData
{
    float4 radiusSamplesIntensityFrame;
};

struct AoPayload
{
    float occluded;
};

[shader("raygeneration")]
void rayGen()
{
    uint2 pixel = DispatchRaysIndex().xy;
    uint2 extent = DispatchRaysDimensions().xy;
    uint2 sourceExtent = uint2(view.extentAndFrame.xy);
    uint2 sourcePixel = min(uint2((float2(pixel) + 0.5) * float2(sourceExtent) / float2(extent)), sourceExtent - 1u);
    float depth = sceneDepth.Load(int3(sourcePixel, 0));
    float3 normal = normalRoughness.Load(int3(sourcePixel, 0)).xyz;
    if (depth >= view.extentAndFrame.w || depth <= 0.0 || dot(normal, normal) < 1e-6)
    {
        aoOutput[pixel] = float4(1.0, 0.0, 0.0, depth);
        return;
    }

    float2 uv = (float2(sourcePixel) + 0.5) / float2(sourceExtent);
    float3 position = rtWorldPosition(uv, depth, view);
    normal = normalize(normal);
    if (dot(normal, view.cameraPositionAndMaxDistance.xyz - position) < 0.0)
        normal = -normal;
    float radius = max(ao.radiusSamplesIntensityFrame.x, 0.01);
    uint samples = clamp(uint(ao.radiusSamplesIntensityFrame.y), 1u, RtMaximumSamples);
    uint frame = uint(ao.radiusSamplesIntensityFrame.w);
    float offset = rtSurfaceOffset(position, normal, view);
    float visible = 0.0;
    for (uint sampleIndex = 0; sampleIndex < samples; sampleIndex++)
    {
        float2 xi = rtSequence(pixel, frame, sampleIndex);
        float3 direction = rtCosineDirection(normal, xi);
        RayDesc ray;
        ray.Origin = position + normal * offset;
        ray.Direction = direction;
        ray.TMin = offset;
        ray.TMax = radius;
        AoPayload payload = (AoPayload)0;
        payload.occluded = 0.0;
        TraceRay(scene, RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH,
            RtSurfaceRayMask, 0, 0, 0, ray, payload);
        visible += 1.0 - payload.occluded;
    }
    float visibility = visible / float(samples);
    aoOutput[pixel] = float4(visibility, 0.0, 0.0, depth);
}

[shader("miss")]
void missMain(inout AoPayload payload)
{
    payload.occluded = 0.0;
}

[shader("closesthit")]
void closestHitMain(inout AoPayload payload, BuiltInTriangleIntersectionAttributes attributes)
{
    payload.occluded = 1.0;
}
