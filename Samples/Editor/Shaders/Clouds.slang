struct CloudsPushConstants
{
    float4x4 inverseViewProjection;
    float3 cameraPosition;
    float cloudBottom;
    float3 sunDirection;
    float cloudTop;
    float2 extent;
    float coverage;
    float density;
    float2 windOffset;
    float environmentIntensity;
    float padding;
};
[[vk::push_constant]] CloudsPushConstants clouds;

[[vk::binding(0, 0)]] Texture3D<float> profileTexture;
[[vk::binding(1, 0)]] Texture3D<float> detailTexture;
[[vk::binding(2, 0)]] SamplerState profileSampler;
[[vk::binding(3, 0)]] SamplerState detailSampler;
[[vk::binding(4, 0)]] Texture2D<float> sceneDepth;
[[vk::binding(5, 0)]] Texture2D<float4> cloudBuffer;
[[vk::binding(6, 0)]] StructuredBuffer<uint> cloudMasks;

static const float PlanetRadius = 6360.0;
static const float FarDistance = 76.0;
static const float SkyDepth = 0.9999999;
static const float CellSize = 6.5;
static const float ProfileTileSize = 64.0;

struct CloudsVertexOutput
{
    float4 position : SV_Position;
};

[shader("vertex")]
CloudsVertexOutput vsMain(uint vertexId : SV_VertexID)
{
    CloudsVertexOutput output;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    output.position = float4(uv * 2.0 - 1.0, 1.0, 1.0);
    return output;
}

uint mixBits(uint n)
{
    n = (n ^ (n >> 16)) * 0x7feb352du;
    n = (n ^ (n >> 15)) * 0x846ca68bu;
    return n ^ (n >> 16);
}

float randomUnit(uint n)
{
    return float(n >> 8) * (1.0 / 16777216.0);
}

float altitudeAt(float3 p)
{
    float radialOffset = dot(p, p) + 2.0 * PlanetRadius * p.y;
    return radialOffset / (sqrt(PlanetRadius * PlanetRadius + radialOffset) + PlanetRadius);
}

float2 intersectAltitude(float3 origin, float3 direction, float height)
{
    float b = dot(origin, direction) + PlanetRadius * direction.y;
    float c = dot(origin, origin) + 2.0 * PlanetRadius * (origin.y - height) - height * height;
    float d = b * b - c;
    if (d < 0.0)
        return float2(1e8, -1e8);
    float root = sqrt(d);
    float q = -b - (b >= 0.0 ? root : -root);
    float other = abs(q) > 1e-6 ? c / q : 0.0;
    return float2(min(q, other), max(q, other));
}

float3 reconstructPosition(int2 pixel, float depth)
{
    float2 ndc = (float2(pixel) + 0.5) / clouds.extent * 2.0 - 1.0;
    float4 p = mul(clouds.inverseViewProjection, float4(ndc, depth, 1.0));
    return p.xyz / p.w;
}

struct CloudProfileGrid
{
    float sizeScale;
    float bankWeight;
};

float2 profileHorizontal(float3 p)
{
    return (p.xz - clouds.windOffset) / CellSize;
}

float profileWeather(float2 horizontal)
{
    return detailTexture.SampleLevel(detailSampler, float3(horizontal * 0.086, 0.37), 0);
}

bool outsideProfileLayer(float height)
{
    return height <= 0.0 || height >= 1.0;
}

