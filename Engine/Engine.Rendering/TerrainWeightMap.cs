using Engine.RHI;
using Engine.Mathematics;

namespace Engine.Rendering;

internal sealed class TerrainWeightMap : IDisposable
{
    private readonly IDevice _device;
    private readonly TerrainData _data;
    private readonly ITexture _texture;
    private int _width;
    private int _depth;
    private long _revision = -1;

    public TerrainWeightMap(IDevice device, TerrainData data, int resolution, bool compact = false)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(data);
        if (resolution < 2)
            throw new ArgumentOutOfRangeException(nameof(resolution));
        _device = device;
        _data = data;
        _width = data.AlphamapWidth;
        _depth = data.AlphamapDepth;
        Resolution = resolution;
        LayerCount = data.WeightLayerCount;
        if (compact && TerrainWeightAtlas.TryCreate(device, data, resolution) is { } atlas)
        {
            _texture = atlas.Texture;
            IsCompact = true;
            _revision = data.PaintRevision;
            return;
        }
        _texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(resolution, resolution),
            Dimension = TextureDimension.Texture2DArray,
            ArrayLayers = checked((uint)((LayerCount + 3) / 4)),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
    }

    public int Resolution { get; }
    public int LayerCount { get; }
    public ITexture Texture => _texture;
    public bool IsCompact { get; }
    public bool RequiresReplacement => IsCompact && _revision != _data.PaintRevision;

    public void Update()
    {
        if (IsCompact)
            return;
        if (_data.WeightLayerCount != LayerCount)
            throw new InvalidOperationException("The terrain layout changed; recreate the weight map.");
        if (_data.AlphamapWidth != _width || _data.AlphamapDepth != _depth)
        {
            _width = _data.AlphamapWidth;
            _depth = _data.AlphamapDepth;
            _revision = -1;
        }
        TerrainDirtyRegion? dirty = _data.GetPaintDirtyRegionSince(_revision);
        if (dirty is not { } region)
            return;
        int minX = Math.Max(0, (int)Math.Floor((double)(region.MinX - 1) * (Resolution - 1) / (_data.AlphamapWidth - 1)));
        int minY = Math.Max(0, (int)Math.Floor((double)(region.MinZ - 1) * (Resolution - 1) / (_data.AlphamapDepth - 1)));
        int maxX = Math.Min(Resolution - 1, (int)Math.Ceiling((double)(region.MaxX + 1) * (Resolution - 1) / (_data.AlphamapWidth - 1)));
        int maxY = Math.Min(Resolution - 1, (int)Math.Ceiling((double)(region.MaxZ + 1) * (Resolution - 1) / (_data.AlphamapDepth - 1)));
        int width = maxX - minX + 1;
        int height = maxY - minY + 1;
        byte[] pixels = new byte[checked(width * height * 4)];
        if (_width == Resolution && _depth == Resolution)
        {
            for (int group = 0; group < (LayerCount + 3) / 4; group++)
            {
                Array.Clear(pixels);
                _data.CopyQuantizedAlphamaps(minX, minY, width, height, group * 4, pixels);
                _device.UploadTextureRegion(_texture, 0, (uint)group, (uint)minX, (uint)minY, (uint)width, (uint)height, pixels);
            }
            _revision = region.Revision;
            return;
        }
        int startX = (int)((long)minX * (_data.AlphamapWidth - 1) / (Resolution - 1));
        int startZ = (int)((long)minY * (_data.AlphamapDepth - 1) / (Resolution - 1));
        int endX = Math.Min(_data.AlphamapWidth - 1, (int)((long)maxX * (_data.AlphamapWidth - 1) / (Resolution - 1)) + 1);
        int endZ = Math.Min(_data.AlphamapDepth - 1, (int)((long)maxY * (_data.AlphamapDepth - 1) / (Resolution - 1)) + 1);
        float[,,] weights = _data.GetAlphamaps(startX, startZ, endX - startX + 1, endZ - startZ + 1);
        for (int group = 0; group < (LayerCount + 3) / 4; group++)
        {
            Array.Clear(pixels);
            for (int y = 0; y < height; y++)
            {
                double sourceY = (double)(minY + y) * (_data.AlphamapDepth - 1) / (Resolution - 1);
                int y0 = (int)sourceY;
                int y1 = Math.Min(y0 + 1, _data.AlphamapDepth - 1);
                float fy = (float)(sourceY - y0);
                for (int x = 0; x < width; x++)
                {
                    double sourceX = (double)(minX + x) * (_data.AlphamapWidth - 1) / (Resolution - 1);
                    int x0 = (int)sourceX;
                    int x1 = Math.Min(x0 + 1, _data.AlphamapWidth - 1);
                    float fx = (float)(sourceX - x0);
                    for (int channel = 0; channel < 4; channel++)
                    {
                        int layer = group * 4 + channel;
                        if (layer >= LayerCount)
                            break;
                        float top = float.Lerp(weights[y0 - startZ, x0 - startX, layer], weights[y0 - startZ, x1 - startX, layer], fx);
                        float bottom = float.Lerp(weights[y1 - startZ, x0 - startX, layer], weights[y1 - startZ, x1 - startX, layer], fx);
                        pixels[(y * width + x) * 4 + channel] = (byte)Math.Clamp((int)MathF.Round(float.Lerp(top, bottom, fy) * 255f), 0, 255);
                    }
                }
            }
            _device.UploadTextureRegion(_texture, 0, (uint)group, (uint)minX, (uint)minY, (uint)width, (uint)height, pixels);
        }
        _revision = region.Revision;
    }

    public void Dispose() => _texture.Dispose();
}
