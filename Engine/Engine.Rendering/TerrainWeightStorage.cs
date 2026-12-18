using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Engine.Rendering;

internal sealed class TerrainWeightStorage(int width, int depth, int layers)
{
    internal const int BlockSize = 64;
    private sealed class Block
    {
        public Dictionary<int, float[]>? Channels;
        public byte[]? Packed;
        public long Access;
    }

    private readonly Dictionary<int, Block> _blocks = [];
    private long _clock;
    private int Columns => (width + BlockSize - 1) / BlockSize;
    private int Rows => (depth + BlockSize - 1) / BlockSize;
    public int ResidentBlockLimit { get; set; } = 128;
    public int ResidentBlocks => _blocks.Values.Count(block => block.Channels is not null);
    public long ResidentBytes => _blocks.Values.Sum(block => block.Channels?.Values.Sum(values => (long)values.Length * sizeof(float)) ?? 0);
    public long PackedBytes => _blocks.Values.Sum(block => (long)(block.Packed?.Length ?? 0));

    public float this[int index]
    {
        get
        {
            int sample = index / layers, layer = index % layers;
            int x = sample % width, z = sample / width;
            int key = z / BlockSize * Columns + x / BlockSize;
            if (!_blocks.TryGetValue(key, out Block? block))
                return layer == 0 ? 1f : 0f;
            Dictionary<int, float[]> channels = Acquire(block);
            return channels.TryGetValue(layer, out float[]? values) ? values[(z % BlockSize) * BlockSize + x % BlockSize] : 0f;
        }
        set
        {
            int sample = index / layers, layer = index % layers;
            int x = sample % width, z = sample / width;
            int key = z / BlockSize * Columns + x / BlockSize;
            if (!_blocks.TryGetValue(key, out Block? block))
            {
                if (value == (layer == 0 ? 1f : 0f))
                    return;
                float[] initial = new float[BlockSize * BlockSize];
                Array.Fill(initial, 1f);
                block = new Block { Channels = new() { [0] = initial } };
                _blocks.Add(key, block);
            }
            Dictionary<int, float[]> channels = Acquire(block);
            if (!channels.TryGetValue(layer, out float[]? values))
            {
                if (value == 0f)
                    return;
                channels.Add(layer, values = new float[BlockSize * BlockSize]);
            }
            values[(z % BlockSize) * BlockSize + x % BlockSize] = value;
            block.Packed = null;
        }
    }

    private Dictionary<int, float[]> Acquire(Block block)
    {
        block.Access = ++_clock;
        if (block.Channels is null)
            block.Channels = Unpack(block.Packed!, layers);
        if ((_clock & 4095) == 0)
            Trim(block);
        return block.Channels;
    }

    public void ResizeLayers(int count)
    {
        if (count < layers)
            foreach (Block block in _blocks.Values)
            {
                Dictionary<int, float[]> channels = Acquire(block);
                if (!channels.TryGetValue(0, out float[]? first))
                    channels[0] = first = new float[BlockSize * BlockSize];
                foreach (int layer in channels.Keys.Where(layer => layer >= count).ToArray())
                {
                    float[] removed = channels[layer];
                    for (int i = 0; i < first.Length; i++) first[i] += removed[i];
                    channels.Remove(layer);
                }
                block.Packed = Pack(channels);
            }
        layers = count;
    }

    public void Trim() => Trim(null);

    private void Trim(Block? keep)
    {
        int remove = ResidentBlocks - Math.Max(1, ResidentBlockLimit);
        if (remove <= 0)
            return;
        foreach (Block block in _blocks.Values.Where(block => block != keep && block.Channels is not null)
                     .OrderBy(block => block.Access).Take(remove))
        {
            block.Packed ??= Pack(block.Channels!);
            block.Channels = null;
        }
    }

