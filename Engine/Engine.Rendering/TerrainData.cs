namespace Engine.Rendering;

public readonly record struct TerrainDirtyRegion(int MinX, int MinZ, int MaxX, int MaxZ, long Revision);

public sealed partial class TerrainData
{
    private const uint Magic = 0x4E525254;
    private const int Version = 8;
    public const int LayerCount = 4;
    private const int MaximumSamples = 268_435_456;
    private readonly Dictionary<int, long[,]> _chunkRevisions = [];
    private readonly Dictionary<int, long[,]> _heightChunkRevisions = [];
    private readonly Dictionary<int, long[,]> _paintChunkRevisions = [];
    private readonly List<TerrainDirtyRegion> _dirtyRegions = [];
    private readonly Queue<TerrainDirtyRegion> _paintChanges = new();
    private const int PaintChangeHistoryLimit = 256;
    private float[] _heights;
    private TerrainWeightStorage _layerWeights;
    private long _revision;
    private long _heightRevision;
    private long _paintRevision;
    private long _savedRevision;
    public bool IsModified => _revision != _savedRevision;
    public void MarkModified()
    {
        _savedRevision = -1;
        _filePath = null;
    }

    public TerrainData(int width, int depth)
    {
        ValidateDimensions(width, depth);
        Width = width;
        Depth = depth;
        AlphamapWidth = width;
        AlphamapDepth = depth;
        _heights = new float[checked(width * depth)];
        _layerWeights = new TerrainWeightStorage(width, depth, WeightLayerCount);
    }

    public int WeightLayerCount { get; private set; } = LayerCount;
    public int Width { get; private set; }
    public int Depth { get; private set; }
    public int AlphamapWidth { get; private set; }
    public int AlphamapDepth { get; private set; }
    public long Revision => _revision;
    internal long PaintRevision => _paintRevision;
    public IReadOnlyList<TerrainDirtyRegion> DirtyRegions => _dirtyRegions;

