using System.Buffers.Binary;
using System.Numerics;

namespace Engine.Rendering;

internal static class VolumetricCloudNoise
{
    internal const int MaskCount = 128 * 128;
    internal const int ProfileSize = 128;
    internal const int DetailSize = 48;
    private const int CacheVersion = 11;
    private const int HeaderSize = 16;
    private const int ProfileBytes = ProfileSize * ProfileSize * ProfileSize;
    private const int DetailBytes = DetailSize * DetailSize * DetailSize;

    internal sealed record NoiseData(byte[] Profiles, byte[] Detail);
    private readonly record struct Lobe(Vector3 Center, Vector3 Radius);

    internal static NoiseData Generate() => new(GenerateProfiles(), GenerateDetail());

    private static uint CloudHash(uint n)
    {
        n = (n ^ (n >> 16)) * 0x7feb352du;
        n = (n ^ (n >> 15)) * 0x846ca68bu;
        return n ^ (n >> 16);
    }

    internal static void BuildCellMasks(Span<uint> masks, int centerX, int centerY)
    {
        masks.Clear();
        for (int y = centerY - 16; y < centerY + 16; y++)
        for (int x = centerX - 16; x < centerX + 16; x++)
        {
            uint seed = CloudHash((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ 0x6271a365u);
            float cx = (CloudHash(seed + 1u) >> 8) / 16777216f;
            float cy = (CloudHash(seed + 2u) >> 8) / 16777216f;
            float size = 0.52f + (CloudHash(seed + 3u) >> 8) * (0.61f / 16777216f);
            float reach = size * 1.09f * 0.707107f + 0.0001f;
            for (int j = (int)MathF.Floor((cy - reach) * 4); j <= (int)MathF.Floor((cy + reach) * 4); j++)
            for (int i = (int)MathF.Floor((cx - reach) * 4); i <= (int)MathF.Floor((cx + reach) * 4); i++)
            {
                float dx = Math.Max(0f, MathF.Abs(i * 0.25f + 0.125f - cx) - 0.125f);
                float dy = Math.Max(0f, MathF.Abs(j * 0.25f + 0.125f - cy) - 0.125f);
                if (dx * dx + dy * dy > reach * reach)
                    continue;
                int index = ((y * 4 + j) & 127) * 128 + ((x * 4 + i) & 127);
                masks[index] |= 1u << (4 - (j >> 2) * 3 - (i >> 2));
            }
        }
    }

    internal static void WriteCache(Stream stream, NoiseData noise)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        "ECLD"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], CacheVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], ProfileSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], DetailSize);
        stream.Write(header);
        stream.Write(noise.Profiles);
        stream.Write(noise.Detail);
    }

    internal static NoiseData? ReadCache(Stream stream)
    {
        if (stream.Length != HeaderSize + ProfileBytes + DetailBytes)
            return null;
        Span<byte> header = stackalloc byte[HeaderSize];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("ECLD"u8)
            || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != CacheVersion
            || BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != ProfileSize
            || BinaryPrimitives.ReadInt32LittleEndian(header[12..]) != DetailSize)
            return null;
        byte[] profiles = new byte[ProfileBytes];
        byte[] detail = new byte[DetailBytes];
        stream.ReadExactly(profiles);
        stream.ReadExactly(detail);
        return new NoiseData(profiles, detail);
    }

    private static byte[] GenerateProfiles()
    {
        const int tile = ProfileSize / 2;
        byte[] data = new byte[ProfileBytes];
        Parallel.For(0, 8, variant =>
        {
            Lobe[] lobes = MakeLobes(variant);
            int ox = (variant & 1) * tile;
            int oy = ((variant >> 1) & 1) * tile;
            int oz = (variant >> 2) * tile;
            for (int z = 1; z < tile - 1; z++)
            for (int y = 1; y < tile - 1; y++)
            for (int x = 1; x < tile - 1; x++)
            {
                Vector3 p = new Vector3(x, y, z) / (tile - 1);
                float interior = -1f;
                foreach (Lobe lobe in lobes)
                {
                    float surface = 1f - ((p - lobe.Center) / lobe.Radius).Length();
                    float overlap = MathF.Max(0f, 0.20f - MathF.Abs(interior - surface));
                    interior = MathF.Max(interior, surface) + overlap * overlap * 1.25f;
                }

                float baseHeight = 0.105f + 0.026f * (p.X - p.Z);
                float profile = SmoothStep(0f, 0.45f, interior) * SmoothStep(baseHeight, baseHeight + 0.095f, p.Y);
                data[(x + ox) + ProfileSize * ((y + oy) + ProfileSize * (z + oz))] = ToByte(profile);
            }
        });
        return data;
    }

    private static Lobe[] MakeLobes(int variant)
    {
        float r(int channel) => HashUnit(variant, channel, 17);
        var lobes = new Lobe[14];
        var core = new Vector3(0.5f + (r(0) - 0.5f) * 0.10f, 0.34f, 0.5f + (r(1) - 0.5f) * 0.10f);
        lobes[0] = new Lobe(core, new Vector3(0.30f + 0.04f * r(2), 0.22f, 0.30f + 0.04f * r(3)));
        var crown = new Vector3(core.X + (r(4) - 0.5f) * 0.22f, 0.54f + r(5) * 0.13f, core.Z + (r(6) - 0.5f) * 0.22f);
        lobes[1] = new Lobe(crown, new Vector3(0.22f, 0.25f + 0.05f * r(7), 0.22f));
        for (int i = 2; i < lobes.Length; i++)
        {
            int b = i * 6;
            float angle = (i + r(b) * 0.55f) * (MathF.Tau / 6f);
            float spread = i < 8 ? 0.17f + 0.075f * r(b + 1) : 0.085f + 0.115f * r(b + 1);
            Vector3 center = i < 8 ? core : crown;
            center += new Vector3(MathF.Cos(angle) * spread, (r(b + 2) - 0.25f) * 0.23f, MathF.Sin(angle) * spread);
            center = Vector3.Clamp(center, new Vector3(0.20f), new Vector3(0.80f));
            lobes[i] = new Lobe(center, new Vector3(0.105f + 0.08f * r(b + 3), 0.12f + 0.085f * r(b + 4), 0.105f + 0.08f * r(b + 5)));
        }
        return lobes;
    }

    private static byte[] GenerateDetail()
    {
        byte[] data = new byte[DetailBytes];
        Parallel.For(0, DetailSize, z =>
        {
            for (int y = 0; y < DetailSize; y++)
            for (int x = 0; x < DetailSize; x++)
            {
                Vector3 p = new Vector3(x, y, z) / DetailSize;
                float billow = Cellular(p, 5) * 0.66f + Cellular(p, 10) * 0.25f + Cellular(p, 20) * 0.09f;
                data[x + DetailSize * (y + DetailSize * z)] = ToByte(billow);
            }
        });
        return data;
    }

    private static float Cellular(Vector3 p, int period)
    {
        p *= period;
        int cx = (int)p.X, cy = (int)p.Y, cz = (int)p.Z;
        float minDistance = 2f;
        for (int z = cz - 1; z <= cz + 1; z++)
        for (int y = cy - 1; y <= cy + 1; y++)
        for (int x = cx - 1; x <= cx + 1; x++)
        {
            int ix = (x + period) % period;
            int iy = (y + period) % period;
            int iz = (z + period) % period;
            Vector3 feature = new(x + HashUnit(ix, iy, iz), y + HashUnit(iy, iz, ix + 41), z + HashUnit(iz, ix, iy + 83));
            minDistance = MathF.Min(minDistance, Vector3.DistanceSquared(p, feature));
        }
        return Math.Clamp(1f - MathF.Sqrt(minDistance), 0f, 1f);
    }

    private static float SmoothStep(float a, float b, float value)
    {
        float t = Math.Clamp((value - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float HashUnit(int x, int y, int z)
    {
        uint value = unchecked((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu);
        value ^= value >> 16;
        value = unchecked(value * 0x7feb352du);
        value ^= value >> 15;
        value = unchecked(value * 0x846ca68bu);
        value ^= value >> 16;
        return (value >> 8) * (1f / 16777216f);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);
}
