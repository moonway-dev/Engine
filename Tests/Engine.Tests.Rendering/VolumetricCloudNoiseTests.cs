using System.Buffers.Binary;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class VolumetricCloudNoiseTests
{
    private static readonly Lazy<VolumetricCloudNoise.NoiseData> Noise = new(VolumetricCloudNoise.Generate);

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
