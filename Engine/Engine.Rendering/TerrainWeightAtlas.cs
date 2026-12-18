using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

internal sealed class TerrainWeightAtlas : IDisposable
{
    private const int Block = TerrainWeightStorage.BlockSize;
    private const int Extent = 1024;
    private const int BlocksPerRow = Extent / Block;
    public ITexture Texture { get; }

    private TerrainWeightAtlas(ITexture texture) => Texture = texture;

    public static TerrainWeightAtlas? TryCreate(IDevice device, TerrainData data, int resolution)
    {
        if (data.AlphamapWidth != resolution || data.AlphamapDepth != resolution || resolution < Block || data.WeightLayerCount <= 4)
            return null;
        int columns = (resolution + Block - 1) / Block;
        int groups = (data.WeightLayerCount + 3) / 4;
        long entries = (long)columns * columns * groups;
        if (entries > Extent * 1024)
            return null;
        int metadataRows = ((int)entries + Extent - 1) / Extent;
        Dictionary<int, int[]> blocks = data.GetWeightBlockGroups();
        int count = blocks.Values.Sum(blockGroups => blockGroups.Length);
        int height = metadataRows + ((count + BlocksPerRow - 1) / BlocksPerRow) * Block;
        if (height > 16384 || (long)Extent * height >= (long)resolution * resolution * groups)
            return null;
        byte[] pixels = new byte[checked(Extent * height * 4)];
        foreach ((int key, int[] active) in blocks)
            pixels[key * groups * 4 + 2] = 1;
        byte[] page = new byte[Block * Block * 4];
        int pageIndex = 0;
        foreach ((int key, int[] active) in blocks)
        foreach (int group in active)
        {
            int x = key % columns * Block, z = key / columns * Block;
            int width = Math.Min(Block, resolution - x), depth = Math.Min(Block, resolution - z);
            Array.Clear(page);
            data.CopyQuantizedAlphamaps(x, z, width, depth, group * 4, page);
            int targetX = pageIndex % BlocksPerRow * Block;
            int targetY = metadataRows + pageIndex / BlocksPerRow * Block;
            for (int row = 0; row < depth; row++)
                page.AsSpan(row * width * 4, width * 4).CopyTo(pixels.AsSpan(((targetY + row) * Extent + targetX) * 4));
            int meta = (key * groups + group) * 4;
            int reference = ++pageIndex;
            pixels[meta] = (byte)reference;
            pixels[meta + 1] = (byte)(reference >> 8);
        }
        ITexture texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(Extent, height), Dimension = TextureDimension.Texture2DArray, ArrayLayers = 1,
            Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        try
        {
            device.UploadTextureSubresources(texture, [new TextureSubresourceData { MipLevel = 0, ArrayLayer = 0, Data = pixels }]);
            return new TerrainWeightAtlas(texture);
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    public void Dispose() => Texture.Dispose();
}
