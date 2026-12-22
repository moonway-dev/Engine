using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public enum TerrainFoliageKind : byte { StaticMesh, Texture }

public sealed record TerrainFoliagePrototype(Guid Id, TerrainFoliageKind Kind, AssetReference Mesh = default,
    AssetReference Material = default, AssetReference Texture = default, float Width = 1f, float Height = 1f,
    float MinScale = 0.75f, float MaxScale = 1.25f, float RotationRange = 360f, float AlphaCutoff = 0.5f,
    float DrawDistance = 100f, int InstancesPerCell = 4, int Seed = 0)
{
    public AssetReference Source => Kind == TerrainFoliageKind.StaticMesh ? Mesh : Texture;
}

public sealed partial class TerrainData
{
    public const int FoliageBlockSize = 16;
    public const int MaxFoliagePrototypes = 128;
    public const int MaxFoliageInstancesPerCell = 16;
    private readonly record struct FoliageBlock(byte[] Density, long Revision);
    private Dictionary<Guid, TerrainFoliagePrototype> _foliagePrototypes = [];
    private Dictionary<(Guid Prototype, int X, int Z), FoliageBlock> _foliageBlocks = [];
    private readonly Dictionary<(int X, int Z), long> _foliageHeightRevisions = [];
    private bool _foliageChanged;

    public IReadOnlyCollection<TerrainFoliagePrototype> FoliagePrototypes => _foliagePrototypes.Values;
    public int FoliageWidth => FoliageResolution(Width);
    public int FoliageDepth => FoliageResolution(Depth);

    private static int FoliageResolution(int heightSamples) => Math.Clamp(heightSamples - 1, 32, 256) * 2;

    public TerrainFoliagePrototype? GetFoliagePrototype(Guid id) => _foliagePrototypes.GetValueOrDefault(id);

    public IEnumerable<AssetReference> GetFoliageAssetReferences() => _foliagePrototypes.Values
        .SelectMany(prototype => prototype.Kind == TerrainFoliageKind.StaticMesh
            ? new[] { prototype.Mesh, prototype.Material } : new[] { prototype.Texture })
        .Where(reference => !reference.IsEmpty).Distinct();

    public void SetFoliagePrototype(TerrainFoliagePrototype prototype)
    {
        ArgumentNullException.ThrowIfNull(prototype);
        if (!IsValidFoliagePrototype(prototype))
            throw new ArgumentException("Invalid terrain foliage prototype.", nameof(prototype));
        if (_foliagePrototypes.TryGetValue(prototype.Id, out TerrainFoliagePrototype? old))
        {
            if (old == prototype)
                return;
        }
        else if (_foliagePrototypes.Count >= MaxFoliagePrototypes)
            throw new InvalidOperationException("The terrain foliage prototype limit was reached.");
        _foliagePrototypes[prototype.Id] = prototype;
        MarkFoliageChanged();
    }

    public void RemoveFoliagePrototype(Guid id)
    {
        if (!_foliagePrototypes.Remove(id))
            return;
        foreach (var key in _foliageBlocks.Keys.Where(key => key.Prototype == id).ToArray())
            _foliageBlocks.Remove(key);
        MarkFoliageChanged();
    }

    public IEnumerable<(int X, int Z)> GetFoliageBlocks(Guid prototype)
    {
        foreach (var key in _foliageBlocks.Keys)
            if (key.Prototype == prototype)
                yield return (key.X, key.Z);
    }

    internal IEnumerable<(Guid Prototype, int X, int Z)> FoliageBlocks => _foliageBlocks.Keys;

    public byte[] GetFoliageDensityBlock(Guid prototype, int blockX, int blockZ)
    {
        ValidateFoliageBlock(blockX, blockZ);
        return _foliageBlocks.TryGetValue((prototype, blockX, blockZ), out FoliageBlock block)
            ? (byte[])block.Density.Clone() : new byte[FoliageBlockSize * FoliageBlockSize];
    }

