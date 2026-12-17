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
        return AlignRowPitch(width, (uint)BytesPerPixel(texture.Format));
    }

    public static ulong PaddedBufferSize(ITexture texture, uint mipLevel = 0)
    {
        ArgumentNullException.ThrowIfNull(texture);
        uint height = Math.Max(1u, texture.Height >> checked((int)mipLevel));
        return (ulong)AlignRowPitch(texture, mipLevel) * height;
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
            ulong expectedSize = checked((ulong)width * height * depth * (uint)BytesPerPixel(texture.Format));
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
        ulong expectedSize = checked((ulong)width * height * (uint)BytesPerPixel(texture.Format));
        if ((ulong)data.Length != expectedSize)
            throw new ArgumentException($"Texture region requires {expectedSize} bytes, got {data.Length}.", nameof(data));
    }

    private static int BytesPerPixel(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1,
        TextureFormat.R8G8B8A8UNorm or TextureFormat.R8G8B8A8Srgb or TextureFormat.B8G8R8A8UNorm or TextureFormat.B8G8R8A8Srgb => 4,
        TextureFormat.R16G16B16A16Float => 8,
        TextureFormat.R32G32B32A32Float => 16,
        TextureFormat.R11G11B10Float or TextureFormat.R16G16Float or TextureFormat.R32Float => 4,
        TextureFormat.D16Unorm => 2,
        TextureFormat.D32Float or TextureFormat.D24UnormS8Uint => 4,
        TextureFormat.D32FloatS8Uint => 8,
        _ => throw new NotSupportedException($"Texture format '{format}' does not support data uploads."),
    };
}
