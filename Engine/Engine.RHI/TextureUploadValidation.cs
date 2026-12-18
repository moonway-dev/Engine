namespace Engine.RHI;

public static class TextureUploadValidation
{
    // Row pitch required by buffer to image transfers in every graphics API that has a constant buffer
    // row alignment (Direct3D 12 requires 256 bytes, Vulkan allows less but never more).
    public const uint RowPitchAlignment = 256;

    public static uint AlignRowPitch(uint width, uint bytesPerPixel)
    {
        uint row = checked(width * bytesPerPixel);
        return (row + RowPitchAlignment - 1) / RowPitchAlignment * RowPitchAlignment;
    }

    public static uint AlignRowPitch(ITexture texture, uint mipLevel = 0)
    {
        ArgumentNullException.ThrowIfNull(texture);
        uint width = Math.Max(1u, texture.Width >> checked((int)mipLevel));
        return AlignRowPitch(texture.Format.RowBytes(width), 1);
    }

    public static ulong PaddedBufferSize(ITexture texture, uint mipLevel = 0)
    {
        ArgumentNullException.ThrowIfNull(texture);
        uint height = Math.Max(1u, texture.Height >> checked((int)mipLevel));
        return (ulong)AlignRowPitch(texture, mipLevel) * texture.Format.Rows(height);
    }

    public static void ValidateSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources)
    {
        ArgumentNullException.ThrowIfNull(texture);
        HashSet<(uint Mip, uint Layer)> written = [];
        foreach (TextureSubresourceData subresource in subresources)
        {
            if (subresource.MipLevel >= texture.MipLevels)
                throw new ArgumentOutOfRangeException(nameof(subresources), "Mip level is outside the texture.");
            if (subresource.ArrayLayer >= texture.ArrayLayers)
                throw new ArgumentOutOfRangeException(nameof(subresources), "Array layer is outside the texture.");
            if (!written.Add((subresource.MipLevel, subresource.ArrayLayer)))
                throw new ArgumentException("A mip/layer subresource may only be uploaded once per call.", nameof(subresources));

            uint width = Math.Max(1u, texture.Width >> checked((int)subresource.MipLevel));
            uint height = Math.Max(1u, texture.Height >> checked((int)subresource.MipLevel));
            uint depth = Math.Max(1u, texture.Depth >> checked((int)subresource.MipLevel));
            ulong expectedSize = texture.Format.SizeBytes(width, height, depth);
            if ((ulong)subresource.Data.Length != expectedSize)
                throw new ArgumentException(
                    $"Mip {subresource.MipLevel}, layer {subresource.ArrayLayer} requires {expectedSize} bytes, got {subresource.Data.Length}.",
                    nameof(subresources));
        }
    }

    public static void ValidateRegion(ITexture texture, uint mipLevel, uint arrayLayer, uint x, uint y, uint width, uint height, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (texture.Dimension == TextureDimension.Texture3D)
            throw new NotSupportedException("Texture region uploads require a two-dimensional texture.");
        if (texture.Format is TextureFormat.D16Unorm or TextureFormat.D32Float or TextureFormat.D24UnormS8Uint or TextureFormat.D32FloatS8Uint)
            throw new NotSupportedException("Texture region uploads require a color texture.");
        if (mipLevel >= texture.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(mipLevel));
        if (arrayLayer >= texture.ArrayLayers)
            throw new ArgumentOutOfRangeException(nameof(arrayLayer));
        uint mipWidth = Math.Max(1u, texture.Width >> checked((int)mipLevel));
        uint mipHeight = Math.Max(1u, texture.Height >> checked((int)mipLevel));
        if (width == 0 || height == 0 || x > mipWidth || y > mipHeight || width > mipWidth - x || height > mipHeight - y)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture region is empty or outside the mip extent.");
        uint block = texture.Format.BlockWidth();
        if (x % block != 0 || y % block != 0 || width % block != 0 && x + width != mipWidth || height % block != 0 && y + height != mipHeight)
            throw new ArgumentException("Compressed texture regions must align to blocks or reach the mip boundary.");
        ulong expectedSize = texture.Format.SizeBytes(width, height);
        if ((ulong)data.Length != expectedSize)
            throw new ArgumentException($"Texture region requires {expectedSize} bytes, got {data.Length}.", nameof(data));
    }
}