    public void SetFoliageDensityBlock(Guid prototype, int blockX, int blockZ, ReadOnlySpan<byte> density)
    {
        ValidateFoliageBlock(blockX, blockZ);
        if (!_foliagePrototypes.ContainsKey(prototype))
            throw new ArgumentException("Unknown terrain foliage prototype.", nameof(prototype));
        if (!IsValidFoliageDensityBlock(blockX, blockZ, density))
            throw new ArgumentException("Invalid terrain foliage density block.", nameof(density));
        var key = (prototype, blockX, blockZ);
        bool exists = _foliageBlocks.TryGetValue(key, out FoliageBlock old);
        if (density.IndexOfAnyExcept((byte)0) < 0)
        {
            if (exists)
            {
                _foliageBlocks.Remove(key);
                MarkFoliageChanged();
            }
        }
        else if (!exists || !density.SequenceEqual(old.Density))
        {
            MarkFoliageChanged();
            _foliageBlocks[key] = new(density.ToArray(), _revision);
        }
    }

    internal ReadOnlySpan<byte> FoliageDensity(Guid prototype, int x, int z) =>
        _foliageBlocks.TryGetValue((prototype, x, z), out FoliageBlock block) ? block.Density : default;

    internal long FoliageDensityRevision(Guid prototype, int x, int z) =>
        _foliageBlocks.GetValueOrDefault((prototype, x, z)).Revision;

    internal long FoliageHeightRevision(int x, int z) => _foliageHeightRevisions.GetValueOrDefault((x, z));

    private void TrackFoliageHeightChange(int minX, int minZ, int maxX, int maxZ)
    {
        static int Block(int sample, int lastSample, int cells) =>
            Math.Clamp((int)((long)sample * cells / lastSample), 0, cells - 1) / FoliageBlockSize;
        int x0 = Block(minX - 1, Width - 1, FoliageWidth), x1 = Block(maxX + 1, Width - 1, FoliageWidth);
        int z0 = Block(minZ - 1, Depth - 1, FoliageDepth), z1 = Block(maxZ + 1, Depth - 1, FoliageDepth);
        for (int z = z0; z <= z1; z++)
        for (int x = x0; x <= x1; x++)
            _foliageHeightRevisions[(x, z)] = _heightRevision;
    }

    public float SampleTriangleHeight(float u, float v)
    {
        float x = Math.Clamp(u, 0f, 1f) * (Width - 1);
        float z = Math.Clamp(v, 0f, 1f) * (Depth - 1);
        int x0 = Math.Min((int)x, Width - 2), z0 = Math.Min((int)z, Depth - 2);
        float tx = x - x0, tz = z - z0;
        int index = z0 * Width + x0;
        float a = _heights[index], b = _heights[index + 1], c = _heights[index + Width], d = _heights[index + Width + 1];
        return tx + tz <= 1f ? a + (b - a) * tx + (c - a) * tz
            : d + (c - d) * (1f - tx) + (b - d) * (1f - tz);
    }

    public void AcceptFoliageRestore()
    {
        if (_heightPatches.Count != 0 || _layerWeights.HasChanges)
            return;
        _foliageChanged = false;
        _savedRevision = _revision;
    }

    private void MarkFoliageChanged()
    {
        _foliageChanged = true;
        _revision++;
    }

    private int FoliageBlockColumns => (FoliageWidth + FoliageBlockSize - 1) / FoliageBlockSize;
    private int FoliageBlockRows => (FoliageDepth + FoliageBlockSize - 1) / FoliageBlockSize;
    private bool ContainsFoliageBlock(int x, int z) => (uint)x < (uint)FoliageBlockColumns && (uint)z < (uint)FoliageBlockRows;

    private void ValidateFoliageBlock(int x, int z)
    {
        if (!ContainsFoliageBlock(x, z))
            throw new ArgumentOutOfRangeException((uint)x >= (uint)FoliageBlockColumns ? nameof(x) : nameof(z));
    }

    private bool IsValidFoliageDensityBlock(int blockX, int blockZ, ReadOnlySpan<byte> density)
    {
        if (density.Length != FoliageBlockSize * FoliageBlockSize)
            return false;
        int width = Math.Min(FoliageWidth - blockX * FoliageBlockSize, FoliageBlockSize);
        int depth = Math.Min(FoliageDepth - blockZ * FoliageBlockSize, FoliageBlockSize);
        if (width == FoliageBlockSize && depth == FoliageBlockSize)
            return true;
        for (int z = 0; z < FoliageBlockSize; z++)
        for (int x = 0; x < FoliageBlockSize; x++)
            if ((x >= width || z >= depth) && density[z * FoliageBlockSize + x] != 0)
                return false;
        return true;
    }

