[[vk::binding(0, 0)]] Texture2D spriteColor;
[[vk::binding(1, 0)]] SamplerState spriteSampler;

struct SpriteConstants
{
    float4x4 transform;
    float4 tint;
    float4 uvTransform;
};
[[vk::push_constant]] SpriteConstants sprite;

struct SpriteVertex
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 tint : COLOR0;
};

[shader("vertex")]
SpriteVertex vsMain(uint vertexId : SV_VertexID)
{
    SpriteVertex result;
    float2 uv = float2(vertexId & 1u, vertexId >> 1u);
    result.position = mul(sprite.transform, float4((uv - 0.5) * float2(1.0, -1.0), 0.0, 1.0));
    result.uv = uv * sprite.uvTransform.xy + sprite.uvTransform.zw;
    result.tint = sprite.tint;
    return result;
}

[shader("fragment")]
float4 psMain(SpriteVertex input) : SV_Target
{
    return spriteColor.Sample(spriteSampler, input.uv) * input.tint;
}
