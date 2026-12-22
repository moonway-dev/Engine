using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Engine.Rendering;

public sealed partial class TerrainData
{
    private const int PatchSize = TerrainWeightStorage.BlockSize;
    private const int PatchMagic = 0x48435450;
    private const int MaximumPatchBytes = 64 * 1024 * 1024;
    private readonly HashSet<(int X, int Z)> _heightPatches = [];
    private string? _filePath;
    private long _fileLength;
    private DateTime _fileWriteTime;

    private void TrackHeightPatch(int minX, int minZ, int maxX, int maxZ)
    {
        for (int z = minZ / PatchSize; z <= maxZ / PatchSize; z++)
        for (int x = minX / PatchSize; x <= maxX / PatchSize; x++)
            _heightPatches.Add((x, z));
    }

    private void RememberFile(string path)
    {
        FileInfo info = new(path);
        _filePath = info.FullName;
        _fileLength = info.Length;
        _fileWriteTime = info.LastWriteTimeUtc;
        _heightPatches.Clear();
        _layerWeights.ClearChanges();
        _foliageChanged = false;
    }

    public void SaveFile(string path)
    {
        path = Path.GetFullPath(path);
        try
        {
            if (string.Equals(_filePath, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                FileInfo info = new(path);
                if (info.Exists && info.Length == _fileLength && info.LastWriteTimeUtc == _fileWriteTime)
                {
                    if (_heightPatches.Count == 0 && !_layerWeights.HasChanges && !_foliageChanged)
                        return;
                    if (!_foliageChanged && TryAppendPatch(path))
                    {
                        RememberFile(path);
                        _savedRevision = _revision;
                        return;
                    }
                }
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Save(output);
                    output.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
                RememberFile(path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        catch
        {
            MarkModified();
            throw;
        }
    }

    private bool TryAppendPatch(string path)
    {
        using MemoryStream patch = new();
        using (BinaryWriter writer = new(patch, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(_heightPatches.Count);
            foreach ((int x, int z) in _heightPatches.Order())
            {
                writer.Write(x);
                writer.Write(z);
                int startX = x * PatchSize, startZ = z * PatchSize;
                int width = Math.Min(PatchSize, Width - startX);
                for (int row = startZ; row < Math.Min(Depth, startZ + PatchSize); row++)
                {
                    ReadOnlySpan<float> values = _heights.AsSpan(row * Width + startX, width);
                    if (BitConverter.IsLittleEndian) writer.Write(MemoryMarshal.AsBytes(values));
                    else foreach (float value in values) writer.Write(value);
                }
            }
            _layerWeights.WriteChanges(writer);
        }
        long baseSize = 28L + (long)Width * Depth * sizeof(float);
        if (patch.Length > MaximumPatchBytes || _fileLength > baseSize * 2 + 16L * 1024 * 1024)
            return false;
        ReadOnlySpan<byte> bytes = patch.GetBuffer().AsSpan(0, (int)patch.Length);
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        if (file.Length != _fileLength)
            throw new IOException("Terrain changed before the patch could be saved.");
        file.Position = _fileLength;
        try
        {
            using BinaryWriter writer = new(file, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(PatchMagic);
            writer.Write(bytes.Length);
            writer.Write(SHA256.HashData(bytes));
            writer.Write(bytes);
            writer.Flush();
            file.Flush(true);
        }
        catch
        {
            file.SetLength(_fileLength);
            file.Flush(true);
            throw;
        }
        return true;
    }

    private void ReadPatches(BinaryReader reader)
    {
        Stream source = reader.BaseStream;
        while (true)
        {
            if (!source.CanSeek)
            {
                using MemoryStream remaining = new();
                source.CopyTo(remaining);
                remaining.Position = 0;
                using BinaryReader buffer = new(remaining);
                ReadPatches(buffer);
                return;
            }
            long start = source.Position;
            if (source.Length - start < 40)
                return;
            if (reader.ReadInt32() != PatchMagic)
                throw new InvalidDataException("Invalid terrain patch header.");
            int length = reader.ReadInt32();
            if (length < 8 || length > MaximumPatchBytes)
                throw new InvalidDataException("Invalid terrain patch size.");
            if (source.Length - source.Position < 32L + length)
            {
                source.Position = start;
                return;
            }
            byte[] hash = reader.ReadBytes(32);
            byte[] payload = reader.ReadBytes(length);
            if (!SHA256.HashData(payload).AsSpan().SequenceEqual(hash))
                throw new InvalidDataException("Invalid terrain patch checksum.");
            using BinaryReader patch = new(new MemoryStream(payload, writable: false));
            ReadHeightPatch(patch);
            _layerWeights.ReadChanges(patch);
            if (patch.BaseStream.Position != length)
                throw new InvalidDataException("Invalid terrain patch contents.");
        }
    }

    private void ReadHeightPatch(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        int columns = (Width + PatchSize - 1) / PatchSize, rows = (Depth + PatchSize - 1) / PatchSize;
        if (count < 0 || count > columns * rows)
            throw new InvalidDataException("Invalid terrain height patch count.");
        HashSet<(int, int)> seen = [];
        for (int index = 0; index < count; index++)
        {
            int x = reader.ReadInt32(), z = reader.ReadInt32();
            if ((uint)x >= (uint)columns || (uint)z >= (uint)rows || !seen.Add((x, z)))
                throw new InvalidDataException("Invalid terrain height patch coordinates.");
            int startX = x * PatchSize, startZ = z * PatchSize;
            for (int row = startZ; row < Math.Min(Depth, startZ + PatchSize); row++)
            for (int column = startX; column < Math.Min(Width, startX + PatchSize); column++)
            {
                float value = reader.ReadSingle();
                if (!float.IsFinite(value))
                    throw new InvalidDataException("Invalid terrain height patch sample.");
                _heights[row * Width + column] = value;
            }
        }
    }
}
