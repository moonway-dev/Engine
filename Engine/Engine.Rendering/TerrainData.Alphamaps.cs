namespace Engine.Rendering;

public sealed partial class TerrainData
{
    public long ResidentWeightBytes => _layerWeights.ResidentBytes;
    public long CompressedWeightBytes => _layerWeights.PackedBytes;
    public int ResidentWeightBlocks => _layerWeights.ResidentBlocks;

    public void TrimWeightBlocks(int residentBlockLimit)
    {
        if (residentBlockLimit < 1)
            throw new ArgumentOutOfRangeException(nameof(residentBlockLimit));
        _layerWeights.ResidentBlockLimit = residentBlockLimit;
        _layerWeights.Trim();
    }

    public void ResizeAlphamaps(int width, int depth)
    {
        ValidateDimensions(width, depth);
        if ((long)width * depth * WeightLayerCount > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (width == AlphamapWidth && depth == AlphamapDepth)
            return;
        TerrainWeightStorage weights = new(width, depth, WeightLayerCount);
        int[] active = _layerWeights.ActiveLayers();
        if (active.Length > 1)
            for (int z = 0; z < depth; z++)
            {
                float sourceZ = (float)z / (depth - 1) * (AlphamapDepth - 1);
                int z0 = (int)sourceZ, z1 = Math.Min(z0 + 1, AlphamapDepth - 1);
                float tz = sourceZ - z0;
                for (int x = 0; x < width; x++)
                {
                    float sourceX = (float)x / (width - 1) * (AlphamapWidth - 1);
                    int x0 = (int)sourceX, x1 = Math.Min(x0 + 1, AlphamapWidth - 1);
                    float tx = sourceX - x0;
                    int destination = (z * width + x) * WeightLayerCount;
                    foreach (int layer in active)
                    {
                        float top = float.Lerp(_layerWeights[(z0 * AlphamapWidth + x0) * WeightLayerCount + layer],
                            _layerWeights[(z0 * AlphamapWidth + x1) * WeightLayerCount + layer], tx);
                        float bottom = float.Lerp(_layerWeights[(z1 * AlphamapWidth + x0) * WeightLayerCount + layer],
                            _layerWeights[(z1 * AlphamapWidth + x1) * WeightLayerCount + layer], tx);
                        weights[destination + layer] = float.Lerp(top, bottom, tz);
                    }
                }
            }
        _filePath = null;
        _layerWeights = weights;
        AlphamapWidth = width;
        AlphamapDepth = depth;
        _layerWeights.Trim();
        MarkRegionDirty(0, 0, width - 1, depth - 1);
    }

    internal Dictionary<int, int[]> GetWeightBlockGroups() => _layerWeights.GetBlockGroups();

    internal void CopyQuantizedAlphamaps(int x, int z, int width, int depth, int firstLayer, byte[] pixels) =>
        _layerWeights.CopyQuantized(x, z, width, depth, firstLayer, pixels);

    public float SampleLayerWeight(float u, float v, int layer)
    {
        ValidateLayer(layer);
        if (!float.IsFinite(u) || !float.IsFinite(v))
            throw new ArgumentOutOfRangeException(nameof(u));
        float x = Math.Clamp(u, 0f, 1f) * (AlphamapWidth - 1);
        float z = Math.Clamp(v, 0f, 1f) * (AlphamapDepth - 1);
        int x0 = (int)x;
        int z0 = (int)z;
        int x1 = Math.Min(x0 + 1, AlphamapWidth - 1);
        int z1 = Math.Min(z0 + 1, AlphamapDepth - 1);
        float top = float.Lerp(GetLayerWeight(x0, z0, layer), GetLayerWeight(x1, z0, layer), x - x0);
        float bottom = float.Lerp(GetLayerWeight(x0, z1, layer), GetLayerWeight(x1, z1, layer), x - x0);
        return float.Lerp(top, bottom, z - z0);
    }

    private void ValidateAlphamapSample(int x, int z)
    {
        if ((uint)x >= (uint)AlphamapWidth || (uint)z >= (uint)AlphamapDepth)
            throw new ArgumentOutOfRangeException(nameof(x));
    }

    private void ValidateAlphamapRegion(int x, int z, int width, int depth)
    {
        if (width <= 0 || depth <= 0 || x < 0 || z < 0 || (long)x + width > AlphamapWidth || (long)z + depth > AlphamapDepth)
            throw new ArgumentOutOfRangeException(nameof(width), "The region must be inside the terrain alphamap.");
    }
}
