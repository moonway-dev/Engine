//#param float Strength = 0.6 [0,1] "Motion blur intensity"
//#param float MaxLength = 24 [1,64] "Maximum blur length in screen pixels"
//#param float Shutter = 0.5 [0,1] "Exposure duration relative to one frame"
//#param float DepthThreshold = 0.02 [0.001,0.1] "Relative linear-depth tolerance for rejecting foreground/background bleed"
//#param float MotionThreshold = 0.35 [0.05,1] "Velocity consistency tolerance between neighboring pixels"
//#require depth motion

// Post-process bindings provided by Engine.Rendering.RendererModule:
// 0 = source color, 1 = scene depth, 2 = motion vectors, 3 = linear sampler.
[[vk::binding(0, 0)]] Texture2D<float4> sceneColor;
[[vk::binding(1, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(2, 0)]] Texture2D<float4> sceneMotion;
[[vk::binding(3, 0)]] SamplerState linearSampler;

struct PostProcessParams
{
    float4 Globals;
    float4 Values[7];
};
[[vk::push_constant]] PostProcessParams fx;

struct FullscreenVertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD;
};

static const int MAX_TAPS = 31;
static const float BACKGROUND_DEPTH = 0.99999;

[shader("vertex")]
FullscreenVertexOutput vsMain(uint vertexId : SV_VertexID)
{
    FullscreenVertexOutput output;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    output.position = float4(uv * 2.0 - 1.0, 0.0, 1.0);
    output.uv = uv;
    return output;
}