    public void CopyQuantized(int x, int z, int copyWidth, int copyDepth, int firstLayer, byte[] pixels)
    {
        int maxX = x + copyWidth, maxZ = z + copyDepth;
        for (int bz = z / BlockSize; bz <= (maxZ - 1) / BlockSize; bz++)
        for (int bx = x / BlockSize; bx <= (maxX - 1) / BlockSize; bx++)
        {
            _blocks.TryGetValue(bz * Columns + bx, out Block? block);
            Dictionary<int, float[]>? channels = block is null ? null : Acquire(block);
            int minX = Math.Max(x, bx * BlockSize), endX = Math.Min(maxX, (bx + 1) * BlockSize);
            int minZ = Math.Max(z, bz * BlockSize), endZ = Math.Min(maxZ, (bz + 1) * BlockSize);
            for (int channel = 0; channel < Math.Min(4, layers - firstLayer); channel++)
            {
                float[]? values = null;
                channels?.TryGetValue(firstLayer + channel, out values);
                if (values is null && !(block is null && firstLayer + channel == 0))
                    continue;
                for (int row = minZ; row < endZ; row++)
                for (int column = minX; column < endX; column++)
                {
                    float value = values is null ? 1f : values[(row % BlockSize) * BlockSize + column % BlockSize];
                    pixels[((row - z) * copyWidth + column - x) * 4 + channel] = (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
                }
            }
        }
    }

    public int[] ActiveLayers()
    {
        HashSet<int> active = [0];
        foreach (Block block in _blocks.Values)
            foreach (int layer in Acquire(block).Keys)
                active.Add(layer);
        return active.Order().ToArray();
    }

    public void Save(BinaryWriter writer)
    {
        writer.Write(BlockSize);
        writer.Write(_blocks.Count);
        foreach ((int key, Block block) in _blocks.OrderBy(pair => pair.Key))
        {
            block.Packed ??= Pack(block.Channels!);
            writer.Write(key);
            writer.Write(block.Packed.Length);
            writer.Write(block.Packed);
        }
        Trim();
    }

    public static TerrainWeightStorage Load(BinaryReader reader, int width, int depth, int layers)
    {
        if (reader.ReadInt32() != BlockSize)
            throw new InvalidDataException("Unsupported terrain weight block size.");
        TerrainWeightStorage storage = new(width, depth, layers);
        int count = reader.ReadInt32();
        int maximum = checked(storage.Columns * storage.Rows);
        if (count < 0 || count > maximum)
            throw new InvalidDataException("Invalid terrain weight block count.");
        for (int i = 0; i < count; i++)
        {
            int key = reader.ReadInt32(), length = reader.ReadInt32();
            if ((uint)key >= (uint)maximum || length < 1 || (long)length > (long)layers * (BlockSize * BlockSize * 4 + 8) + 1024)
                throw new InvalidDataException("Invalid terrain weight block.");
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
                throw new EndOfStreamException();
            if (!storage._blocks.TryAdd(key, new Block { Packed = bytes }))
                throw new InvalidDataException("Duplicate terrain weight block.");
        }
        return storage;
    }

    private static byte[] Pack(Dictionary<int, float[]> channels)
    {
        using MemoryStream output = new();
        using (DeflateStream compression = new(output, CompressionLevel.Fastest, true))
        using (BinaryWriter writer = new(compression))
        {
            var active = channels.Where(pair => pair.Value.Any(value => value != 0f)).OrderBy(pair => pair.Key).ToArray();
            writer.Write(active.Length);
            foreach ((int layer, float[] values) in active)
            {
                writer.Write(layer);
                if (BitConverter.IsLittleEndian)
                    writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
                else
                    foreach (float value in values) writer.Write(value);
            }
        }
        return output.ToArray();
    }

    private static Dictionary<int, float[]> Unpack(byte[] packed, int layers)
    {
        using MemoryStream input = new(packed, false);
        using DeflateStream compression = new(input, CompressionMode.Decompress);
        using BinaryReader reader = new(compression);
        int count = reader.ReadInt32();
        if (count < 1 || count > layers)
            throw new InvalidDataException("Invalid terrain weight palette.");
        Dictionary<int, float[]> channels = [];
        float[] totals = new float[BlockSize * BlockSize];
        for (int i = 0; i < count; i++)
        {
            int layer = reader.ReadInt32();
            if ((uint)layer >= (uint)layers || channels.ContainsKey(layer))
                throw new InvalidDataException("Invalid terrain weight layer.");
            float[] values = new float[BlockSize * BlockSize];
            if (BitConverter.IsLittleEndian)
                compression.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            else
                for (int sample = 0; sample < values.Length; sample++) values[sample] = reader.ReadSingle();
            for (int sample = 0; sample < values.Length; sample++)
            {
                if (!float.IsFinite(values[sample]) || values[sample] < 0f || values[sample] > 1f)
                    throw new InvalidDataException("Invalid terrain layer weight.");
                totals[sample] += values[sample];
            }
            channels.Add(layer, values);
        }
        if (totals.Any(total => MathF.Abs(total - 1f) > 0.0001f) || compression.ReadByte() != -1)
            throw new InvalidDataException("Invalid terrain weight block contents.");
        return channels;
    }
}
