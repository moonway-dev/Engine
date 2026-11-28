[[vk::binding(0, 0)]] Sampler2D logo;

struct SplashVertex
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD;
};

[shader("vertex")]
SplashVertex vsMain(uint vertexId : SV_VertexID)
{
    SplashVertex output;
    output.uv = float2((vertexId << 1) & 2, vertexId & 2);
    output.position = float4(output.uv * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 psMain(SplashVertex input) : SV_Target
{
    return logo.Sample(input.uv);
}
