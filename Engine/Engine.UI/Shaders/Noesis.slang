#ifndef NOESIS_VERTEX_FORMAT
    #error "NOESIS_VERTEX_FORMAT must be defined (0..15)"
#endif

struct NoesisPushConstants
{
    float projScaleX;
    float projOffsetX;
    float projScaleY;
    float projOffsetY;
    float2 textureSize;
    float4 uniform0;
    float4 uniform1;
};
[[vk::push_constant]] NoesisPushConstants push;

[[vk::binding(0, 0)]] Sampler2D patternTexture;
[[vk::binding(1, 0)]] Sampler2D rampsTexture;
[[vk::binding(2, 0)]] Sampler2D imageTexture;
[[vk::binding(3, 0)]] Sampler2D glyphsTexture;
[[vk::binding(4, 0)]] Sampler2D shadowTexture;

#if NOESIS_VERTEX_FORMAT == 0
struct VSInput
{
    float2 position : POSITION0;
};
#elif NOESIS_VERTEX_FORMAT == 1
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
};
#elif NOESIS_VERTEX_FORMAT == 2
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
};
#elif NOESIS_VERTEX_FORMAT == 3
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float4 rect : TEXCOORD1;
};
#elif NOESIS_VERTEX_FORMAT == 4
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float4 rect : TEXCOORD1;
    float4 tile : TEXCOORD2;
};
#elif NOESIS_VERTEX_FORMAT == 5
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
    float coverage : TEXCOORD1;
};
#elif NOESIS_VERTEX_FORMAT == 6
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float coverage : TEXCOORD1;
};
#elif NOESIS_VERTEX_FORMAT == 7
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float coverage : TEXCOORD1;
    float4 rect : TEXCOORD2;
};
#elif NOESIS_VERTEX_FORMAT == 8
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float coverage : TEXCOORD1;
    float4 rect : TEXCOORD2;
    float4 tile : TEXCOORD3;
};
#elif NOESIS_VERTEX_FORMAT == 9
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
};
#elif NOESIS_VERTEX_FORMAT == 10
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
};
#elif NOESIS_VERTEX_FORMAT == 11
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float4 rect : TEXCOORD2;
};
#elif NOESIS_VERTEX_FORMAT == 12
struct VSInput
{
    float2 position : POSITION0;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float4 rect : TEXCOORD2;
    float4 tile : TEXCOORD3;
};
#elif NOESIS_VERTEX_FORMAT == 13
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
    float2 uv0 : TEXCOORD1;
    float2 uv1 : TEXCOORD2;
};
#elif NOESIS_VERTEX_FORMAT == 14
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float4 rect : TEXCOORD2;
};
#elif NOESIS_VERTEX_FORMAT == 15
struct VSInput
{
    float2 position : POSITION0;
    float4 color : TEXCOORD0;
    float2 uv0 : TEXCOORD1;
    float4 rect : TEXCOORD2;
    float4 imagePos : TEXCOORD3;
};
#endif

struct VSOutput
{
    float4 position : SV_Position;
#if defined(HAS_COLOR)
    nointerpolation float4 color : TEXCOORD0;
#endif
#if defined(HAS_UV0)
    float2 uv0 : TEXCOORD1;
#endif
#if defined(HAS_UV1)
    float2 uv1 : TEXCOORD2;
#endif
#if defined(HAS_UV2)
    float2 uv2 : TEXCOORD3;
#endif
#if defined(HAS_UV3)
    float2 uv3 : TEXCOORD4;
#endif
#if defined(HAS_ST1)
    float4 st1 : TEXCOORD5;
#endif
#if defined(HAS_COVERAGE)
    float coverage : TEXCOORD6;
#endif
#if defined(HAS_RECT)
    nointerpolation float4 rect : TEXCOORD7;
#endif
#if defined(HAS_TILE)
    nointerpolation float4 tile : TEXCOORD8;
#endif
#if defined(HAS_IMAGE_POSITION)
    float4 imagePos : TEXCOORD9;
#endif
};

