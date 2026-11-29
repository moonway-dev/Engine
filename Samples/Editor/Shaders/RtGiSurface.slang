float2 giOctSign(float2 value)
{
    return select(value >= 0.0, float2(1.0), float2(-1.0));
}

float giPackFaceNormal(float3 normal)
{
    normal /= abs(normal.x) + abs(normal.y) + abs(normal.z);
    float2 oct = normal.z >= 0.0 ? normal.xy : (1.0 - abs(normal.yx)) * giOctSign(normal.xy);
    uint2 packed = uint2(round(saturate(oct * 0.5 + 0.5) * 2047.0));
    return float(packed.x | (packed.y << 11u));
}

float3 giUnpackFaceNormal(float packed)
{
    uint bits = uint(packed);
    float2 oct = float2(bits & 2047u, bits >> 11u) * (2.0 / 2047.0) - 1.0;
    float3 normal = float3(oct, 1.0 - abs(oct.x) - abs(oct.y));
    normal.xy -= max(-normal.z, 0.0) * giOctSign(normal.xy);
    return normalize(normal);
}
