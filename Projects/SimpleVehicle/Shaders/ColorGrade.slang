// Exposure, contrast, saturation and warm/cool color balance.
//#param float Exposure = 0.0 [-4,4] "Exposure in stops"
//#param float Contrast = 1.0 [0,2] "Contrast around middle gray"
//#param float Saturation = 1.0 [0,2] "Color saturation"
//#param float Temperature = 0.0 [-1,1] "Warm or cool balance"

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
    float3 color = sceneColor.SampleLevel(linearSampler, input.uv, 0).rgb;
    color *= exp2(fx.Values[0].x);
    color = (color - float3(0.5, 0.5, 0.5)) * fx.Values[1].x + float3(0.5, 0.5, 0.5);

    float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
    color = lerp(float3(luma, luma, luma), color, fx.Values[2].x);

    float temperature = fx.Values[3].x;
    float3 temperatureScale = float3(1.0 + 0.12 * temperature, 1.0, 1.0 - 0.12 * temperature);
    color *= temperatureScale;

    return float4(max(color, float3(0.0, 0.0, 0.0)), 1.0);
}
