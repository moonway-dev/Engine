namespace Engine.RHI;

public static class TextureFormatLayout
{
    public static bool IsCompressed(this TextureFormat format) => format is TextureFormat.BC4Unorm or TextureFormat.BC5Unorm
        or TextureFormat.BC7Unorm or TextureFormat.BC7Srgb;

    public static uint BlockWidth(this TextureFormat format) => format.IsCompressed() ? 4u : 1u;

    public static uint BlockBytes(this TextureFormat format) => format switch
    {
        TextureFormat.BC4Unorm => 8,
        TextureFormat.BC5Unorm or TextureFormat.BC7Unorm or TextureFormat.BC7Srgb => 16,
        TextureFormat.R8Unorm => 1,
        TextureFormat.R16G16B16A16Float or TextureFormat.D32FloatS8Uint => 8,
        TextureFormat.R32G32B32A32Float => 16,
        TextureFormat.D16Unorm => 2,
        TextureFormat.R8G8B8A8UNorm or TextureFormat.R8G8B8A8Srgb or TextureFormat.B8G8R8A8UNorm
            or TextureFormat.B8G8R8A8Srgb or TextureFormat.R11G11B10Float or TextureFormat.R16G16Float
            or TextureFormat.R32Float or TextureFormat.D32Float or TextureFormat.D24UnormS8Uint => 4,
        _ => throw new NotSupportedException($"Unsupported texture format '{format}'."),
    };

    public static uint RowBytes(this TextureFormat format, uint width) => checked((width + format.BlockWidth() - 1) / format.BlockWidth() * format.BlockBytes());
    public static uint Rows(this TextureFormat format, uint height) => (height + format.BlockWidth() - 1) / format.BlockWidth();
    public static ulong SizeBytes(this TextureFormat format, uint width, uint height, uint depth = 1) => checked((ulong)format.RowBytes(width) * format.Rows(height) * depth);
}
