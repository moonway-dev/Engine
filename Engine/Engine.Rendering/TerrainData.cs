namespace Engine.Rendering;

public readonly record struct TerrainDirtyRegion(int MinX, int MinZ, int MaxX, int MaxZ, long Revision);

public sealed class TerrainData
{
    private const uint Magic = 0x4E525254;
    private const int Version = 3;
    public const int LayerCount = 4;
    private const int MaximumSamples = 268_435_456;
    private readonly Dictionary<int, long[,]> _chunkRevisions = [];
    private readonly Dictionary<int, long[,]> _heightChunkRevisions = [];
    private readonly Dictionary<int, long[,]> _paintChunkRevisions = [];
    private readonly List<TerrainDirtyRegion> _dirtyRegions = [];
    private float[] _heights;
    private float[] _layerWeights;
    private long _revision;
    private long _heightRevision;
    private long _paintRevision;

    public TerrainData(int width, int depth)
    {
        ValidateDimensions(width, depth);
        Width = width;
        Depth = depth;
        _heights = new float[checked(width * depth)];
        _layerWeights = new float[checked(_heights.Length * LayerCount)];
        for (int i = 0; i < _heights.Length; i++)
            _layerWeights[i * LayerCount] = 1f;
    }

    public int Width { get; private set; }
    public int Depth { get; private set; }
    public long Revision => _revision;
    public IReadOnlyList<TerrainDirtyRegion> DirtyRegions => _dirtyRegions;

    public float GetHeight(int x, int z)
    {
        ValidateSample(x, z);
        return _heights[z * Width + x];
    }

    public float[,] GetHeights(int xBase, int zBase, int width, int depth)
    {
        ValidateRegion(xBase, zBase, width, depth);
        float[,] heights = new float[depth, width];
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
                heights[z, x] = _heights[(zBase + z) * Width + xBase + x];
        return heights;
    }