[shader("vertex")]
VSOutput vsMain(VSInput input)
{
    VSOutput output;
    output.position = float4(
        input.position.x * push.projScaleX + push.projOffsetX,
        input.position.y * push.projScaleY + push.projOffsetY,
        0.5,
        1.0);
#if defined(HAS_COLOR)
    output.color = input.color.bgra;
#endif
#if defined(HAS_UV2)
    output.uv0 = input.uv0 + float2(input.uv1.x, input.uv1.y);
    output.uv1 = input.uv0 + float2(input.uv1.x, -input.uv1.y);
    output.uv2 = input.uv0 + float2(-input.uv1.x, input.uv1.y);
    output.uv3 = input.uv0 + float2(-input.uv1.x, -input.uv1.y);
#else
#if defined(HAS_UV0)
    output.uv0 = input.uv0;
#endif
#if defined(HAS_UV1)
    output.uv1 = input.uv1;
#endif
#endif
#if defined(HAS_ST1)
    output.st1 = float4(input.uv1 * push.textureSize, 1.0 / (3.0 * push.textureSize));
#endif
#if defined(HAS_COVERAGE)
    output.coverage = input.coverage;
#endif
#if defined(HAS_RECT)
    output.rect = input.rect;
#endif
#if defined(HAS_TILE)
    output.tile = input.tile;
#endif
#if defined(HAS_IMAGE_POSITION)
    output.imagePos = input.imagePos;
#endif
    return output;
}

struct PSInput
{
    float4 position : SV_Position;
#if defined(HAS_COLOR)
    nointerpolation float4 color : TEXCOORD0;
#endif
#if defined(HAS_UV0)
    float2 uv0 : TEXCOORD1;
#endif
#if defined(HAS_UV1)
    float2 uv1 : TEXCOORD2;
#endif
#if defined(HAS_UV2)
    float2 uv2 : TEXCOORD3;
#endif
#if defined(HAS_UV3)
    float2 uv3 : TEXCOORD4;
#endif
#if defined(HAS_ST1)
    float4 st1 : TEXCOORD5;
#endif
#if defined(HAS_COVERAGE)
    float coverage : TEXCOORD6;
#endif
#if defined(HAS_RECT)
    nointerpolation float4 rect : TEXCOORD7;
#endif
#if defined(HAS_TILE)
    nointerpolation float4 tile : TEXCOORD8;
#endif
};

