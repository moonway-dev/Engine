namespace Engine.Rendering;

public sealed partial class TerrainData
{
    public void ResizeAlphamaps(int width, int depth)
    {
        ValidateDimensions(width, depth);
        if ((long)width * depth * WeightLayerCount > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (width == AlphamapWidth && depth == AlphamapDepth)
            return;
        float[] weights = new float[checked(width * depth * WeightLayerCount)];
        void ResizeRow(int z)
        {
            float sourceZ = (float)z / (depth - 1) * (AlphamapDepth - 1);
            int z0 = (int)sourceZ;
            int z1 = Math.Min(z0 + 1, AlphamapDepth - 1);
            float tz = sourceZ - z0;
            for (int x = 0; x < width; x++)
            {
                float sourceX = (float)x / (width - 1) * (AlphamapWidth - 1);
                int x0 = (int)sourceX;
                int x1 = Math.Min(x0 + 1, AlphamapWidth - 1);
                float tx = sourceX - x0;
                int topLeft = (z0 * AlphamapWidth + x0) * WeightLayerCount;
                int topRight = (z0 * AlphamapWidth + x1) * WeightLayerCount;
                int bottomLeft = (z1 * AlphamapWidth + x0) * WeightLayerCount;
                int bottomRight = (z1 * AlphamapWidth + x1) * WeightLayerCount;
                int destination = (z * width + x) * WeightLayerCount;
                for (int layer = 0; layer < WeightLayerCount; layer++)
                {
                    float top = float.Lerp(_layerWeights[topLeft + layer], _layerWeights[topRight + layer], tx);
                    float bottom = float.Lerp(_layerWeights[bottomLeft + layer], _layerWeights[bottomRight + layer], tx);
                    weights[destination + layer] = float.Lerp(top, bottom, tz);
                }
            }
        }
        if ((long)width * depth >= 65536)
            Parallel.For(0, depth, ResizeRow);
        else
            for (int z = 0; z < depth; z++)
                ResizeRow(z);
        _layerWeights = weights;
        AlphamapWidth = width;
        AlphamapDepth = depth;
        MarkRegionDirty(0, 0, width - 1, depth - 1);
    }

    internal void CopyQuantizedAlphamaps(int x, int z, int width, int depth, int firstLayer, byte[] pixels)
    {
        float[] weights = _layerWeights;
        int layers = WeightLayerCount;
        int sourceWidth = AlphamapWidth;
        int channels = Math.Min(4, layers - firstLayer);
        void CopyRow(int row)
        {
            int source = ((z + row) * sourceWidth + x) * layers + firstLayer;
            int destination = row * width * 4;
            for (int column = 0; column < width; column++)
            {
                for (int channel = 0; channel < channels; channel++)
                    pixels[destination + channel] = (byte)Math.Clamp((int)MathF.Round(weights[source + channel] * 255f), 0, 255);
                source += layers;
                destination += 4;
            }
        }
        if ((long)width * depth >= 65536)
            Parallel.For(0, depth, CopyRow);
        else
            for (int row = 0; row < depth; row++)
                CopyRow(row);
    }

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
