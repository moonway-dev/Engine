float3x3 eulerMatrix(float3 angles)
{
    float cx = cos(angles.x);
    float sx = sin(angles.x);
    float cy = cos(angles.y);
    float sy = sin(angles.y);
    float cz = cos(angles.z);
    float sz = sin(angles.z);
    float3x3 rx = float3x3(1.0, 0.0, 0.0, 0.0, cx, -sx, 0.0, sx, cx);
    float3x3 ry = float3x3(cy, 0.0, sy, 0.0, 1.0, 0.0, -sy, 0.0, cy);
    float3x3 rz = float3x3(cz, -sz, 0.0, sz, cz, 0.0, 0.0, 0.0, 1.0);
    return mul(rz, mul(ry, rx));
}
