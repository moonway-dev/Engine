using Engine.Editor.Commands;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Editor;

internal sealed class TerrainFoliageStroke(TerrainFoliagePrototype prototype)
{
    private sealed class Tile(Terrain terrain, TerrainFoliagePrototype? original)
    {
        public Terrain Terrain { get; } = terrain;
        public TerrainData Data { get; } = terrain.Data!;
        public TerrainFoliagePrototype? Original { get; } = original;
        public Dictionary<(int X, int Z), byte[]> Before { get; } = [];
        public bool WasModified { get; } = terrain.Data!.IsModified;

        public void Apply(TerrainFoliagePrototype? value, Dictionary<(int X, int Z), byte[]> blocks, Guid id)
        {
            if (value is null)
            {
                Data.RemoveFoliagePrototype(id);
                return;
            }
            Data.SetFoliagePrototype(value);
            foreach (var ((x, z), density) in blocks)
                Data.SetFoliageDensityBlock(id, x, z, density);
        }
    }

    private readonly Dictionary<Terrain, Tile> _tiles = [];

    public void Stamp(Terrain terrain, Vector3 world, TerrainBrushMask mask, bool square, float brushRadius,
        float rotation, float signedStrength)
    {
        TerrainData data = terrain.Data!;
        TerrainFoliagePrototype? existing = data.GetFoliagePrototype(prototype.Id);
        if (existing is null && (signedStrength <= 0f || data.FoliagePrototypes.Count >= TerrainData.MaxFoliagePrototypes)
            || terrain.SizeX <= 0f || terrain.SizeZ <= 0f)
            return;
        Matrix4x4 matrix = terrain.Transform.WorldMatrix;
        Vector3 local = Vector3.TransformPoint(world, matrix.Invert());
        float radius = MathF.Max(brushRadius, 0.01f);
        float scaleX = MathF.Max(Vector3.TransformDirection(Vector3.UnitX, matrix).Length, 1e-6f);
        float scaleZ = MathF.Max(Vector3.TransformDirection(Vector3.UnitZ, matrix).Length, 1e-6f);
        float extent = square ? radius * 1.414214f : radius;
        float sx = terrain.SizeX / data.FoliageWidth, sz = terrain.SizeZ / data.FoliageDepth;
        int minX = Math.Clamp((int)MathF.Floor((local.X - extent / scaleX) / sx), 0, data.FoliageWidth - 1);
        int minZ = Math.Clamp((int)MathF.Floor((local.Z - extent / scaleZ) / sz), 0, data.FoliageDepth - 1);
        int maxX = Math.Clamp((int)MathF.Floor((local.X + extent / scaleX) / sx), 0, data.FoliageWidth - 1);
        int maxZ = Math.Clamp((int)MathF.Floor((local.Z + extent / scaleZ) / sz), 0, data.FoliageDepth - 1);
        (float sine, float cosine) = MathF.SinCos(rotation * (MathF.PI / 180f));
        const int blockSize = TerrainData.FoliageBlockSize;
        _tiles.TryGetValue(terrain, out Tile? tile);
        Span<byte> next = stackalloc byte[blockSize * blockSize];
        for (int bz = minZ / blockSize; bz <= maxZ / blockSize; bz++)
        for (int bx = minX / blockSize; bx <= maxX / blockSize; bx++)
        {
            byte[] before = data.GetFoliageDensityBlock(prototype.Id, bx, bz);
            before.AsSpan().CopyTo(next);
            for (int z = Math.Max(minZ, bz * blockSize); z <= maxZ && z < (bz + 1) * blockSize; z++)
            for (int x = Math.Max(minX, bx * blockSize); x <= maxX && x < (bx + 1) * blockSize; x++)
            {
                float cx = (x + 0.5f) * sx, cz = (z + 0.5f) * sz;
                float dx = (cx - local.X) / MathF.Max(radius / scaleX, sx);
                float dz = (cz - local.Z) / MathF.Max(radius / scaleZ, sz);
                float u = (dx * cosine + dz * sine) * 0.5f + 0.5f;
                float v = (-dx * sine + dz * cosine) * 0.5f + 0.5f;
                int delta = (int)MathF.Round(mask.Sample(u, v) * signedStrength * byte.MaxValue);
                int index = (z - bz * blockSize) * blockSize + x - bx * blockSize;
                next[index] = (byte)Math.Clamp(before[index] + delta, 0, byte.MaxValue);
            }
            if (next.SequenceEqual(before))
                continue;
            if (tile is null)
            {
                tile = new Tile(terrain, existing);
                _tiles.Add(terrain, tile);
                terrain.IsEditing = true;
                if (existing is null)
                    data.SetFoliagePrototype(prototype);
            }
            tile.Before.TryAdd((bx, bz), before);
            data.SetFoliageDensityBlock(prototype.Id, bx, bz, next);
        }
    }

    public void Cancel()
    {
        foreach (Tile tile in _tiles.Values.Reverse())
        {
            tile.Apply(tile.Original, tile.Before, prototype.Id);
            if (!tile.WasModified)
                tile.Data.AcceptFoliageRestore();
            tile.Terrain.IsEditing = false;
        }
        _tiles.Clear();
    }

    public IEditorCommand? CreateCommand(Func<Terrain, string> resolvePath)
    {
        if (_tiles.Count == 0)
            return null;
        return new StrokeCommand(prototype.Id, _tiles.Values.Select(tile => new Change(tile, resolvePath(tile.Terrain),
            tile.Data.GetFoliagePrototype(prototype.Id)!, tile.Before.Keys.ToDictionary(key => key,
                key => tile.Data.GetFoliageDensityBlock(prototype.Id, key.X, key.Z)))).ToArray());
    }

    public void Finish()
    {
        foreach (Tile tile in _tiles.Values)
            tile.Terrain.IsEditing = false;
        _tiles.Clear();
    }

    private sealed record Change(Tile Tile, string Path, TerrainFoliagePrototype Prototype, Dictionary<(int X, int Z), byte[]> After);

    private sealed class StrokeCommand(Guid id, Change[] changes) : IEditorCommand
    {
        public string Name => "Terrain foliage stroke";
        public void Execute() => Apply(true);
        public void Undo() => Apply(false);

        private void Apply(bool forward)
        {
            IEnumerable<Change> order = forward ? changes : changes.Reverse();
            List<Change> applied = [];
            try
            {
                foreach (Change change in order)
                {
                    applied.Add(change);
                    Set(change, forward);
                }
            }
            catch
            {
                foreach (Change change in applied.AsEnumerable().Reverse())
                {
                    try { Set(change, !forward); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
                throw;
            }
        }

        private void Set(Change change, bool forward)
        {
            Tile tile = change.Tile;
            tile.Terrain.Data = tile.Data;
            tile.Apply(forward ? change.Prototype : tile.Original, forward ? change.After : tile.Before, id);
            tile.Data.SaveFile(change.Path);
        }
    }
}