    public void ResizeLayers(int count)
    {
        if (count < 4 || (long)(AlphamapWidth * AlphamapDepth) * count > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == WeightLayerCount)
            return;
        _filePath = null;
        _layerWeights.ResizeLayers(count);
        WeightLayerCount = count;
        MarkRegionDirty(0, 0, AlphamapWidth - 1, AlphamapDepth - 1);
    }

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
        ValidateAlphamapRegion(xBase, zBase, width, depth);
        float[,,] weights = new float[depth, width, WeightLayerCount];
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
                for (int layer = 0; layer < WeightLayerCount; layer++)
                    weights[z, x, layer] = _layerWeights[((zBase + z) * AlphamapWidth + xBase + x) * WeightLayerCount + layer];
        return weights;
    }

    public void SetAlphamaps(int xBase, int zBase, float[,,] weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        int depth = weights.GetLength(0);
        int width = weights.GetLength(1);
        ValidateAlphamapRegion(xBase, zBase, width, depth);
        if (weights.GetLength(2) != WeightLayerCount)
            throw new ArgumentException($"Expected {WeightLayerCount} terrain layers.", nameof(weights));
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                float total = 0f;
                for (int layer = 0; layer < WeightLayerCount; layer++)
                {
                    float weight = weights[z, x, layer];
                    if (!float.IsFinite(weight) || weight < 0f || weight > 1f)
                        throw new ArgumentOutOfRangeException(nameof(weights));
                    total += weight;
                }
                if (MathF.Abs(total - 1f) > 0.0001f)
                    throw new ArgumentException("Layer weights must sum to one.", nameof(weights));
            }
        int minX = AlphamapWidth;
        int minZ = AlphamapDepth;
        int maxX = -1;
        int maxZ = -1;
        for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                int start = ((zBase + z) * AlphamapWidth + xBase + x) * WeightLayerCount;
                bool changed = false;
                for (int layer = 0; layer < WeightLayerCount; layer++)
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
        ValidateAlphamapSample(x, z);
        ValidateLayer(layer);
        return _layerWeights[(z * AlphamapWidth + x) * WeightLayerCount + layer];
    }

    public (float Layer0, float Layer1, float Layer2, float Layer3) GetLayerWeights(int x, int z)
    {
        ValidateAlphamapSample(x, z);
        int start = (z * AlphamapWidth + x) * WeightLayerCount;
        return (_layerWeights[start], _layerWeights[start + 1], _layerWeights[start + 2], _layerWeights[start + 3]);
    }

    public void SetLayerWeights(int x, int z, (float Layer0, float Layer1, float Layer2, float Layer3) weights)
    {
        ValidateAlphamapSample(x, z);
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
        int start = (z * AlphamapWidth + x) * WeightLayerCount;
        bool equal = true;
        for (int layer = 0; layer < WeightLayerCount; layer++)
            equal &= _layerWeights[start + layer] == (layer < LayerCount ? values[layer] : 0f);
        if (equal)
            return;
        for (int layer = 0; layer < WeightLayerCount; layer++)
            _layerWeights[start + layer] = layer < LayerCount ? values[layer] : 0f;
        MarkSampleDirty(x, z);
    }

    public void SetLayerWeight(int x, int z, int layer, float value)
    {
        ValidateAlphamapSample(x, z);
        ValidateLayer(layer);
        if (!float.IsFinite(value) || value < 0f || value > 1f)
            throw new ArgumentOutOfRangeException(nameof(value));
        int start = (z * AlphamapWidth + x) * WeightLayerCount;
        float old = _layerWeights[start + layer];
        if (old == value)
            return;
        double otherTotal = 0;
        for (int i = 0; i < WeightLayerCount; i++)
            if (i != layer)
                otherTotal += _layerWeights[start + i];
        float remainder = 1f - value;
        if (otherTotal > 0)
        {
            for (int i = 0; i < WeightLayerCount; i++)
                if (i != layer)
                    _layerWeights[start + i] = (float)(_layerWeights[start + i] / otherTotal * remainder);
        }
        else
        {
            for (int i = 0; i < WeightLayerCount; i++)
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
        int paintMinX = minX, paintMinZ = minZ, paintMaxX = maxX, paintMaxZ = maxZ;
        if (!heightChanged)
        {
            minX = (int)Math.Floor((double)minX * (Width - 1) / (AlphamapWidth - 1));
            minZ = (int)Math.Floor((double)minZ * (Depth - 1) / (AlphamapDepth - 1));
            maxX = (int)Math.Ceiling((double)maxX * (Width - 1) / (AlphamapWidth - 1));
            maxZ = (int)Math.Ceiling((double)maxZ * (Depth - 1) / (AlphamapDepth - 1));
        }
        long revision = ++_revision;
        long heightRevision = heightChanged ? ++_heightRevision : _heightRevision;
        if (heightChanged)
        {
            TrackHeightPatch(minX, minZ, maxX, maxZ);
            TrackFoliageHeightChange(minX, minZ, maxX, maxZ);
        }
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
            _paintChanges.Enqueue(new TerrainDirtyRegion(paintMinX, paintMinZ, paintMaxX, paintMaxZ, paintRevision));
            if (_paintChanges.Count > PaintChangeHistoryLimit)
                _paintChanges.Dequeue();
            foreach ((int resolution, long[,] revisions) in _paintChunkRevisions)
                MarkAffectedChunks(revisions, resolution, minX, minZ, maxX, maxZ, paintRevision);
        }
    }

    internal TerrainDirtyRegion? GetPaintDirtyRegionSince(long revision)
    {
        if (revision < -1 || revision > _paintRevision)
            throw new ArgumentOutOfRangeException(nameof(revision));
        if (revision == _paintRevision)
            return null;
        if (revision < 0 || _paintChanges.Count == 0 || revision < _paintChanges.Peek().Revision - 1)
            return new TerrainDirtyRegion(0, 0, AlphamapWidth - 1, AlphamapDepth - 1, _paintRevision);
        int minX = AlphamapWidth, minZ = AlphamapDepth, maxX = -1, maxZ = -1;
        foreach (TerrainDirtyRegion change in _paintChanges)
        {
            if (change.Revision <= revision)
                continue;
            minX = Math.Min(minX, change.MinX);
            minZ = Math.Min(minZ, change.MinZ);
            maxX = Math.Max(maxX, change.MaxX);
            maxZ = Math.Max(maxZ, change.MaxZ);
        }
        return new TerrainDirtyRegion(minX, minZ, maxX, maxZ, _paintRevision);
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
        writer.Write(WeightLayerCount);
        writer.Write(AlphamapWidth);
        writer.Write(AlphamapDepth);
        if (BitConverter.IsLittleEndian)
            writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_heights.AsSpan()));
        else
            foreach (float height in _heights) writer.Write(height);
        _layerWeights.Save(writer);
        WriteFoliage(writer);
        writer.Flush();
        _savedRevision = _revision;
        _filePath = null;
    }

    public void Load(Stream stream)
    {
        TerrainData loaded = FromStream(stream);
        Width = loaded.Width;
        Depth = loaded.Depth;
        WeightLayerCount = loaded.WeightLayerCount;
        AlphamapWidth = loaded.AlphamapWidth;
        AlphamapDepth = loaded.AlphamapDepth;
        _heights = loaded._heights;
        _layerWeights = loaded._layerWeights;
        _foliagePrototypes = loaded._foliagePrototypes;
        _foliageBlocks = loaded._foliageBlocks;
        _foliageChanged = false;
        _foliageHeightRevisions.Clear();
        _filePath = loaded._filePath;
        _fileLength = loaded._fileLength;
        _fileWriteTime = loaded._fileWriteTime;
        _heightPatches.Clear();
        _revision++;
        _heightRevision++;
        _paintRevision++;
        _paintChanges.Clear();
        _paintChanges.Enqueue(new TerrainDirtyRegion(0, 0, AlphamapWidth - 1, AlphamapDepth - 1, _paintRevision));
        _chunkRevisions.Clear();
        _heightChunkRevisions.Clear();
        _paintChunkRevisions.Clear();
        _dirtyRegions.Clear();
        _dirtyRegions.Add(new TerrainDirtyRegion(0, 0, Width - 1, Depth - 1, _revision));
        _savedRevision = _revision;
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
        if (version >= 4)
            data.ResizeLayers(reader.ReadInt32());
        if (version >= 5)
        {
            int alphaWidth = reader.ReadInt32();
            int alphaDepth = reader.ReadInt32();
            ValidateDimensions(alphaWidth, alphaDepth);
            if ((long)alphaWidth * alphaDepth * data.WeightLayerCount > int.MaxValue)
                throw new InvalidDataException("Terrain alphamap exceeds the supported sample count.");
            data.AlphamapWidth = alphaWidth;
            data.AlphamapDepth = alphaDepth;
            data._layerWeights = new TerrainWeightStorage(alphaWidth, alphaDepth, data.WeightLayerCount);
        }
        for (int i = 0; i < data._heights.Length; i++)
        {
            float height = reader.ReadSingle();
            if (!float.IsFinite(height))
                throw new InvalidDataException("Terrain data contains a non-finite height.");
            data._heights[i] = height;
        }
        if (version >= 6)
            data._layerWeights = TerrainWeightStorage.Load(reader, data.AlphamapWidth, data.AlphamapDepth, data.WeightLayerCount);
        else if (version == 2)
        {
            for (int i = 0; i < data._heights.Length; i++)
            {
                float paint = reader.ReadSingle();
                if (!float.IsFinite(paint) || paint < 0f || paint > 1f)
                    throw new InvalidDataException("Terrain data contains an invalid paint weight.");
                data._layerWeights[i * data.WeightLayerCount] = 1f - paint;
                data._layerWeights[i * data.WeightLayerCount + 1] = paint;
            }
        }
        else if (version >= 3)
        {
            for (int i = 0; i < data.AlphamapWidth * data.AlphamapDepth; i++)
            {
                float total = 0f;
                int start = i * data.WeightLayerCount;
                for (int layer = 0; layer < data.WeightLayerCount; layer++)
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
        if (version >= 8)
            data.ReadFoliage(reader);
        if (version >= 7)
        {
            data.ReadPatches(reader);
            if (stream is FileStream file && file.Position == file.Length)
                data.RememberFile(file.Name);
        }
        data._layerWeights.ClearChanges();
        data._savedRevision = data._revision;
        return data;
    }

    private void ValidateSample(int x, int z)
    {
        if ((uint)x >= (uint)Width || (uint)z >= (uint)Depth)
            throw new ArgumentOutOfRangeException(x < 0 || x >= Width ? nameof(x) : nameof(z));
    }

    private void ValidateLayer(int layer)
    {
        if ((uint)layer >= WeightLayerCount)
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
