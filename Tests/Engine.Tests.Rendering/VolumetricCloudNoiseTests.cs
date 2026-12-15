using System.Buffers.Binary;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class VolumetricCloudNoiseTests
{
    private static readonly Lazy<VolumetricCloudNoise.NoiseData> Noise = new(VolumetricCloudNoise.Generate);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-32, 31)]
    [InlineData(137, -241)]
    public void CellMasksCoverEveryPotentialCloudAcrossGridSeams(int centerX, int centerY)
    {
        uint[] masks = new uint[VolumetricCloudNoise.MaskCount];
        Array.Fill(masks, uint.MaxValue);
        VolumetricCloudNoise.BuildCellMasks(masks, centerX, centerY);
        Assert.All(masks, mask => Assert.InRange(mask, 0u, 511u));
        Assert.Contains(0u, masks);
        for (int y = centerY - 14; y <= centerY + 14; y++)
        for (int x = centerX - 14; x <= centerX + 14; x++)
        {
            uint seed = Hash((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ 0x6271a365u);
            double cx = x + (Hash(seed + 1) >> 8) / 16777216d;
            double cy = y + (Hash(seed + 2) >> 8) / 16777216d;
            double size = (0.52 + 0.61 * (Hash(seed + 3) >> 8) / 16777216d) * 1.09;
            for (int j = (y - 1) * 4; j < (y + 2) * 4; j++)
            for (int i = (x - 1) * 4; i < (x + 2) * 4; i++)
            {
                double dx = cx - Math.Clamp(cx, i / 4d, (i + 1) / 4d);
                double dy = cy - Math.Clamp(cy, j / 4d, (j + 1) / 4d);
                if (dx * dx + dy * dy >= size * size * 0.5)
                    continue;
                int bit = (y - (int)Math.Floor(j / 4d) + 1) * 3 + x - (int)Math.Floor(i / 4d) + 1;
                Assert.NotEqual(0u, masks[(j & 127) * 128 + (i & 127)] & (1u << bit));
            }
        }

        static uint Hash(uint value)
        {
            value = (value ^ (value >> 16)) * 0x7feb352du;
            value = (value ^ (value >> 15)) * 0x846ca68bu;
            return value ^ (value >> 16);
        }
    }

    [Fact]
    public void GeneratesDeterministicDensityProfilesAndDetail()
    {
        VolumetricCloudNoise.NoiseData first = Noise.Value;
        VolumetricCloudNoise.NoiseData next = VolumetricCloudNoise.Generate();
        Assert.True(first.Profiles.AsSpan().SequenceEqual(next.Profiles));
        Assert.True(first.Detail.AsSpan().SequenceEqual(next.Detail));
        Assert.True(first.Detail.Max() - first.Detail.Min() > 128);
    }

    [Fact]
    public void ProfileTilesHaveDenseBodiesAndEmptyBorders()
    {
        const int size = VolumetricCloudNoise.ProfileSize;
        const int tile = size / 2;
        byte[] profiles = Noise.Value.Profiles;
        for (int variant = 0; variant < 8; variant++)
        {
            int ox = (variant & 1) * tile;
            int oy = ((variant >> 1) & 1) * tile;
            int oz = (variant >> 2) * tile;
            int dense = 0;
            bool emptyBorders = true;
            for (int z = 0; z < tile; z++)
            for (int y = 0; y < tile; y++)
            for (int x = 0; x < tile; x++)
            {
                byte value = profiles[x + ox + size * (y + oy + size * (z + oz))];
                if (x is 0 or tile - 1 || y is 0 or tile - 1 || z is 0 or tile - 1)
                    emptyBorders &= value == 0;
                if (value > 220)
                    dense++;
            }
            Assert.True(emptyBorders);
            Assert.InRange(dense, 3_000, tile * tile * tile / 3);
        }
    }

    [Fact]
    public void CacheRoundTripsAndRejectsOldOrTruncatedPayloads()
    {
        VolumetricCloudNoise.NoiseData expected = Noise.Value;
        using var stream = new MemoryStream();
        VolumetricCloudNoise.WriteCache(stream, expected);
        stream.Position = 0;
        VolumetricCloudNoise.NoiseData decoded = Assert.IsType<VolumetricCloudNoise.NoiseData>(VolumetricCloudNoise.ReadCache(stream));
        Assert.True(expected.Profiles.AsSpan().SequenceEqual(decoded.Profiles));
        Assert.True(expected.Detail.AsSpan().SequenceEqual(decoded.Detail));

        byte[] bytes = stream.ToArray();
        using var truncated = new MemoryStream(bytes, 0, bytes.Length - 1);
        Assert.Null(VolumetricCloudNoise.ReadCache(truncated));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 10);
        using var old = new MemoryStream(bytes);
        Assert.Null(VolumetricCloudNoise.ReadCache(old));
    }
}
