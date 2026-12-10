[[vk::binding(0, 0)]] Sampler2D panelColor;

struct PanelConstants
{
    float4x4 transform;
    float2 size;
    float2 padding;
};
[[vk::push_constant]] PanelConstants panel;

struct PanelVertex
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD;
};

[shader("vertex")]
PanelVertex vsMain(uint vertexId : SV_VertexID)
{
    PanelVertex result;
    float2 uv = float2(vertexId & 1u, vertexId >> 1u);
    result.position = mul(panel.transform, float4((uv - 0.5) * float2(1.0, -1.0) * panel.size, 0.0, 1.0));
    result.uv = uv;
    return result;
}

[shader("fragment")]
float4 psMain(PanelVertex input) : SV_Target
{
    float4 color = panelColor.Sample(input.uv);
    float3 rgb = saturate(color.rgb / max(color.a, 1e-5));
    float3 low = rgb / 12.92;
    float3 high = pow((rgb + 0.055) / 1.055, 2.4);
    color.rgb = lerp(low, high, step(0.04045, rgb)) * color.a;
    return color;
}