[shader("fragment")]
float4 psMain(FullscreenVertexOutput input) : SV_Target
{
    uint width;
    uint height;
    sceneColor.GetDimensions(width, height);
    float2 extent = float2(max(width, 1u), max(height, 1u));
    sceneMotion.GetDimensions(width, height);
    int2 motionExtent = int2(max(width, 1u), max(height, 1u));
    sceneDepth.GetDimensions(width, height);
    int2 depthExtent = int2(max(width, 1u), max(height, 1u));
    float2 uv = input.uv;
    float2 bufferUv = input.position.xy / extent;
    float2 uvOrientation = float2(ddx(uv.x) < 0.0 ? -1.0 : 1.0, ddy(uv.y) < 0.0 ? -1.0 : 1.0);

    float3 centerColor = sceneColor.SampleLevel(linearSampler, uv, 0).rgb;
    float strength = saturate(fx.Values[0].x);
    float maxLength = max(fx.Values[1].x, 0.0);
    float shutter = saturate(fx.Values[2].x);
    float depthThreshold = max(fx.Values[3].x, 0.001);
    float motionThreshold = max(fx.Values[4].x, 0.05);

    if (strength <= 0.0 || maxLength <= 0.0 || shutter <= 0.0)
        return float4(centerColor, 1.0);

    // Engine motion format:
    // xy = (current NDC - previous NDC) * 0.5 (UV-space displacement)
    // z  = previous-frame depth
    // w  = linear camera-to-surface distance
    int2 motionPixel = clamp(int2(bufferUv * float2(motionExtent)), int2(0, 0), motionExtent - 1);
    int2 depthPixel = clamp(int2(bufferUv * float2(depthExtent)), int2(0, 0), depthExtent - 1);
    float4 centerMotion = sceneMotion.Load(int3(motionPixel, 0));
    float centerDepth = sceneDepth.Load(int3(depthPixel, 0));

    if (!all(isfinite(centerMotion)) || !isfinite(centerDepth) || centerMotion.w <= 1e-4)
        return float4(centerColor, 1.0);

    float2 motionPixels = centerMotion.xy * extent * strength * shutter;
    float motionLength = length(motionPixels);

    if (!isfinite(motionLength) || motionLength < 0.5)
        return float4(centerColor, 1.0);

    if (motionLength > maxLength)
    {
        motionPixels *= maxLength / motionLength;
        motionLength = maxLength;
    }

    // Keep roughly two pixels between samples, with an odd count so the
    // current pixel is always represented by a central tap.
    int tapCount = clamp((int)ceil(motionLength * 0.5) + 1, 5, MAX_TAPS);
    if ((tapCount & 1) == 0)
        tapCount = min(tapCount + 1, MAX_TAPS);

    float2 trailUv = motionPixels / extent;
    bool centerIsBackground = centerDepth >= BACKGROUND_DEPTH;
    float centerLinearDepth = centerMotion.w;

    float3 accumulatedColor = float3(0.0, 0.0, 0.0);
    float accumulatedWeight = 0.0;

    [loop]
    for (int tap = 0; tap < MAX_TAPS; ++tap)
    {
        if (tap >= tapCount)
            break;

        // Symmetric shutter interval: half of the trail on either side
        // of the current pixel, rather than a one-sided trailing smear.
        float t = ((float)tap + 0.5) / (float)tapCount - 0.5;
        float2 sampleUv = uv - trailUv * t;

        if (any(sampleUv < 0.0) || any(sampleUv > 1.0))
            continue;

        float2 sampleBufferUv = bufferUv + (sampleUv - uv) * uvOrientation;
        int2 sampleMotionPixel = clamp(int2(sampleBufferUv * float2(motionExtent)), int2(0, 0), motionExtent - 1);
        int2 sampleDepthPixel = clamp(int2(sampleBufferUv * float2(depthExtent)), int2(0, 0), depthExtent - 1);
        float4 sampleMotion = sceneMotion.Load(int3(sampleMotionPixel, 0));
        float sampleDepth = sceneDepth.Load(int3(sampleDepthPixel, 0));

        if (!all(isfinite(sampleMotion)) || !isfinite(sampleDepth) || sampleMotion.w <= 1e-4)
            continue;

        // Use the real Z-buffer to prevent geometry/sky mixing. The engine
        // clears the depth buffer to 1.0 for pixels without opaque geometry.
        bool sampleIsBackground = sampleDepth >= BACKGROUND_DEPTH;
        if (sampleIsBackground != centerIsBackground)
            continue;

        // motion.w is linear camera distance, so this test rejects surfaces
        // at different depths without the non-linear Z-buffer precision issue.
        float linearDepthDelta = abs(sampleMotion.w - centerLinearDepth);
        float linearDepthTolerance = max(0.025, centerLinearDepth * depthThreshold);
        if (linearDepthDelta > linearDepthTolerance * 2.0)
            continue;
        float linearDepthWeight = 1.0 - smoothstep(linearDepthTolerance, linearDepthTolerance * 2.0, linearDepthDelta);

        // Reject unrelated motion at object boundaries even when the two
        // surfaces happen to have similar depth.
        float2 sampleMotionPixels = sampleMotion.xy * extent * strength * shutter;
        float sampleMotionLength = length(sampleMotionPixels);
        if (sampleMotionLength > maxLength)
            sampleMotionPixels *= maxLength / sampleMotionLength;
        float velocityDelta = length(sampleMotionPixels - motionPixels);
        float velocityTolerance = max(1.0, motionLength * motionThreshold);
        if (velocityDelta > velocityTolerance * 2.0)
            continue;
        float velocityWeight = 1.0 - smoothstep(velocityTolerance, velocityTolerance * 2.0, velocityDelta);

        // A mild center-weighted shutter profile reduces harsh endpoints
        // without introducing temporal noise or a visible dither pattern.
        float shutterWeight = 1.0 - 0.25 * abs(t) * 2.0;
        float weight = shutterWeight * linearDepthWeight * velocityWeight;
        if (weight <= 1e-4)
            continue;

        float3 sampleColor = sceneColor.SampleLevel(linearSampler, sampleUv, 0).rgb;
        accumulatedColor += sampleColor * weight;
        accumulatedWeight += weight;
    }

    float3 result = accumulatedWeight > 1e-4
        ? accumulatedColor / accumulatedWeight
        : centerColor;

    return float4(result, 1.0);
}
