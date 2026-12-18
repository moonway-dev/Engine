struct ParticleInstance
{
    float4 positionSize;
    float4 sizeRotation;
    float4 color;
    float4 uvRect;
    float4 velocity;
    float4 rotationEuler;
    float4 custom0;
    float4 custom1;
    float4 previousPosition;
};

struct ParticleSimulationData
{
    float4x4 model;
    float4 originTime;
    float4 accelerationLifetime;
    float4 sizeGravityRateDelta;
    float4 color;
    float4 sizeColorRanges;
    float4 rotationDuration;
    uint4 range;
    uint4 seed;
};

[[vk::binding(0, 0)]] ConstantBuffer<ParticleSimulationData> simulation;
[[vk::binding(1, 0)]] RWStructuredBuffer<ParticleInstance> instances;
[[vk::binding(2, 0)]] StructuredBuffer<float4> curves;

float4 sampleCurve(uint channel, float time, float random)
{
    float coordinate = saturate(time) * 64.0;
    uint index = min(uint(coordinate), 63u);
    uint address = simulation.range.w + (channel * 65u + index) * 2u;
    float4 left = lerp(curves[address], curves[address + 1u], random);
    float4 right = lerp(curves[address + 2u], curves[address + 3u], random);
    return lerp(left, right, coordinate - float(index));
}

float speedTime(float speed, float2 range)
{
    return saturate((speed - range.x) / max(range.y - range.x, 1e-5));
}

[numthreads(64, 1, 1)]
[shader("compute")]
void csMain(uint3 thread : SV_DispatchThreadID)
{
    if (thread.x >= simulation.range.y)
        return;
    uint id = simulation.range.z + thread.x;
    uint hash = id ^ simulation.seed.x;
    hash ^= hash >> 16u;
    hash *= 0x7feb352du;
    hash ^= hash >> 15u;
    hash *= 0x846ca68bu;
    hash ^= hash >> 16u;
    float random = float(hash & 0x00ffffffu) / 16777215.0;
    float birth = float(id) / max(simulation.sizeGravityRateDelta.z, 1e-5);
    float age = max(0.0, simulation.originTime.w - birth);
    float normalized = saturate(age / max(simulation.accelerationLifetime.w, 0.001));
    float previousAge = max(0.0, age - simulation.sizeGravityRateDelta.w);
    float emissionTime = birth / simulation.rotationDuration.z;
    emissionTime = simulation.rotationDuration.w > 0.5 ? frac(emissionTime) : saturate(emissionTime);
    float4 start = sampleCurve(0u, emissionTime, random);
    float3 initialVelocity = float3(0.0, start.w, 0.0);
    float3 acceleration = simulation.accelerationLifetime.xyz;
    float3 velocity = initialVelocity + acceleration * age;
    float3 worldVelocity = mul(simulation.model, float4(velocity, 0.0)).xyz;
    float speed = length(worldVelocity);
    float3 size = start.xyz * sampleCurve(3u, normalized, random).xyz
        * sampleCurve(5u, speedTime(speed, simulation.sizeColorRanges.xy), random).xyz;
    float3 rotation = sampleCurve(1u, emissionTime, random).xyz + sampleCurve(7u, normalized, random).xyz;
    for (uint step = 0u; step < 16u; step++)
    {
        float sampleAge = age * (float(step) + 0.5) / 16.0;
        float sampleSpeed = length(mul(simulation.model, float4(initialVelocity + acceleration * sampleAge, 0.0)).xyz);
        rotation += sampleCurve(8u, speedTime(sampleSpeed, simulation.rotationDuration.xy), random).xyz * (0.01745329252 * age / 16.0);
    }
    ParticleInstance particle = (ParticleInstance)0;
    particle.positionSize = float4(mul(simulation.model, float4(initialVelocity * age + acceleration * (0.5 * age * age), 1.0)).xyz, rotation.z);
    particle.sizeRotation = float4(size, 0.0);
    particle.rotationEuler = float4(rotation, 0.0);
    float4 sheet = sampleCurve(11u, normalized, random);
    uint flags = uint(round(sheet.w));
    uint columns = max(1u, uint(sheet.y)), rows = max(1u, uint(sheet.z));
    uint frames = (flags & 1u) != 0u ? columns : columns * rows;
    uint frame = min(uint(max(0.0, floor(sheet.x * float(frames)))), frames - 1u);
    float2 tile = float2(frame % columns, frame / columns) / float2(columns, rows);
    float2 tileSize = 1.0 / float2(columns, rows);
    if ((flags & 2u) != 0u) tile.x = 1.0 - tile.x - tileSize.x;
    if ((flags & 4u) != 0u) tile.y = 1.0 - tile.y - tileSize.y;
    particle.uvRect = float4(tile, tileSize);
    particle.color = simulation.color * sampleCurve(2u, emissionTime, random)
        * sampleCurve(4u, normalized, random) * sampleCurve(6u, speedTime(speed, simulation.sizeColorRanges.zw), random);
    particle.velocity = float4(worldVelocity, normalized);
    particle.custom0 = sampleCurve(9u, normalized, random);
    particle.custom1 = sampleCurve(10u, normalized, random);
    particle.previousPosition = float4(mul(simulation.model, float4(initialVelocity * previousAge + acceleration * (0.5 * previousAge * previousAge), 1.0)).xyz, 0.0);
    instances[simulation.range.x + thread.x] = particle;
}
