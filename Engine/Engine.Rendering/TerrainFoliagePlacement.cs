using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Engine.Mathematics;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TerrainFoliageInstance(Vector4 PositionScale, Vector4 RotationSize);

internal static class TerrainFoliagePlacement
{
    internal static void Build(TerrainData data, TerrainFoliagePrototype prototype, int blockX, int blockZ,
        float sizeX, float sizeZ, float heightScale, uint tileSeed, List<TerrainFoliageInstance> instances,
        out Vector3 boundsMin, out Vector3 boundsMax)
    {
        boundsMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        boundsMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        instances.Clear();
        ReadOnlySpan<byte> density = data.FoliageDensity(prototype.Id, blockX, blockZ);
        const int blockSize = TerrainData.FoliageBlockSize;
        uint seed = HashGuid(prototype.Id) ^ (uint)prototype.Seed ^ Hash(tileSeed);
        for (int i = 0; i < density.Length; i++)
        {
            byte value = density[i];
            if (value == 0)
                continue;
            int x = blockX * blockSize + i % blockSize, z = blockZ * blockSize + i / blockSize;
            uint cellSeed = Hash(seed ^ Hash((uint)x + 0x9E3779B9u) ^ Hash((uint)z + 0x85EBCA77u));
            int count = (int)((value * prototype.InstancesPerCell + (Hash(cellSeed) % 255)) / 255);
            for (int slot = 0; slot < count; slot++)
            {
                uint instanceSeed = Hash(cellSeed ^ ((uint)(slot + 1) * 0x27D4EB2Du));
                float u = (x + Random01(instanceSeed ^ 0xB5297A4Du)) / data.FoliageWidth;
                float v = (z + Random01(instanceSeed ^ 0x68E31DA4u)) / data.FoliageDepth;
                Vector3 point = new(u * sizeX, data.SampleTriangleHeight(u, v) * heightScale, v * sizeZ);
                float scale = float.Lerp(prototype.MinScale, prototype.MaxScale, Random01(instanceSeed ^ 0x1B56C4E9u));
                float yaw = (Random01(instanceSeed ^ 0xA7B77319u) - 0.5f) * prototype.RotationRange * (MathF.PI / 180f);
                (float sine, float cosine) = MathF.SinCos(yaw);
                float width = prototype.Kind == TerrainFoliageKind.Texture ? prototype.Width : 1f;
                float height = prototype.Kind == TerrainFoliageKind.Texture ? prototype.Height : 1f;
                instances.Add(new(new Vector4(point, scale), new Vector4(sine, cosine, width, height)));
                boundsMin = new(MathF.Min(boundsMin.X, point.X), MathF.Min(boundsMin.Y, point.Y), MathF.Min(boundsMin.Z, point.Z));
                boundsMax = new(MathF.Max(boundsMax.X, point.X), MathF.Max(boundsMax.Y, point.Y), MathF.Max(boundsMax.Z, point.Z));
            }
        }
    }

    internal static uint HashGuid(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        return Hash(BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            ^ Hash(BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]))
            ^ Hash(BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]))
            ^ Hash(BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..])));
    }

    private static float Random01(uint value) => (Hash(value) >> 8) * (1f / 16777216f);

    private static uint Hash(uint value)
    {
        value ^= value >> 16;
        value = unchecked(value * 0x7FEB352Du);
        value ^= value >> 15;
        value = unchecked(value * 0x846CA68Bu);
        return value ^ (value >> 16);
    }
}
