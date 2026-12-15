#if HANDLE_DEPTH_TEST
[[vk::binding(0, 0)]] Texture2D<float> sceneDepth;
#endif

struct HandleConstants
{
    float4x4 viewProjection;
#if HANDLE_DEPTH_TEST
    float2 depthScale;
    float2 jitter;
#endif
};
[[vk::push_constant]] HandleConstants constants;

struct HandleVertexInput
{
    float3 position : POSITION;
    float4 color : COLOR0;
};

struct HandleVertexOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
};

[shader("vertex")]
HandleVertexOutput vsMain(HandleVertexInput input)
{
    HandleVertexOutput output;
    output.position = mul(constants.viewProjection, float4(input.position, 1.0));
    output.color = input.color;
    return output;
}

[shader("fragment")]
float4 psMain(HandleVertexOutput input) : SV_Target
{
#if HANDLE_DEPTH_TEST
    uint width, height;
    sceneDepth.GetDimensions(width, height);
    float2 depthPosition = input.position.xy * constants.depthScale - constants.jitter;
    int2 pixel = clamp(int2(depthPosition), int2(0, 0), int2(width, height) - 1);
    if (input.position.z > sceneDepth.Load(int3(pixel, 0)) + 1e-6)
        discard;
#endif
    return input.color;
}
