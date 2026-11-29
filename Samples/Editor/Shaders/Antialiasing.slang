[[vk::binding(0, 0)]] Texture2D inputColor;
[[vk::binding(1, 0)]] SamplerState linearSampler;
[[vk::binding(2, 0)]] SamplerState pointSampler;
[[vk::binding(3, 0)]] Texture2D auxiliary;
[[vk::binding(4, 0)]] Texture2D areaTexture;
[[vk::binding(5, 0)]] Texture2D searchTexture;
[[vk::binding(6, 0)]] Texture2D<float4> sceneMotion;
[[vk::binding(7, 0)]] Texture2D<float> sceneDepth;

struct AntialiasingConstants
{
    float4 viewportMetrics;
    float4 temporal;
};
[[vk::push_constant]] AntialiasingConstants aa;
#define metrics aa.viewportMetrics

#define SMAA_RT_METRICS metrics
#ifndef SMAA_QUALITY
#define SMAA_QUALITY 2
#endif
#if SMAA_QUALITY == 0
#define SMAA_PRESET_LOW
#elif SMAA_QUALITY == 1
#define SMAA_PRESET_MEDIUM
#elif SMAA_QUALITY == 3
#define SMAA_PRESET_ULTRA
#else
#define SMAA_PRESET_HIGH
#endif
#define SMAA_CUSTOM_SL
#define SMAATexture2D(tex) Texture2D tex
#define SMAATexturePass2D(tex) tex
#define SMAASampleLevelZero(tex, uv) tex.SampleLevel(linearSampler, uv, 0)
#define SMAASampleLevelZeroPoint(tex, uv) tex.SampleLevel(pointSampler, uv, 0)
#define SMAASampleLevelZeroOffset(tex, uv, offset) tex.SampleLevel(linearSampler, uv, 0, offset)
#define SMAASample(tex, uv) tex.SampleLevel(linearSampler, uv, 0)
#define SMAASamplePoint(tex, uv) float4(sqrt(saturate(tex.SampleLevel(pointSampler, uv, 0).rgb)), 1.0)
#define SMAASampleOffset(tex, uv, offset) tex.SampleLevel(linearSampler, uv, 0, offset)
#define SMAA_FLATTEN [flatten]
#define SMAA_BRANCH [branch]
#include "SmaaReference.slang"

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD;
};

[shader("vertex")]
VertexOutput vsMain(uint vertexId : SV_VertexID)
{
    VertexOutput result;
    result.uv = float2((vertexId << 1) & 2, vertexId & 2);
    result.position = float4(result.uv * 2.0 - 1.0, 0.0, 1.0);
    return result;
}

float luma(float3 color)
{
    return dot(sqrt(saturate(color)), float3(0.299, 0.587, 0.114));
}

float3 sampleColor(float2 uv)
{
    return inputColor.SampleLevel(linearSampler, uv, 0).rgb;
}

[shader("fragment")]
float4 fxaaMain(VertexOutput input) : SV_Target
{
    float2 p = metrics.xy;
    float2 uv = input.uv;
    float3 center = sampleColor(uv);
    float m = luma(center);
    float n = luma(sampleColor(uv + float2(0.0, -p.y)));
    float s = luma(sampleColor(uv + float2(0.0, p.y)));
    float w = luma(sampleColor(uv + float2(-p.x, 0.0)));
    float e = luma(sampleColor(uv + float2(p.x, 0.0)));
    float low = min(m, min(min(n, s), min(w, e)));
    float high = max(m, max(max(n, s), max(w, e)));
    float contrast = high - low;
    if (contrast < max(0.0312, high * 0.125))
        return float4(center, 1.0);

    float nw = luma(sampleColor(uv + p * float2(-1.0, -1.0)));
    float ne = luma(sampleColor(uv + p * float2(1.0, -1.0)));
    float sw = luma(sampleColor(uv + p * float2(-1.0, 1.0)));
    float se = luma(sampleColor(uv + p * float2(1.0, 1.0)));
    float horizontal = abs(nw + sw - 2.0 * w) + 2.0 * abs(n + s - 2.0 * m) + abs(ne + se - 2.0 * e);
    float vertical = abs(nw + ne - 2.0 * n) + 2.0 * abs(w + e - 2.0 * m) + abs(sw + se - 2.0 * s);
    bool alongX = horizontal >= vertical;
    float a = alongX ? n : w;
    float b = alongX ? s : e;
    float2 normal = alongX ? float2(0.0, p.y) : float2(p.x, 0.0);
    float2 tangent = alongX ? float2(p.x, 0.0) : float2(0.0, p.y);
    bool towardA = abs(m - a) >= abs(m - b);
    if (towardA)
        normal = -normal;
    float neighbor = towardA ? a : b;
    float middle = (m + neighbor) * 0.5;
    float limit = abs(m - neighbor) * 0.25;
    float2 origin = uv + normal * 0.5;
    float left = 12.0;
    float right = 12.0;
    float leftLuma = 0.0;
    float rightLuma = 0.0;
    static const float steps[6] = { 1.0, 2.0, 3.5, 5.5, 8.5, 12.0 };
    for (uint i = 0; i < 6; i++)
    {
        if (left == 12.0)
        {
            leftLuma = luma(sampleColor(origin - tangent * steps[i])) - middle;
            if (abs(leftLuma) >= limit)
                left = steps[i];
        }
        if (right == 12.0)
        {
            rightLuma = luma(sampleColor(origin + tangent * steps[i])) - middle;
            if (abs(rightLuma) >= limit)
                right = steps[i];
        }
        if (left < 12.0 && right < 12.0)
            break;
    }
    float edgeLuma = left < right ? leftLuma : rightLuma;
    float edgeOffset = (edgeLuma < 0.0) != (m < middle) ? 0.5 - min(left, right) / (left + right) : 0.0;
    float average = (2.0 * (n + s + w + e) + nw + ne + sw + se) / 12.0;
    float subpixel = smoothstep(0.0, 1.0, saturate(abs(average - m) / contrast));
    return float4(sampleColor(uv + normal * max(edgeOffset, subpixel * subpixel * 0.75)), 1.0);
}

