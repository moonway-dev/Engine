#include "DecalLighting.slang"
struct Frame { float4x4 vp; float4x4 previous; float4x4 inverse; float4 camera; float4 right; float4 up; float4 forward; float4 extent; };
[[vk::binding(0,0)]] ConstantBuffer<Frame> frame;
[[vk::binding(1,0)]] Texture2D<float> depthTexture;
[[vk::binding(2,0)]] Texture2D albedoTexture;
[[vk::binding(3,0)]] SamplerState materialSampler;
[[vk::binding(4,0)]] Texture2D normalTexture;
[[vk::binding(5,0)]] Texture2D roughnessTexture;
[[vk::binding(6,0)]] Texture2D metallicTexture;
struct MaterialPush { float4 color; float4 surface; float4 sun; };
[[vk::push_constant]] MaterialPush material;
struct Input { float3 position : POSITION; float4 color : COLOR0; float2 uv : TEXCOORD0; };
struct Output { float4 position : SV_Position; float4 color : COLOR0; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; };
[shader("vertex")]
Output vsMain(Input input) { Output o; o.position = mul(frame.vp, float4(input.position, 1)); o.color = input.color; o.uv = input.uv; o.world = input.position; return o; }
[shader("fragment")]
float4 psMain(Output input) : SV_Target
{
    float depth = depthTexture.Load(int3(int2(input.position.xy), 0));
    if (depth >= 1.0) discard;
    float2 screenUv = input.position.xy / frame.extent.xy;
    float4 reconstructed = mul(frame.inverse, float4(screenUv * 2.0 - 1.0, depth, 1.0));
    float3 world = reconstructed.xyz / reconstructed.w;
    float3 dx = ddx(input.world);
    float3 dy = ddy(input.world);
    float3 planeNormal = normalize(cross(dx, dy));
    float3 offset = world - input.world;
    float xx = dot(dx, dx), xy = dot(dx, dy), yy = dot(dy, dy);
    float determinant = max(xx * yy - xy * xy, 1e-20);
    float2 projected = float2(dot(offset, dx) * yy - dot(offset, dy) * xy,
        dot(offset, dy) * xx - dot(offset, dx) * xy) / determinant;
    float2 dxUv = ddx(input.uv), dyUv = ddy(input.uv);
    float2 uv = input.uv + dxUv * projected.x + dyUv * projected.y;
    float3 normal = normalize(cross(ddx(world), ddy(world)));
    float3 view = normalize(frame.camera.xyz - world);
    if (dot(normal, view) < 0.0) normal = -normal;
    if (abs(dot(offset, planeNormal)) > 0.05 || abs(dot(normal, planeNormal)) < 0.35
        || uv.x < 0.0 || uv.x > 1.0) discard;
    float edge = smoothstep(0.0, 0.12, uv.x) * smoothstep(0.0, 0.12, 1.0 - uv.x);
    float2 materialUv = float2(uv.x, 0.5);
    float4 albedo = albedoTexture.Sample(materialSampler, materialUv);
    float3 mapped = normalTexture.Sample(materialSampler, materialUv).xyz * 2.0 - 1.0;
    if (material.sun.w > 0.5)
        mapped.z = sqrt(saturate(1.0 - dot(mapped.xy, mapped.xy)));
    mapped.xy *= material.surface.x;
    float3 tangent = dx * dyUv.y - dy * dxUv.y;
    if (dxUv.x * dyUv.y - dxUv.y * dyUv.x < 0.0) tangent = -tangent;
    tangent = normalize(tangent - normal * dot(tangent, normal));
    float3 bitangent = normalize(cross(normal, tangent));
    float3 n = normalize(tangent * mapped.x + bitangent * mapped.y + normal * mapped.z);
    float roughness = saturate(material.surface.y * roughnessTexture.Sample(materialSampler, materialUv).r);
    float metallic = saturate(material.surface.z * metallicTexture.Sample(materialSampler, materialUv).r);
    float3 baseColor = input.color.rgb * material.color.rgb * albedo.rgb;
    float alpha = input.color.a * material.color.a * albedo.a * edge;
    if (alpha <= 0.001) discard;
    return float4(shadeDecal(world, normal, n, view, baseColor, metallic,
        clamp(roughness, 0.045, 1.0), input.position.xy), alpha);
}