float sampleProfile(float2 horizontal, float height, float weather, CloudProfileGrid grid)
{
    float coverage = saturate(clouds.coverage * lerp(0.64, 1.31, smoothstep(0.18, 0.59, weather)));
    float occupancyCoverage = coverage * 1.24;
    int2 origin = int2(floor(horizontal));
    int2 subcell = int2(floor(horizontal * 4.0)) & 127;
    uint candidates = cloudMasks[subcell.y * 128 + subcell.x];
    float body = 0.0;
    [loop]
    while (candidates != 0u)
    {
        int index = firstbitlow(candidates);
        candidates &= candidates - 1u;
        int2 cell = origin + int2(index % 3, index / 3) - 1;
        uint seed = mixBits(asuint(cell.x) * 0x8da6b343u ^ asuint(cell.y) * 0xd8163841u ^ 0x6271a365u);
        float occupancyInput = occupancyCoverage - randomUnit(seed);
        if (occupancyInput <= -0.065)
            continue;

        float2 center = float2(randomUnit(mixBits(seed + 1u)), randomUnit(mixBits(seed + 2u)));
        float size = lerp(0.52, 1.13, randomUnit(mixBits(seed + 3u))) * grid.sizeScale;
        float2 xz = (horizontal - float2(cell)) - center;
        if (dot(xz, xz) >= 0.5 * size * size)
            continue;

        float baseHeight = lerp(0.0, 0.29, randomUnit(mixBits(seed + 6u)));
        float heightScale = min(1.0 - baseHeight, lerp(0.56, 1.02, randomUnit(mixBits(seed + 5u))));
        float localHeight = (height - baseHeight) / heightScale;
        if (localHeight <= 0.0 || localHeight >= 1.0)
            continue;

        float angle = randomUnit(mixBits(seed + 4u)) * 6.2831853;
        float sinAngle, cosAngle;
        sincos(angle, sinAngle, cosAngle);
        xz = float2(dot(xz, float2(cosAngle, -sinAngle)), dot(xz, float2(sinAngle, cosAngle))) / size + 0.5;
        if (any(xz <= 0.0) || any(xz >= 1.0))
            continue;

        uint variant = seed & 7u;
        float3 tile = float3(variant & 1u, (variant >> 1) & 1u, variant >> 2);
        float3 local = float3(xz.x, localHeight, xz.y);
        float3 uvw = (tile * ProfileTileSize + 0.5 + local * (ProfileTileSize - 1.0)) / (ProfileTileSize * 2.0);
        float occupancy = smoothstep(-0.065, 0.11, occupancyInput);
        float profile = profileTexture.SampleLevel(profileSampler, uvw, 0) * occupancy;
        body += (1.0 - body) * profile;
    }

    if (grid.bankWeight > 0.0 && height > 0.06 && height < 0.76)
    {
        float2 bankCoords = float2(dot(horizontal, float2(0.92, 0.39)), dot(horizontal, float2(-0.39, 0.92)));
        float bankDetail = detailTexture.SampleLevel(detailSampler, float3(bankCoords * 0.23, 0.71), 0);
        float bankWeather = lerp(bankDetail, weather, 0.43);
        float bankTop = lerp(0.34, 0.76, bankWeather);
        float envelope = smoothstep(0.06, 0.21, height) * (1.0 - smoothstep(bankTop * 0.62, bankTop, height));
        float holes = smoothstep(0.37 - grid.bankWeight * 0.32, 0.63 - grid.bankWeight * 0.26, bankWeather);
        body = max(body, envelope * holes * grid.bankWeight * 0.78);
    }
    return body;
}

float layerHeight(float altitude)
{
    return (altitude - clouds.cloudBottom) / (clouds.cloudTop - clouds.cloudBottom);
}

float cloudDensity(float3 p, float altitude, float profile, float distance)
{
    float detailWeight = 1.0 - smoothstep(10.0, 32.0, distance);
    float erosion = 0.32;
    if (detailWeight != 0.0)
    {
        float3 coord = float3(p.x - clouds.windOffset.x, altitude, p.z - clouds.windOffset.y);
        float billow = detailTexture.SampleLevel(detailSampler, coord * 0.77, 0);
        float fine = detailTexture.SampleLevel(detailSampler, coord * 2.31 + 0.37, 0);
        erosion = lerp(0.32, (1.0 - billow) * 0.42 + (1.0 - fine) * 0.16, detailWeight);
    }
    return smoothstep(erosion * (1.0 - profile * 0.70), 0.87, profile) * clouds.density * 2.8;
}

