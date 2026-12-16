using Engine.Mathematics;

namespace Engine.Rendering;

internal sealed record TerrainImage(byte[] Pixels, int Width, int Height)
{
    public Vector4 Sample(float u, float v)
    {
        u -= MathF.Floor(u);
        v -= MathF.Floor(v);
        float x = u * Width - 0.5f;
        float y = v * Height - 0.5f;
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float fx = x - x0;
        float fy = y - y0;
        Vector4 a = Pixel(x0, y0);
        Vector4 b = Pixel(x0 + 1, y0);
        Vector4 c = Pixel(x0, y0 + 1);
        Vector4 d = Pixel(x0 + 1, y0 + 1);
        return (a * (1f - fx) + b * fx) * (1f - fy) + (c * (1f - fx) + d * fx) * fy;
    }

    private Vector4 Pixel(int x, int y)
    {
        x = (x % Width + Width) % Width;
        y = (y % Height + Height) % Height;
        int i = (y * Width + x) * 4;
        return new Vector4(Pixels[i] / 255f, Pixels[i + 1] / 255f, Pixels[i + 2] / 255f, Pixels[i + 3] / 255f);
    }
}

internal sealed record TerrainLayerSource(MaterialProperties? Properties, TerrainImage? Albedo, TerrainImage? Metallic,
    TerrainImage? Roughness, TerrainImage? Normal, TerrainImage? AmbientOcclusion, TerrainImage? Emission);

internal static class TerrainSurfaceBaker
{
    public const int Size = 512;
    public const int Slots = 6;

    public static byte[][] Bake(Terrain terrain, TerrainData data, int chunkX, int chunkZ, int resolution, TerrainLayerSource[] layers)
    {
        byte[][] output = Enumerable.Range(0, Slots).Select(_ => new byte[Size * Size * 4]).ToArray();
        int startX = chunkX * resolution;
        int startZ = chunkZ * resolution;
        int endX = Math.Min(startX + resolution, data.Width - 1);
        int endZ = Math.Min(startZ + resolution, data.Depth - 1);
        for (int z = 0; z < Size; z++)
        for (int x = 0; x < Size; x++)
        {
            float sampleX = float.Lerp(startX, endX, (float)x / (Size - 1));
            float sampleZ = float.Lerp(startZ, endZ, (float)z / (Size - 1));
            int x0 = (int)sampleX;
            int z0 = (int)sampleZ;
            int x1 = Math.Min(x0 + 1, data.Width - 1);
            int z1 = Math.Min(z0 + 1, data.Depth - 1);
            float tx = sampleX - x0;
            float tz = sampleZ - z0;
            float worldX = sampleX / (data.Width - 1) * terrain.SizeX;
            float worldZ = sampleZ / (data.Depth - 1) * terrain.SizeZ;
            Vector3 albedo = Vector3.Zero;
            Vector3 normal = Vector3.Zero;
            Vector3 emission = Vector3.Zero;
            float metallic = 0f, roughness = 0f, ao = 0f;
            for (int layer = 0; layer < layers.Length; layer++)
            {
                float top = float.Lerp(data.GetLayerWeight(x0, z0, layer), data.GetLayerWeight(x1, z0, layer), tx);
                float bottom = float.Lerp(data.GetLayerWeight(x0, z1, layer), data.GetLayerWeight(x1, z1, layer), tx);
                float weight = float.Lerp(top, bottom, tz);
                if (weight <= 0f)
                    continue;
                TerrainLayerSource source = layers[layer];
                MaterialProperties? p = source.Properties;
                if (p is null)
                {
                    float checker = (((int)MathF.Floor(worldX / 8f) + (int)MathF.Floor(worldZ / 8f)) & 1) == 0 ? 0.97f : 0.78f;
                    albedo += new Vector3(checker) * weight;
                    normal += new Vector3(0f, 0f, 1f) * weight;
                    roughness += 0.8f * weight;
                    ao += weight;
                    continue;
                }
                float u = sampleX / (data.Width - 1) * p.UvScale.X + p.UvOffset.X;
                float v = sampleZ / (data.Depth - 1) * p.UvScale.Y + p.UvOffset.Y;
                Vector4 a = source.Albedo?.Sample(u, v) ?? Vector4.One;
                Vector3 color = new(a.X * p.AlbedoColor.X, a.Y * p.AlbedoColor.Y, a.Z * p.AlbedoColor.Z);
                albedo += color * weight;
                metallic += p.Metallic * Channel(source.Metallic?.Sample(u, v) ?? Vector4.One, p.MetallicChannel) * weight;
                roughness += p.Roughness * Channel(source.Roughness?.Sample(u, v) ?? Vector4.One, p.RoughnessChannel) * weight;
                ao += float.Lerp(1f, Channel(source.AmbientOcclusion?.Sample(u, v) ?? Vector4.One, p.AmbientOcclusionChannel), p.AoStrength) * weight;
                Vector4 n = source.Normal?.Sample(u, v) ?? new Vector4(0.5f, 0.5f, 1f, 1f);
                normal += new Vector3((n.X * 2f - 1f) * p.NormalScale, (n.Y * 2f - 1f) * p.NormalScale, n.Z * 2f - 1f) * weight;
                Vector4 e = source.Emission?.Sample(u, v) ?? Vector4.One;
                Vector3 emissive = p.LegacyEmission ? color : new Vector3(e.X * p.EmissionColor.X, e.Y * p.EmissionColor.Y, e.Z * p.EmissionColor.Z);
                emission += emissive * (p.EmissiveIntensity * weight);
            }
            normal = normal.LengthSquared > 1e-8f ? normal.Normalized : Vector3.UnitZ;
            int offset = (z * Size + x) * 4;
            Write(output[0], offset, albedo);
            Write(output[1], offset, new Vector3(metallic));
            Write(output[2], offset, new Vector3(roughness));
            Write(output[3], offset, normal * 0.5f + new Vector3(0.5f));
            Write(output[4], offset, new Vector3(ao));
            Write(output[5], offset, emission);
        }
        return output;
    }

    private static float Channel(Vector4 value, TextureChannel channel) => channel switch
    {
        TextureChannel.G => value.Y,
        TextureChannel.B => value.Z,
        TextureChannel.A => value.W,
        _ => value.X,
    };

    private static void Write(byte[] pixels, int offset, Vector3 value)
    {
        pixels[offset] = (byte)(Math.Clamp(value.X, 0f, 1f) * 255f);
        pixels[offset + 1] = (byte)(Math.Clamp(value.Y, 0f, 1f) * 255f);
        pixels[offset + 2] = (byte)(Math.Clamp(value.Z, 0f, 1f) * 255f);
        pixels[offset + 3] = 255;
    }
}
