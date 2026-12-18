using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class CompressedTextureTests
{
    [Theory]
    [InlineData(TextureFormat.BC4Unorm, 8)]
    [InlineData(TextureFormat.BC5Unorm, 16)]
    [InlineData(TextureFormat.BC7Srgb, 16)]
    public void LayoutRoundsUpToBlocksAndValidatesMipTail(TextureFormat format, int bytes)
    {
        using NullDevice device = new();
        using ITexture texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(8, 8), MipLevels = 4, Format = format, Usage = TextureUsage.Sampled,
        });
        Assert.Equal((ulong)(bytes * 4), format.SizeBytes(8, 8));
        Assert.Equal((ulong)bytes, format.SizeBytes(1, 1));
        Assert.Equal((ulong)256, TextureUploadValidation.PaddedBufferSize(texture, 3));
        device.UploadTextureSubresources(texture,
        [
            new TextureSubresourceData { MipLevel = 0, ArrayLayer = 0, Data = new byte[bytes * 4] },
            new TextureSubresourceData { MipLevel = 3, ArrayLayer = 0, Data = new byte[bytes] },
        ]);
        Assert.Throws<ArgumentException>(() => device.UploadTextureSubresources(texture,
            [new TextureSubresourceData { MipLevel = 3, ArrayLayer = 0, Data = new byte[bytes - 1] }]));
        Assert.Throws<ArgumentException>(() => device.UploadTextureRegion(texture, 0, 0, 1, 0, 4, 4, new byte[bytes]));
    }
}
