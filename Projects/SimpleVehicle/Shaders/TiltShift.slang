// Tilt-shift miniature look with an adjustable horizontal sharp-focus band.
//#param float Strength = 0.7 [0,1] "Blur strength outside the focus band"
//#param float FocusCenter = 0.5 [0,1] "Vertical center of the sharp band"
//#param float FocusWidth = 0.18 [0.02,0.8] "Half-width of the sharp band"
//#param float BlurRadius = 0.012 [0,0.04] "Blur radius in UV units"

[[vk::binding(0, 0)]] Texture2D<float4> sceneColor;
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
    float distanceFromFocus = abs(input.uv.y - fx.Values[1].x);
    float focusWidth = max(fx.Values[2].x, 0.001);
    float blurMask = smoothstep(focusWidth, focusWidth + 0.2, distanceFromFocus) * saturate(fx.Values[0].x);
    float radius = max(fx.Values[3].x, 0.0) * blurMask;

    float3 original = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    if (radius <= 1e-6)
        return float4(original, 1.0);

    float2 offsetX = float2(radius, 0.0);
    float2 offsetY = float2(0.0, radius);

    float3 blurred = original * 4.0;
    blurred += sceneColor.SampleLevel(linearSampler, input.uv + offsetX, 0).rgb;
    blurred += sceneColor.SampleLevel(linearSampler, input.uv - offsetX, 0).rgb;
    blurred += sceneColor.SampleLevel(linearSampler, input.uv + offsetY, 0).rgb;
    blurred += sceneColor.SampleLevel(linearSampler, input.uv - offsetY, 0).rgb;
    blurred /= 8.0;

    return float4(lerp(original, blurred, saturate(blurMask)), 1.0);
}