[shader("fragment")]
float4 psMain(PSInput input) : SV_Target
{
#if defined(EFFECT_SDF)
    #define SDF_SCALE 7.96875
    #define SDF_BIAS 0.50196078431
    #define SDF_AA_FACTOR 0.65
    #define SDF_BASE_MIN 0.125
    #define SDF_BASE_MAX 0.25
    #define SDF_BASE_DEV -0.65
#endif

#if defined(EFFECT_RGBA)
    return push.uniform0;
#elif defined(EFFECT_MASK)
    return float4(1.0, 1.0, 1.0, 1.0);
#elif defined(EFFECT_CLEAR)
    return float4(0.0, 0.0, 0.0, 0.0);
#else

#if defined(PAINT_SOLID)
    float4 paint = input.color;
    float paintOpacity = 1.0;
#elif defined(PAINT_LINEAR)
    float4 paint = rampsTexture.Sample(input.uv0);
    float paintOpacity = push.uniform0.x;
#elif defined(PAINT_RADIAL)
    float dd = push.uniform1.x * input.uv0.x - push.uniform1.y * input.uv0.y;
    float u = push.uniform0.x * input.uv0.x + push.uniform0.y * input.uv0.y
        + push.uniform0.z * sqrt(input.uv0.x * input.uv0.x + input.uv0.y * input.uv0.y - dd * dd);
    float4 paint = rampsTexture.Sample(float2(u, push.uniform1.z));
    float paintOpacity = push.uniform0.w;
#elif defined(PAINT_PATTERN)
#if defined(CLAMP_PATTERN)
    float inside = all(input.uv0 == clamp(input.uv0, input.rect.xy, input.rect.zw));
    float4 paint = float4(inside * patternTexture.Sample(input.uv0));
#elif defined(REPEAT_PATTERN)
    float2 uv = (input.uv0 - input.tile.xy) / input.tile.zw;
    uv = frac(uv);
    uv = uv * input.tile.zw + input.tile.xy;
    float inside = all(uv == clamp(uv, input.rect.xy, input.rect.zw));
    float4 paint = float4(inside * patternTexture.SampleGrad(uv, ddx(input.uv0), ddy(input.uv0)));
#elif defined(MIRRORU_PATTERN)
    float2 uv = (input.uv0 - input.tile.xy) / input.tile.zw;
    uv.x = abs(uv.x - 2.0 * floor((uv.x - 1.0) / 2.0) - 2.0);
    uv.y = frac(uv.y);
    uv = uv * input.tile.zw + input.tile.xy;
    float inside = all(uv == clamp(uv, input.rect.xy, input.rect.zw));
    float4 paint = float4(inside * patternTexture.SampleGrad(uv, ddx(input.uv0), ddy(input.uv0)));
#elif defined(MIRRORV_PATTERN)
    float2 uv = (input.uv0 - input.tile.xy) / input.tile.zw;
    uv.x = frac(uv.x);
    uv.y = abs(uv.y - 2.0 * floor((uv.y - 1.0) / 2.0) - 2.0);
    uv = uv * input.tile.zw + input.tile.xy;
    float inside = all(uv == clamp(uv, input.rect.xy, input.rect.zw));
    float4 paint = float4(inside * patternTexture.SampleGrad(uv, ddx(input.uv0), ddy(input.uv0)));
#elif defined(MIRROR_PATTERN)
    float2 uv = (input.uv0 - input.tile.xy) / input.tile.zw;
    uv = abs(uv - 2.0 * floor((uv - 1.0) / 2.0) - 2.0);
    uv = uv * input.tile.zw + input.tile.xy;
    float inside = all(uv == clamp(uv, input.rect.xy, input.rect.zw));
    float4 paint = float4(inside * patternTexture.SampleGrad(uv, ddx(input.uv0), ddy(input.uv0)));
#else
    float4 paint = patternTexture.Sample(input.uv0);
#endif
    float paintOpacity = push.uniform0.x;
#endif

#if defined(EFFECT_PATH)
    return paintOpacity * paint;
#elif defined(EFFECT_PATH_AA)
    return (paintOpacity * input.coverage) * paint;
#elif defined(EFFECT_OPACITY)
    return imageTexture.Sample(input.uv1) * (paintOpacity * paint.a);
#elif defined(EFFECT_SHADOW)
    float2 uv = clamp(input.uv1 - push.uniform1.xy, input.rect.xy, input.rect.zw);
    float alpha = lerp(imageTexture.Sample(uv).a, shadowTexture.Sample(uv).a, push.uniform1.z);
    float4 img = imageTexture.Sample(clamp(input.uv1, input.rect.xy, input.rect.zw));
    return (img + (1.0 - img.a) * (push.uniform0 * alpha)) * (paintOpacity * paint.a);
#elif defined(EFFECT_BLUR)
    return float4(lerp(imageTexture.Sample(input.uv1), shadowTexture.Sample(input.uv1), push.uniform0.x)) * (paintOpacity * paint.a);
#elif defined(EFFECT_SDF)
    float4 color = glyphsTexture.Sample(input.uv1);
    float distance = SDF_SCALE * (color.r - SDF_BIAS);
    float2 grad = ddx(input.st1.xy);
    float gradLen = length(grad);
    float scale = 1.0 / gradLen;
    float base = SDF_BASE_DEV * (1.0 - (clamp(scale, SDF_BASE_MIN, SDF_BASE_MAX) - SDF_BASE_MIN) / (SDF_BASE_MAX - SDF_BASE_MIN));
    float range = SDF_AA_FACTOR * gradLen;
    float alpha = smoothstep(base - range, base + range, distance);
    return (alpha * paintOpacity) * paint;
#elif defined(EFFECT_DOWNSAMPLE)
    return
    (
        patternTexture.Sample(input.uv0) +
        patternTexture.Sample(input.uv1) +
        patternTexture.Sample(input.uv2) +
        patternTexture.Sample(input.uv3)
    ) * 0.25;
#elif defined(EFFECT_UPSAMPLE)
    return lerp(imageTexture.Sample(input.uv1), patternTexture.Sample(input.uv0), input.color.a);
#elif defined(EFFECT_CUSTOM)
    return paintOpacity * paint;
#else
    #error "Noesis effect not defined"
#endif
#endif
}
