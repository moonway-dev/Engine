float giLuminance(float3 color)
{
    return dot(color, float3(0.2126, 0.7152, 0.0722));
}

float giDepthGradient(float negative, float center, float positive)
{
    float left = negative > 0.0 ? center - negative : 1e20;
    float right = positive > 0.0 ? positive - center : 1e20;
    bool hasLeft = abs(left) < 1e19;
    bool hasRight = abs(right) < 1e19;
    if (!hasLeft && !hasRight)
        return 0.0;
    if (!hasLeft)
        return right;
    if (!hasRight)
        return left;
    float magnitude = max(abs(left), abs(right));
    if (left * right <= 0.0 || min(abs(left), abs(right)) < magnitude * 0.5)
        return 0.0;
    return abs(left) < abs(right) ? left : right;
}

float2 giSurfaceGradient(Texture2D<float> depth, int2 pixel, int2 extent, float center)
{
    int2 left = max(pixel - int2(1, 0), int2(0));
    int2 right = min(pixel + int2(1, 0), extent - 1);
    int2 top = max(pixel - int2(0, 1), int2(0));
    int2 bottom = min(pixel + int2(0, 1), extent - 1);
    return float2(
        giDepthGradient(left.x != pixel.x ? 1.0 - depth.Load(int3(left, 0)) : 0.0, center,
            right.x != pixel.x ? 1.0 - depth.Load(int3(right, 0)) : 0.0),
        giDepthGradient(top.y != pixel.y ? 1.0 - depth.Load(int3(top, 0)) : 0.0, center,
            bottom.y != pixel.y ? 1.0 - depth.Load(int3(bottom, 0)) : 0.0));
}

float giPlaneWeight(float center, float sampleDepth, float2 gradient, float2 offset)
{
    if (sampleDepth <= 0.0)
        return 0.0;
    float slope = dot(gradient, offset);
    float predicted = max(center + slope, center * 0.1);
    float tolerance = 0.012 * max(center, predicted) + 0.12 * abs(slope) + 1e-7;
    float difference = abs(sampleDepth - predicted) / tolerance;
    return difference < 3.0 ? exp(-difference * difference) : 0.0;
}
