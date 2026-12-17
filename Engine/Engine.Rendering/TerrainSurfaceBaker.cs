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
    TerrainImage? Roughness, TerrainImage? Normal, TerrainImage? AmbientOcclusion, TerrainImage? Emission, int AlbedoWidth = 0, int AlbedoHeight = 0);

internal sealed record TerrainSurfaceSnapshot(int Width, int Depth, float SizeX, float SizeZ,
    int StartX, int StartZ, float[,,] Weights, int Resolution, bool Preview = false);

internal static class TerrainSurfaceBaker
{
    public const int DefaultSize = 2048;
    public const int PreviewSize = 128;

    public static int NormalizeResolution(int resolution) => resolution switch
    {
        <= 16 => 16,
        <= 32 => 32,
        <= 64 => 64,
        <= 128 => 128,
        <= 256 => 256,
        <= 512 => 512,
        <= 1024 => 1024,
        <= 2048 => 2048,
        _ => 4096,
    };
    public const int Slots = 6;

    public static TerrainSurfaceSnapshot Capture(Terrain terrain, TerrainData data, int chunkX, int chunkZ, int resolution)
    {
        int startX = chunkX * resolution;
        int startZ = chunkZ * resolution;
        int width = Math.Min(resolution + 1, data.Width - startX);
        int depth = Math.Min(resolution + 1, data.Depth - startZ);
        float[,,] weights;
        if (data.AlphamapWidth == data.Width && data.AlphamapDepth == data.Depth)
            weights = data.GetAlphamaps(startX, startZ, width, depth);
        else
        {
            weights = new float[depth, width, data.WeightLayerCount];
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            for (int layer = 0; layer < data.WeightLayerCount; layer++)
                weights[z, x, layer] = data.SampleLayerWeight((float)(startX + x) / (data.Width - 1), (float)(startZ + z) / (data.Depth - 1), layer);
        }
        if (terrain.AutoTextureByHeight)
        {
            int count = weights.GetLength(2);
            float interval = MathF.Max(terrain.AutoTextureHeightInterval, 0.001f);
            float blend = Math.Clamp(terrain.AutoTextureBlendDistance, 0.001f, interval);
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                float height = data.GetHeight(startX + x, startZ + z) * terrain.HeightScale;
                float position = (height - terrain.AutoTextureStartHeight) / interval;
                int lower = Math.Clamp((int)MathF.Floor(position), 0, count - 1);
                int upper = Math.Min(lower + 1, count - 1);
                float fraction = Math.Clamp((height - (terrain.AutoTextureStartHeight + (lower + 1) * interval) + blend) / blend, 0f, 1f);
                for (int layer = 0; layer < count; layer++)
                    weights[z, x, layer] = layer == lower ? 1f - (upper == lower ? 0f : fraction) : layer == upper ? fraction : 0f;
            }
        }
        return new(data.Width, data.Depth, terrain.SizeX, terrain.SizeZ, startX, startZ, weights, NormalizeResolution(terrain.TextureResolution), terrain.IsEditing);
    }

    public static byte[][] Bake(Terrain terrain, TerrainData data, int chunkX, int chunkZ, int resolution, TerrainLayerSource[] layers) =>
        Bake(Capture(terrain, data, chunkX, chunkZ, resolution), layers);

    public static byte[][] Bake(TerrainSurfaceSnapshot snapshot, TerrainLayerSource[] layers)
    {
        bool uniform = true;
        for (int z = 0; z < snapshot.Weights.GetLength(0) && uniform; z++)
        for (int x = 0; x < snapshot.Weights.GetLength(1) && uniform; x++)
        for (int layer = 0; layer < layers.Length; layer++)
            if (snapshot.Weights[z, x, layer] != snapshot.Weights[0, 0, layer])
            {
                uniform = false;
                break;
            }
        bool checker = layers.All(layer => layer.Properties is null);
        bool constant = uniform && layers.Where((_, index) => snapshot.Weights[0, 0, index] > 0f)
            .All(layer => layer.Properties is not null && layer.Albedo is null && layer.Metallic is null
                && layer.Roughness is null && layer.Normal is null && layer.AmbientOcclusion is null && layer.Emission is null);
        if (!checker && !constant)
        {
            return Bake(snapshot, layers, snapshot.Preview ? PreviewSize : snapshot.Resolution);
        }
        byte[][] pixel = Bake(snapshot, layers, 1);
        int outputSize = snapshot.Preview ? PreviewSize : snapshot.Resolution;
        byte[][] output = Enumerable.Range(0, Slots).Select(_ => new byte[outputSize * outputSize * 4]).ToArray();
        for (int slot = 0; slot < Slots; slot++)
        for (int offset = 0; offset < output[slot].Length; offset += 4)
            pixel[slot].CopyTo(output[slot], offset);
        if (checker)
        {
            float endX = snapshot.StartX + snapshot.Weights.GetLength(1) - 1;
            float endZ = snapshot.StartZ + snapshot.Weights.GetLength(0) - 1;
            for (int z = 0; z < outputSize; z++)
            {
                float worldZ = float.Lerp(snapshot.StartZ, endZ, (float)z / (outputSize - 1)) / (snapshot.Depth - 1) * snapshot.SizeZ;
                for (int x = 0; x < outputSize; x++)
                {
                    float worldX = float.Lerp(snapshot.StartX, endX, (float)x / (outputSize - 1)) / (snapshot.Width - 1) * snapshot.SizeX;
                    byte value = (byte)((((int)MathF.Floor(worldX / 8f) + (int)MathF.Floor(worldZ / 8f)) & 1) == 0 ? 0.97f * 255f : 0.78f * 255f);
                    int offset = (z * outputSize + x) * 4;
                    output[0][offset] = output[0][offset + 1] = output[0][offset + 2] = value;
                }
            }
        }
        return output;
    }

    private static byte[][] Bake(TerrainSurfaceSnapshot snapshot, TerrainLayerSource[] layers, int size)
    {
        byte[][] output = Enumerable.Range(0, Slots).Select(_ => new byte[size * size * 4]).ToArray();
        int startX = snapshot.StartX;
        int startZ = snapshot.StartZ;
        int endX = startX + snapshot.Weights.GetLength(1) - 1;
        int endZ = startZ + snapshot.Weights.GetLength(0) - 1;
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            float sampleX = float.Lerp(startX, endX, (float)x / Math.Max(size - 1, 1));
            float sampleZ = float.Lerp(startZ, endZ, (float)z / Math.Max(size - 1, 1));
            int x0 = (int)sampleX;
            int z0 = (int)sampleZ;
            int x1 = Math.Min(x0 + 1, endX);
            int z1 = Math.Min(z0 + 1, endZ);
            float tx = sampleX - x0;
            float tz = sampleZ - z0;
            float worldX = sampleX / (snapshot.Width - 1) * snapshot.SizeX;
            float worldZ = sampleZ / (snapshot.Depth - 1) * snapshot.SizeZ;

            Vector3 albedo = Vector3.Zero;
            Vector3 normal = Vector3.Zero;
            Vector3 emission = Vector3.Zero;
            float metallic = 0f, roughness = 0f, ao = 0f;
            for (int layer = 0; layer < layers.Length; layer++)
            {
                float top = float.Lerp(snapshot.Weights[z0 - startZ, x0 - startX, layer], snapshot.Weights[z0 - startZ, x1 - startX, layer], tx);
                float bottom = float.Lerp(snapshot.Weights[z1 - startZ, x0 - startX, layer], snapshot.Weights[z1 - startZ, x1 - startX, layer], tx);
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
                float u = worldX * p.UvScale.X + p.UvOffset.X;
                float v = worldZ * p.UvScale.Y + p.UvOffset.Y;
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
            int offset = (z * size + x) * 4;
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