float lightDepth(float3 p, float3 sunDirection, CloudProfileGrid grid)
{
    float opticalDepth = 0.0;
    float offset = 0.0;
    float stepSize = 0.13;
    [loop]
    for (int i = 0; i < 6; i++)
    {
        float3 q = p + sunDirection * (offset + stepSize * 0.5);
        float height = layerHeight(altitudeAt(q));
        if (height >= 1.0)
            break;
        if (height > 0.0)
        {
            float2 horizontal = profileHorizontal(q);
            float profile = sampleProfile(horizontal, height, profileWeather(horizontal), grid);
            opticalDepth += smoothstep(0.19, 0.87, profile) * stepSize;
        }
        offset += stepSize;
        stepSize *= 1.82;
    }
    return opticalDepth * clouds.density * 2.8;
}

float phaseLobe(float cosine, float g)
{
    float q = rsqrt(1.0 + g * g - 2.0 * g * cosine);
    return (1.0 - g * g) * q * q * q;
}

float4 marchClouds(int2 pixel, float depth)
{
    float3 origin = clouds.cameraPosition * 0.001;
    float3 ray = normalize(reconstructPosition(pixel, 0.5) - clouds.cameraPosition);
    float maxDistance = FarDistance;
    if (depth < SkyDepth)
        maxDistance = min(maxDistance, length(reconstructPosition(pixel, depth) - clouds.cameraPosition) * 0.001);

    float2 outer = intersectAltitude(origin, ray, clouds.cloudTop);
    float2 inner = intersectAltitude(origin, ray, clouds.cloudBottom);
    float start = max(outer.x, 0.0);
    float end = min(outer.y, maxDistance);
    float2 surface = intersectAltitude(origin, ray, 0.0);
    if (surface.x > 1e-4 && ray.y < 0.0)
        end = min(end, surface.x);
    if (end <= start)
        return 0.0;

    float altitude = altitudeAt(origin);
    if (altitude < clouds.cloudBottom)
        start = max(start, inner.y);
    else if (inner.x >= start && inner.x <= end)
        end = inner.x;
    if (end <= start)
        return 0.0;

    CloudProfileGrid grid;
    grid.sizeScale = lerp(0.82, 1.09, clouds.coverage);
    grid.bankWeight = smoothstep(0.52, 0.95, clouds.coverage);
    float topOffset = 0.42 / (clouds.cloudTop - clouds.cloudBottom);
    float3 sunDirection = normalize(clouds.sunDirection);
    float daylight = smoothstep(-0.11, 0.10, sunDirection.y);
    float sunVisibility = smoothstep(-0.058, 0.037, sunDirection.y);
    float3 sunColor = lerp(float3(1.00, 0.41, 0.19), float3(1.0, 0.96, 0.88), smoothstep(-0.035, 0.33, sunDirection.y));
    float lightAngle = dot(ray, sunDirection);
    float phase = 0.53 + 0.26 * phaseLobe(lightAngle, 0.55) + 0.08 * phaseLobe(lightAngle, -0.25);
    float jitter = lerp(0.26, 0.74, randomUnit(mixBits(uint(pixel.x) * 0x8da6b343u ^ uint(pixel.y) * 0xd8163841u)));
    float baseStep = max(0.068, (end - start) / 72.0);
    float current = start;
    float transmittance = 1.0;
    float3 radiance = 0.0;

    [loop]
    for (int i = 0; i < 76 && current < end && transmittance > 0.008; i++)
    {
        float ds = min(baseStep, end - current);
        float t = current + ds * jitter;
        float3 p = origin + ray * t;
        float sampleAltitude = altitudeAt(p);
        float height = layerHeight(sampleAltitude);
        float2 horizontal = profileHorizontal(p);
        float weather = 0.0;
        float profile = 0.0;
        if (!outsideProfileLayer(height))
        {
            weather = profileWeather(horizontal);
            profile = sampleProfile(horizontal, height, weather, grid);
        }
        current += ds;
        if (profile <= 0.018)
        {
            current += min(baseStep * 0.35, 0.075);
            continue;
        }
        float distanceFade = 1.0 - smoothstep(31.0, FarDistance, t);
        float density = cloudDensity(p, sampleAltitude, profile, t) * distanceFade;
        if (density < 0.003)
            continue;

        float topHeight = height + topOffset;
        float topDensity = 0.0;
        if (!outsideProfileLayer(topHeight))
            topDensity = sampleProfile(horizontal, topHeight, weather, grid);
        float skyOcclusion = exp(-clouds.density * (profile * 0.55 + topDensity * 1.15));
        float3 illumination = lerp(float3(0.012, 0.018, 0.034), float3(0.49, 0.55, 0.64), daylight)
            * (0.37 + 0.63 * skyOcclusion);
        if (sunVisibility > 0.0)
        {
            float tauSun = lightDepth(p, sunDirection, grid);
            float direct = exp(-tauSun);
            float scattered = 0.32 * exp(-tauSun * 0.29) + 0.085 * exp(-tauSun * 0.10);
            illumination += sunColor * sunVisibility * (phase * direct * 1.52 + scattered * 1.05);
        }
        float haze = smoothstep(9.0, 66.0, t) * 0.72;
        float3 hazeColor = lerp(float3(0.019, 0.026, 0.047), float3(0.68, 0.74, 0.82), daylight);
        illumination = lerp(illumination, hazeColor, haze);

        float stepT = exp(-density * ds);
        radiance += illumination * (transmittance * (1.0 - stepT));
        transmittance *= stepT;
    }
    return float4(radiance * clouds.environmentIntensity, 1.0 - transmittance);
}