    private static bool IsValidFoliagePrototype(TerrainFoliagePrototype p) => p.Id != Guid.Empty
        && p.Kind is TerrainFoliageKind.StaticMesh or TerrainFoliageKind.Texture
        && (p.Mesh.Key?.Length ?? 0) <= 4096 && (p.Material.Key?.Length ?? 0) <= 4096 && (p.Texture.Key?.Length ?? 0) <= 4096
        && p.Width is >= 0.001f and <= 1000f && p.Height is >= 0.001f and <= 1000f
        && p.MinScale is >= 0.001f and <= 100f && p.MaxScale >= p.MinScale && p.MaxScale <= 100f
        && p.RotationRange is >= 0f and <= 360f && p.AlphaCutoff is >= 0f and <= 1f
        && p.DrawDistance is >= 0.01f and <= 1000000f && p.InstancesPerCell is >= 1 and <= MaxFoliageInstancesPerCell;

    private void WriteFoliage(BinaryWriter writer)
    {
        writer.Write(_foliagePrototypes.Count);
        foreach (TerrainFoliagePrototype p in _foliagePrototypes.Values)
        {
            writer.Write(p.Id.ToByteArray());
            writer.Write((byte)p.Kind);
            WriteFoliageReference(writer, p.Mesh);
            WriteFoliageReference(writer, p.Material);
            WriteFoliageReference(writer, p.Texture);
            writer.Write(p.Width);
            writer.Write(p.Height);
            writer.Write(p.MinScale);
            writer.Write(p.MaxScale);
            writer.Write(p.RotationRange);
            writer.Write(p.AlphaCutoff);
            writer.Write(p.DrawDistance);
            writer.Write(p.InstancesPerCell);
            writer.Write(p.Seed);
        }
        writer.Write(_foliageBlocks.Count);
        foreach (var (key, block) in _foliageBlocks.OrderBy(pair => pair.Key))
        {
            writer.Write(key.Prototype.ToByteArray());
            writer.Write(key.X);
            writer.Write(key.Z);
            writer.Write(block.Density);
        }
    }

    private void ReadFoliage(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxFoliagePrototypes)
            throw new InvalidDataException("Invalid terrain foliage prototype count.");
        Span<byte> id = stackalloc byte[16];
        for (int i = 0; i < count; i++)
        {
            reader.BaseStream.ReadExactly(id);
            TerrainFoliagePrototype p = new(new Guid(id), (TerrainFoliageKind)reader.ReadByte(), ReadFoliageReference(reader),
                ReadFoliageReference(reader), ReadFoliageReference(reader), reader.ReadSingle(), reader.ReadSingle(),
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                reader.ReadInt32(), reader.ReadInt32());
            if (!IsValidFoliagePrototype(p) || !_foliagePrototypes.TryAdd(p.Id, p))
                throw new InvalidDataException("Invalid terrain foliage prototype.");
        }
        int blocks = reader.ReadInt32();
        if (blocks < 0 || blocks > count * FoliageBlockColumns * FoliageBlockRows)
            throw new InvalidDataException("Invalid terrain foliage density block count.");
        for (int i = 0; i < blocks; i++)
        {
            reader.BaseStream.ReadExactly(id);
            Guid prototype = new(id);
            int x = reader.ReadInt32(), z = reader.ReadInt32();
            if (!_foliagePrototypes.ContainsKey(prototype) || !ContainsFoliageBlock(x, z))
                throw new InvalidDataException("Invalid terrain foliage density block coordinates.");
            byte[] density = reader.ReadBytes(FoliageBlockSize * FoliageBlockSize);
            if (!IsValidFoliageDensityBlock(x, z, density) || density.AsSpan().IndexOfAnyExcept((byte)0) < 0
                || !_foliageBlocks.TryAdd((prototype, x, z), new FoliageBlock(density, _revision)))
                throw new InvalidDataException("Invalid terrain foliage density block.");
        }
    }

    private static void WriteFoliageReference(BinaryWriter writer, AssetReference reference)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(reference.Key ?? string.Empty);
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static AssetReference ReadFoliageReference(BinaryReader reader)
    {
        int length = reader.ReadUInt16();
        if (length > 4096 * 3)
            throw new InvalidDataException("Invalid terrain foliage asset reference length.");
        if (length == 0)
            return default;
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        return new AssetReference(System.Text.Encoding.UTF8.GetString(bytes));
    }
}
