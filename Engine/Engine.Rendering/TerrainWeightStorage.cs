using System.IO.Compression;
using Microsoft.Win32.SafeHandles;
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
        public long Offset;
        public int Length;
    }

    private readonly Dictionary<int, Block> _blocks = [];
    private readonly HashSet<int> _changed = [];
    private long _clock;
    private SafeFileHandle? _source;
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
            int sampleIndex = z % BlockSize * BlockSize + x % BlockSize;
            if (values[sampleIndex] == value)
                return;
            values[sampleIndex] = value;
            _changed.Add(key);
            block.Packed = null;
            block.Length = 0;
        }
    }

    private Dictionary<int, float[]> Acquire(Block block)
    {
        block.Access = ++_clock;
        if (block.Channels is null)
            block.Channels = Unpack(block.Packed ?? ReadBlock(block), layers);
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
            if (block.Length == 0)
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

    internal Dictionary<int, int[]> GetBlockGroups()
    {
        Dictionary<int, int[]> result = new(_blocks.Count);
        foreach ((int key, Block block) in _blocks)
        {
            Dictionary<int, float[]> channels = Acquire(block);
            result.Add(key, channels.Where(channel => channel.Value.Any(value => value >= 0.5f / 255f))
                .Select(channel => channel.Key / 4).Distinct().Order().ToArray());
        }
        Trim();
        return result;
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
            byte[] bytes = block.Packed ?? (block.Length > 0 ? ReadBlock(block) : (block.Packed = Pack(block.Channels!)));
            writer.Write(key);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        Trim();
    }

    public static TerrainWeightStorage Load(BinaryReader reader, int width, int depth, int layers)
    {
        if (reader.ReadInt32() != BlockSize)
            throw new InvalidDataException("Unsupported terrain weight block size.");
        TerrainWeightStorage storage = new(width, depth, layers);
        if (reader.BaseStream is FileStream { CanSeek: true } source && File.Exists(source.Name))
        {
            storage._source = File.OpenHandle(source.Name, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        }
        int count = reader.ReadInt32();
        int maximum = checked(storage.Columns * storage.Rows);
        if (count < 0 || count > maximum)
            throw new InvalidDataException("Invalid terrain weight block count.");
        for (int i = 0; i < count; i++)
        {
            int key = reader.ReadInt32(), length = reader.ReadInt32();
            if ((uint)key >= (uint)maximum || length < 1 || (long)length > (long)layers * (BlockSize * BlockSize * 4 + 8) + 1024)
                throw new InvalidDataException("Invalid terrain weight block.");
            Block block = new();
            if (storage._source is not null)
            {
                long offset = reader.BaseStream.Position;
                if (length > reader.BaseStream.Length - offset)
                    throw new EndOfStreamException();
                block.Offset = offset;
                block.Length = length;
                reader.BaseStream.Position = offset + length;
            }
            else
            {
                block.Packed = reader.ReadBytes(length);
                if (block.Packed.Length != length)
                    throw new EndOfStreamException();
            }
            if (!storage._blocks.TryAdd(key, block))
                throw new InvalidDataException("Duplicate terrain weight block.");
        }
        return storage;
    }

    internal bool HasChanges => _changed.Count != 0;
    internal void ClearChanges() => _changed.Clear();

    internal void WriteChanges(BinaryWriter writer)
    {
        writer.Write(_changed.Count);
        foreach (int key in _changed.Order())
        {
            Block block = _blocks[key];
            block.Packed ??= Pack(block.Channels!);
            writer.Write(key);
            writer.Write(block.Packed.Length);
            writer.Write(block.Packed);
        }
    }

    internal void ReadChanges(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        int maximum = checked(Columns * Rows);
        if (count < 0 || count > maximum)
            throw new InvalidDataException("Invalid terrain patch block count.");
        HashSet<int> keys = [];
        for (int i = 0; i < count; i++)
        {
            int key = reader.ReadInt32(), length = reader.ReadInt32();
            if ((uint)key >= (uint)maximum || !keys.Add(key) || length < 1
                || length > reader.BaseStream.Length - reader.BaseStream.Position
                || length > (long)layers * (BlockSize * BlockSize * 4 + 8) + 1024)
                throw new InvalidDataException("Invalid terrain patch block.");
            _blocks[key] = new Block { Packed = reader.ReadBytes(length) };
        }
    }

    private byte[] ReadBlock(Block block)
    {
        byte[] bytes = new byte[block.Length];
        int read = 0;
        while (read < bytes.Length)
        {
            int count = RandomAccess.Read(_source!, bytes.AsSpan(read), block.Offset + read);
            if (count == 0)
                throw new EndOfStreamException();
            read += count;
        }
        return bytes;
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