[shader("fragment")]
float4 psMain(CloudsVertexOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy) * 2;
    return marchClouds(pixel, sceneDepth.Load(int3(pixel, 0)));
}

float depthWeight(float depth, float tapDepth, int2 tapPixel, float distance)
{
    if (depth >= SkyDepth || tapDepth >= SkyDepth)
        return (depth >= SkyDepth && tapDepth >= SkyDepth) ? 1.0 : 0.0;
    float tapDistance = length(reconstructPosition(tapPixel, tapDepth) - clouds.cameraPosition);
    return 1.0 - smoothstep(0.02, 0.12, abs(distance - tapDistance) / max(distance, 0.1));
}

[shader("fragment")]
float4 compositeMain(CloudsVertexOutput input) : SV_Target
{
    int2 pixel = int2(input.position.xy);
    float depth = sceneDepth.Load(int3(pixel, 0));
    int2 lowPixel = pixel / 2;
    if (all(pixel == lowPixel * 2))
        return cloudBuffer.Load(int3(lowPixel, 0));

    float2 fraction = float2(pixel - lowPixel * 2) * 0.5;
    int2 maxLow = (int2(clouds.extent) - 1) / 2;
    float distance = depth < SkyDepth ? length(reconstructPosition(pixel, depth) - clouds.cameraPosition) : 0.0;
    if (depth < SkyDepth && distance * 0.001 < clouds.cloudBottom - altitudeAt(clouds.cameraPosition * 0.001))
        return 0.0;
    float4 color = 0.0;
    float weight = 0.0;
    [unroll]
    for (int y = 0; y < 2; y++)
    {
        [unroll]
        for (int x = 0; x < 2; x++)
        {
            float spatial = (x == 0 ? 1.0 - fraction.x : fraction.x) * (y == 0 ? 1.0 - fraction.y : fraction.y);
            if (spatial > 0.0)
            {
                int2 tap = min(lowPixel + int2(x, y), maxLow);
                int2 tapPixel = tap * 2;
                float tapDepth = sceneDepth.Load(int3(tapPixel, 0));
                float w = spatial * depthWeight(depth, tapDepth, tapPixel, distance);
                color += cloudBuffer.Load(int3(tap, 0)) * w;
                weight += w;
            }
        }
    }
    if (weight <= 0.001)
        return marchClouds(pixel, depth);
    return color / weight;
}