[shader("fragment")]
float4 edgesMain(VertexOutput input) : SV_Target
{
    float4 offsets[3];
    SMAAEdgeDetectionVS(input.uv, offsets);
    return float4(SMAALumaEdgeDetectionPS(input.uv, offsets, inputColor), 0.0, 0.0);
}

[shader("fragment")]
float4 weightsMain(VertexOutput input) : SV_Target
{
    float2 pixel;
    float4 offsets[3];
    SMAABlendingWeightCalculationVS(input.uv, pixel, offsets);
    float phase = aa.temporal.x;
    return SMAABlendingWeightCalculationPS(input.uv, pixel, offsets, inputColor, areaTexture, searchTexture, float4(phase, phase, phase, 0.0));
}

[shader("fragment")]
float4 blendMain(VertexOutput input) : SV_Target
{
    float4 offset;
    SMAANeighborhoodBlendingVS(input.uv, offset);
    return SMAANeighborhoodBlendingPS(input.uv, offset, inputColor, auxiliary);
}

struct TemporalOutput
{
    float4 color : SV_Target0;
    float4 history : SV_Target1;
};

[shader("fragment")]
TemporalOutput smaaResolveMain(VertexOutput input)
{
    int2 pixel = int2(input.position.xy);
    int2 extent = int2(metrics.zw);
    float3 current = inputColor.Load(int3(pixel, 0)).rgb;
    float depth = aa.temporal.y != 0.0 ? sceneDepth.Load(int3(pixel, 0)) : 1.0;
    TemporalOutput output;
    output.color = float4(current, 1.0);
    output.history = float4(current, depth);
    if (aa.temporal.x == 0.0 || depth >= 1.0)
        return output;

    float4 motion = sceneMotion.Load(int3(pixel, 0));
    if (motion.w <= 0.0 || motion.z < 0.0 || motion.z > 1.0)
        return output;
    float2 previous = float2(pixel) - (motion.xy - aa.temporal.zw) * metrics.zw;
    if (any(previous < -0.5) || any(previous >= metrics.zw - 0.5))
        return output;
    int2 origin = int2(floor(previous));
    float2 f = frac(previous);
    float tolerance = max(0.00025, 0.02 * (1.0 - motion.z));
    float weightSum = 0.0;
    float3 history = float3(0.0);
    for (int y = 0; y < 2; ++y)
    for (int x = 0; x < 2; ++x)
    {
        int2 tap = origin + int2(x, y);
        if (any(tap < 0) || any(tap >= extent))
            continue;
        float4 old = auxiliary.Load(int3(tap, 0));
        if (old.a >= 1.0 || abs(old.a - motion.z) > tolerance)
            continue;
        float weight = (x == 0 ? 1.0 - f.x : f.x) * (y == 0 ? 1.0 - f.y : f.y);
        history += old.rgb * weight;
        weightSum += weight;
    }
    if (weightSum > 1e-4)
    {
        float3 low = current;
        float3 high = current;
        static const int2 offsets[4] = { int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
        for (int i = 0; i < 4; ++i)
        {
            float3 color = inputColor.Load(int3(clamp(pixel + offsets[i], 0, extent - 1), 0)).rgb;
            low = min(low, color);
            high = max(high, color);
        }
        output.color.rgb = lerp(current, clamp(history / weightSum, low, high), 0.5 * weightSum);
    }
    return output;
}