    public void SetHeights(int xBase, int zBase, float[,] heights)
    {
        ArgumentNullException.ThrowIfNull(heights);
        int depth = heights.GetLength(0);
        int width = heights.GetLength(1);
        ValidateRegion(xBase, zBase, width, depth);
        foreach (float height in heights)
            if (!float.IsFinite(height))
                throw new ArgumentOutOfRangeException(nameof(heights));
        int minX = Width;
        int minZ = Depth;
        int maxX = -1;
        int maxZ = -1;
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                int index = (zBase + z) * Width + xBase + x;
                if (_heights[index] == heights[z, x])
                    continue;
                _heights[index] = heights[z, x];
                minX = Math.Min(minX, xBase + x);
                minZ = Math.Min(minZ, zBase + z);
                maxX = Math.Max(maxX, xBase + x);
                maxZ = Math.Max(maxZ, zBase + z);
            }
        if (maxX >= minX)
            MarkRegionDirty(minX, minZ, maxX, maxZ, heightChanged: true);
    }

    public float[,,] GetAlphamaps(int xBase, int zBase, int width, int depth)
    {
        ValidateRegion(xBase, zBase, width, depth);
        float[,,] weights = new float[depth, width, LayerCount];
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
                for (int layer = 0; layer < LayerCount; layer++)
                    weights[z, x, layer] = _layerWeights[((zBase + z) * Width + xBase + x) * LayerCount + layer];
        return weights;
    }

    public void SetAlphamaps(int xBase, int zBase, float[,,] weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        int depth = weights.GetLength(0);
        int width = weights.GetLength(1);
        ValidateRegion(xBase, zBase, width, depth);
        if (weights.GetLength(2) != LayerCount)
            throw new ArgumentException($"Expected {LayerCount} terrain layers.", nameof(weights));
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                float total = 0f;
                for (int layer = 0; layer < LayerCount; layer++)
                {
                    float weight = weights[z, x, layer];
                    if (!float.IsFinite(weight) || weight < 0f || weight > 1f)
                        throw new ArgumentOutOfRangeException(nameof(weights));
                    total += weight;
                }
                if (MathF.Abs(total - 1f) > 0.0001f)
                    throw new ArgumentException("Layer weights must sum to one.", nameof(weights));
            }
        int minX = Width;
        int minZ = Depth;
        int maxX = -1;
        int maxZ = -1;
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                int start = ((zBase + z) * Width + xBase + x) * LayerCount;
                bool changed = false;
                for (int layer = 0; layer < LayerCount; layer++)
                {
                    changed |= _layerWeights[start + layer] != weights[z, x, layer];
                    _layerWeights[start + layer] = weights[z, x, layer];
                }
                if (!changed)
                    continue;
                minX = Math.Min(minX, xBase + x);
                minZ = Math.Min(minZ, zBase + z);
                maxX = Math.Max(maxX, xBase + x);
                maxZ = Math.Max(maxZ, zBase + z);
            }
        if (maxX >= minX)
            MarkRegionDirty(minX, minZ, maxX, maxZ);
    }

    private void ValidateRegion(int xBase, int zBase, int width, int depth)
    {
        if (width <= 0 || depth <= 0 || xBase < 0 || zBase < 0
            || (long)xBase + width > Width || (long)zBase + depth > Depth)
            throw new ArgumentOutOfRangeException(nameof(width), "The region must be inside the terrain heightmap.");
    }

    public float GetPaint(int x, int z)
    {
        return GetLayerWeight(x, z, 1);
    }

    public void SetPaint(int x, int z, float value)
    {
        SetLayerWeight(x, z, 1, value);
    }

    public float GetLayerWeight(int x, int z, int layer)
    {
        ValidateSample(x, z);
        ValidateLayer(layer);
        return _layerWeights[(z * Width + x) * LayerCount + layer];
    }

    public (float Layer0, float Layer1, float Layer2, float Layer3) GetLayerWeights(int x, int z)
    {
        ValidateSample(x, z);
        int start = (z * Width + x) * LayerCount;
        return (_layerWeights[start], _layerWeights[start + 1], _layerWeights[start + 2], _layerWeights[start + 3]);
    }

    public void SetLayerWeights(int x, int z, (float Layer0, float Layer1, float Layer2, float Layer3) weights)
    {
        ValidateSample(x, z);
        ReadOnlySpan<float> values = [weights.Layer0, weights.Layer1, weights.Layer2, weights.Layer3];
        float total = 0f;
        foreach (float weight in values)
        {
            if (!float.IsFinite(weight) || weight < 0f || weight > 1f)
                throw new ArgumentOutOfRangeException(nameof(weights));
            total += weight;
        }
        if (MathF.Abs(total - 1f) > 0.0001f)
            throw new ArgumentException("Layer weights must sum to one.", nameof(weights));
        int start = (z * Width + x) * LayerCount;
        if (_layerWeights.AsSpan(start, LayerCount).SequenceEqual(values))
            return;
        values.CopyTo(_layerWeights.AsSpan(start, LayerCount));
        MarkSampleDirty(x, z);
    }

    public void SetLayerWeight(int x, int z, int layer, float value)
    {
        ValidateSample(x, z);
        ValidateLayer(layer);
        if (!float.IsFinite(value) || value < 0f || value > 1f)
            throw new ArgumentOutOfRangeException(nameof(value));
        int start = (z * Width + x) * LayerCount;
        float old = _layerWeights[start + layer];
        if (old == value)
            return;
        float otherTotal = 1f - old;
        float remainder = 1f - value;
        if (otherTotal > 0f)
        {
            float scale = remainder / otherTotal;
            for (int i = 0; i < LayerCount; i++)
                if (i != layer)
                    _layerWeights[start + i] *= scale;
        }
        else
        {
            for (int i = 0; i < LayerCount; i++)
                _layerWeights[start + i] = 0f;
            _layerWeights[start + (layer == 0 ? 1 : 0)] = remainder;
        }
        _layerWeights[start + layer] = value;
        MarkSampleDirty(x, z);
    }

    public void SetHeight(int x, int z, float height)
    {
        ValidateSample(x, z);
        if (!float.IsFinite(height))
            throw new ArgumentOutOfRangeException(nameof(height));
        int index = z * Width + x;
        if (_heights[index] == height)
            return;
        _heights[index] = height;
        MarkSampleDirty(x, z, heightChanged: true);
    }

    private void MarkSampleDirty(int x, int z, bool heightChanged = false) => MarkRegionDirty(x, z, x, z, heightChanged);

    private void MarkRegionDirty(int minX, int minZ, int maxX, int maxZ, bool heightChanged = false)
    {
        long revision = ++_revision;
        long heightRevision = heightChanged ? ++_heightRevision : _heightRevision;
        if (_dirtyRegions.Count == 0)
            _dirtyRegions.Add(new TerrainDirtyRegion(minX, minZ, maxX, maxZ, revision));
        else
        {
            TerrainDirtyRegion dirty = _dirtyRegions[0];
            _dirtyRegions[0] = new TerrainDirtyRegion(Math.Min(dirty.MinX, minX), Math.Min(dirty.MinZ, minZ), Math.Max(dirty.MaxX, maxX), Math.Max(dirty.MaxZ, maxZ), revision);
        }
        foreach ((int resolution, long[,] revisions) in _chunkRevisions)
            MarkAffectedChunks(revisions, resolution, minX, minZ, maxX, maxZ, revision);
        if (heightChanged)
            foreach ((int resolution, long[,] revisions) in _heightChunkRevisions)
                MarkAffectedChunks(revisions, resolution, minX, minZ, maxX, maxZ, heightRevision);
        else
        {
            long paintRevision = ++_paintRevision;
            foreach ((int resolution, long[,] revisions) in _paintChunkRevisions)
                MarkAffectedChunks(revisions, resolution, minX, minZ, maxX, maxZ, paintRevision);
        }
    }

    public float SampleHeight(float u, float v)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v))
            throw new ArgumentOutOfRangeException(!float.IsFinite(u) ? nameof(u) : nameof(v));
        float sampleX = Math.Clamp(u, 0f, 1f) * (Width - 1);
        float sampleZ = Math.Clamp(v, 0f, 1f) * (Depth - 1);
        int x0 = (int)sampleX;
        int z0 = (int)sampleZ;
        int x1 = Math.Min(x0 + 1, Width - 1);
        int z1 = Math.Min(z0 + 1, Depth - 1);
        float tx = sampleX - x0;
        float tz = sampleZ - z0;
        float top = float.Lerp(GetHeight(x0, z0), GetHeight(x1, z0), tx);
        float bottom = float.Lerp(GetHeight(x0, z1), GetHeight(x1, z1), tx);
        return float.Lerp(top, bottom, tz);
    }

    public long GetChunkRevision(int chunkX, int chunkZ, int chunkResolution)
    {
        if (chunkResolution <= 0)
            throw new ArgumentOutOfRangeException(nameof(chunkResolution));
        int chunksX = GetChunkCount(Width, chunkResolution);
        int chunksZ = GetChunkCount(Depth, chunkResolution);
        if ((uint)chunkX >= (uint)chunksX || (uint)chunkZ >= (uint)chunksZ)
            throw new ArgumentOutOfRangeException(chunkX < 0 || chunkX >= chunksX ? nameof(chunkX) : nameof(chunkZ));
        if (!_chunkRevisions.TryGetValue(chunkResolution, out long[,]? revisions))
        {
            revisions = new long[chunksX, chunksZ];
            if (_revision != 0)
                for (int z = 0; z < chunksZ; z++)
                    for (int x = 0; x < chunksX; x++)
                        revisions[x, z] = _revision;
            _chunkRevisions.Add(chunkResolution, revisions);
        }
        return revisions[chunkX, chunkZ];
    }

    public long GetHeightChunkRevision(int chunkX, int chunkZ, int chunkResolution)
    {
        if (chunkResolution <= 0)
            throw new ArgumentOutOfRangeException(nameof(chunkResolution));
        int chunksX = GetChunkCount(Width, chunkResolution);
        int chunksZ = GetChunkCount(Depth, chunkResolution);
        if ((uint)chunkX >= (uint)chunksX || (uint)chunkZ >= (uint)chunksZ)
            throw new ArgumentOutOfRangeException(chunkX < 0 || chunkX >= chunksX ? nameof(chunkX) : nameof(chunkZ));
        if (!_heightChunkRevisions.TryGetValue(chunkResolution, out long[,]? revisions))
        {
            revisions = new long[chunksX, chunksZ];
            if (_heightRevision != 0)
                for (int z = 0; z < chunksZ; z++)
                    for (int x = 0; x < chunksX; x++)
                        revisions[x, z] = _heightRevision;
            _heightChunkRevisions.Add(chunkResolution, revisions);
        }
        return revisions[chunkX, chunkZ];
    }

    public long GetPaintChunkRevision(int chunkX, int chunkZ, int chunkResolution)
    {
        if (chunkResolution <= 0)
            throw new ArgumentOutOfRangeException(nameof(chunkResolution));
        int chunksX = GetChunkCount(Width, chunkResolution);
        int chunksZ = GetChunkCount(Depth, chunkResolution);
        if ((uint)chunkX >= (uint)chunksX || (uint)chunkZ >= (uint)chunksZ)
            throw new ArgumentOutOfRangeException(chunkX < 0 || chunkX >= chunksX ? nameof(chunkX) : nameof(chunkZ));
        if (!_paintChunkRevisions.TryGetValue(chunkResolution, out long[,]? revisions))
        {
            revisions = new long[chunksX, chunksZ];
            if (_paintRevision != 0)
                for (int z = 0; z < chunksZ; z++)
                    for (int x = 0; x < chunksX; x++)
                        revisions[x, z] = _paintRevision;
            _paintChunkRevisions.Add(chunkResolution, revisions);
        }
        return revisions[chunkX, chunkZ];
    }

    public void ClearDirtyRegions() => _dirtyRegions.Clear();

    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            throw new ArgumentException("The stream must be writable.", nameof(stream));
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(Width);
        writer.Write(Depth);
        foreach (float height in _heights)
            writer.Write(height);
        foreach (float weight in _layerWeights)
            writer.Write(weight);
    }

    public void Load(Stream stream)
    {
        TerrainData loaded = FromStream(stream);
        Width = loaded.Width;
        Depth = loaded.Depth;
        _heights = loaded._heights;
        _layerWeights = loaded._layerWeights;
        _revision++;
        _heightRevision++;
        _paintRevision++;
        _chunkRevisions.Clear();
        _heightChunkRevisions.Clear();
        _paintChunkRevisions.Clear();
        _dirtyRegions.Clear();
        _dirtyRegions.Add(new TerrainDirtyRegion(0, 0, Width - 1, Depth - 1, _revision));
    }

    public static TerrainData FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("The stream must be readable.", nameof(stream));
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic)
            throw new InvalidDataException("Invalid terrain data header.");
        int version = reader.ReadInt32();
        if (version is < 1 or > Version)
            throw new InvalidDataException("Unsupported terrain data version.");
        int width = reader.ReadInt32();
        int depth = reader.ReadInt32();
        ValidateDimensions(width, depth);
        var data = new TerrainData(width, depth);
        for (int i = 0; i < data._heights.Length; i++)
        {
            float height = reader.ReadSingle();
            if (!float.IsFinite(height))
                throw new InvalidDataException("Terrain data contains a non-finite height.");
            data._heights[i] = height;
        }
        if (version == 2)
        {
            for (int i = 0; i < data._heights.Length; i++)
            {
                float paint = reader.ReadSingle();
                if (!float.IsFinite(paint) || paint < 0f || paint > 1f)
                    throw new InvalidDataException("Terrain data contains an invalid paint weight.");
                data._layerWeights[i * LayerCount] = 1f - paint;
                data._layerWeights[i * LayerCount + 1] = paint;
            }
        }
        else if (version >= 3)
        {
            for (int i = 0; i < data._heights.Length; i++)
            {
                float total = 0f;
                int start = i * LayerCount;
                for (int layer = 0; layer < LayerCount; layer++)
                {
                    float weight = reader.ReadSingle();
                    if (!float.IsFinite(weight) || weight < 0f || weight > 1f)
                        throw new InvalidDataException("Terrain data contains an invalid layer weight.");
                    data._layerWeights[start + layer] = weight;
                    total += weight;
                }
                if (MathF.Abs(total - 1f) > 0.0001f)
                    throw new InvalidDataException("Terrain data contains non-normalized layer weights.");
            }
        }
        return data;
    }

    private void ValidateSample(int x, int z)
    {
        if ((uint)x >= (uint)Width || (uint)z >= (uint)Depth)
            throw new ArgumentOutOfRangeException(x < 0 || x >= Width ? nameof(x) : nameof(z));
    }

    private static void ValidateLayer(int layer)
    {
        if ((uint)layer >= LayerCount)
            throw new ArgumentOutOfRangeException(nameof(layer));
    }

    private static void ValidateDimensions(int width, int depth)
    {
        if (width < 2 || depth < 2 || (long)width * depth > MaximumSamples)
            throw new ArgumentOutOfRangeException(width < 2 || (long)width * depth > MaximumSamples ? nameof(width) : nameof(depth));
    }

    private static int GetChunkCount(int samples, int resolution) => Math.Max(1, (samples - 1 + resolution - 1) / resolution);

    private static void MarkAffectedChunks(long[,] revisions, int resolution, int sampleMinX, int sampleMinZ, int sampleMaxX, int sampleMaxZ, long revision)
    {
        int chunksX = revisions.GetLength(0);
        int chunksZ = revisions.GetLength(1);
        int minX = Math.Max(0, (sampleMinX - 1) / resolution);
        int minZ = Math.Max(0, (sampleMinZ - 1) / resolution);
        int maxX = Math.Min(chunksX - 1, (sampleMaxX + 1) / resolution);
        int maxZ = Math.Min(chunksZ - 1, (sampleMaxZ + 1) / resolution);
        for (int chunkZ = minZ; chunkZ <= maxZ; chunkZ++)
            for (int chunkX = minX; chunkX <= maxX; chunkX++)
                revisions[chunkX, chunkZ] = revision;
    }
}
