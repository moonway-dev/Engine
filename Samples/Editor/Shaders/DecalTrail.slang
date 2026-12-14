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
float4 psMain(Output input) : SV_Target { float d = depthTexture.Load(int3(int2(input.position.xy), 0)); if (input.position.z > d + 0.00001) discard; float edge = smoothstep(0.0, 0.12, input.uv.x) * smoothstep(0.0, 0.12, 1.0-input.uv.x); float4 albedo = albedoTexture.Sample(materialSampler, float2(input.uv.x, 0.5)); float2 uv = float2(input.uv.x, 0.5); float3 mapped = normalTexture.Sample(materialSampler, uv).xyz * 2.0 - 1.0; mapped.xy *= material.surface.x; float3 tangent = normalize(ddx(input.world)); float3 normal = normalize(cross(ddx(input.world), ddy(input.world))); if (normal.y < 0.0) normal = -normal; tangent = normalize(tangent - normal * dot(tangent, normal)); float3 bitangent = normalize(cross(normal, tangent)); float3 n = normalize(tangent * mapped.x + bitangent * mapped.y + normal * mapped.z); float roughness = saturate(material.surface.y * roughnessTexture.Sample(materialSampler, uv).r); float metallic = saturate(material.surface.z * metallicTexture.Sample(materialSampler, uv).r); float3 view = normalize(frame.camera.xyz - input.world); float3 baseColor = input.color.rgb * material.color.rgb * albedo.rgb; float alpha = input.color.a * material.color.a * albedo.a * edge; if (alpha <= 0.001) discard; return float4(shadeDecal(input.world, normal, n, view, baseColor, metallic, clamp(roughness, 0.045, 1.0), input.position.xy), alpha); }
