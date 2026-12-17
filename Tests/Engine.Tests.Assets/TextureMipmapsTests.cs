using Engine.Assets;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class TextureMipmapsTests
{
    [Fact]
    public void OddRectangularImageProducesExpectedMipDimensions()
    {
        byte[] pixels = Enumerable.Range(0, 3 * 2).SelectMany(index => new byte[] { (byte)index, 0, 0, 255 }).ToArray();

        byte[][] levels = TextureMipmaps.Create(pixels, 3, 2, false);

        Assert.Equal(2, levels.Length);
        Assert.Equal(3 * 2 * 4, levels[0].Length);
        Assert.Equal(4, levels[1].Length);
        Assert.Equal((byte)2, levels[1][0]);
        Assert.Equal((byte)255, levels[1][3]);
    }

    [Fact]
    public void LinearRgbaMipAveragesChannels()
    {
        byte[] pixels =
        [
            0, 20, 40, 60,
            40, 60, 80, 100,
            80, 100, 120, 140,
            120, 140, 160, 180,
        ];

        byte[] mip = Assert.Single(TextureMipmaps.Create(pixels, 2, 2, false).Skip(1));

        Assert.Equal(new byte[] { 60, 80, 100, 120 }, mip);
    }

    [Fact]
    public void SrgbMipAveragesRgbInLinearSpaceAndKeepsOpaqueAlpha()
    {
        byte[] pixels =
        [
            0, 0, 0, 255,
            255, 255, 255, 255,
            255, 255, 255, 255,
            0, 0, 0, 255,
        ];

        byte[] mip = Assert.Single(TextureMipmaps.Create(pixels, 2, 2, true).Skip(1));

        Assert.Equal(new byte[] { 188, 188, 188, 255 }, mip);
    }

    [Fact]
    public void OddImageChainPreservesUniformColorAtEveryLevel()
    {
        byte[] pixels = Enumerable.Repeat(new byte[] { 37, 91, 143, 255 }, 5 * 3).SelectMany(pixel => pixel).ToArray();

        byte[][] levels = TextureMipmaps.Create(pixels, 5, 3, false);

        Assert.Equal(3, levels.Length);
        Assert.Equal(5 * 3 * 4, levels[0].Length);
        Assert.Equal(2 * 1 * 4, levels[1].Length);
        Assert.Equal(4, levels[2].Length);
        foreach (byte[] level in levels)
            for (int offset = 0; offset < level.Length; offset += 4)
                Assert.Equal(new byte[] { 37, 91, 143, 255 }, level[offset..(offset + 4)]);
    }

    [Fact]
    public void RejectsNullPixelsInvalidDimensionsAndIncorrectPayloadLength()
    {
        Assert.Throws<ArgumentNullException>(() => TextureMipmaps.Create(null!, 1, 1, false));
        Assert.Throws<ArgumentException>(() => TextureMipmaps.Create([], 0, 1, false));
        Assert.Throws<ArgumentException>(() => TextureMipmaps.Create(new byte[4], 1, 2, false));
    }
}
