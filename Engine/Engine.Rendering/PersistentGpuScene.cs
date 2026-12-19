using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct GpuInstanceRecord
{
    public Matrix4x4 Model;
    public Vector4 BoundsMinimum;
    public Vector4 BoundsMaximum;
    public uint MeshHandle;
    public uint MaterialHandle;
    public uint Flags;
    public uint SourceIndex;
}

public sealed class PersistentGpuScene : IDisposable
{
    private readonly IDevice _device;
    private readonly int _framesInFlight;
    private readonly Dictionary<RenderItem, int> _slots = [];
    private readonly List<GpuInstanceRecord> _records = [];
    private readonly Stack<int> _freeSlots = [];
    private readonly List<int> _dirtySlots = [];
    private readonly long[] _uploadedRevisions;
    private long _revision;
    private readonly IBuffer?[] _buffers;
    private bool _disposed;

    public PersistentGpuScene(IDevice device, int framesInFlight)
    {
        _device = device;
        _framesInFlight = Math.Max(1, framesInFlight);
        _buffers = new IBuffer[_framesInFlight];
        _uploadedRevisions = new long[_framesInFlight];
    }

    public int Count => _slots.Count;
    public int Capacity => _records.Count;
    public IReadOnlyList<GpuInstanceRecord> Records => _records;

    public int Upsert(RenderItem item, uint meshHandle = 0, uint materialHandle = 0, uint flags = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_slots.TryGetValue(item, out int slot))
        {
            slot = _freeSlots.Count > 0 ? _freeSlots.Pop() : _records.Count;
            if (slot == _records.Count)
                _records.Add(default);
            _slots.Add(item, slot);
        }
        Matrix4x4 model = item.ModelMatrix;
        Vector3 localMinimum = item.Mesh.BoundsMin;
        Vector3 localMaximum = item.Mesh.BoundsMax;
        Span<Vector3> corners = stackalloc Vector3[8]
        {
            new(localMinimum.X, localMinimum.Y, localMinimum.Z),
            new(localMaximum.X, localMinimum.Y, localMinimum.Z),
            new(localMinimum.X, localMaximum.Y, localMinimum.Z),
            new(localMaximum.X, localMaximum.Y, localMinimum.Z),
            new(localMinimum.X, localMinimum.Y, localMaximum.Z),
            new(localMaximum.X, localMinimum.Y, localMaximum.Z),
            new(localMinimum.X, localMaximum.Y, localMaximum.Z),
            new(localMaximum.X, localMaximum.Y, localMaximum.Z),
        };
        Vector3 minimum = Vector3.TransformPoint(corners[0], model);
        Vector3 maximum = minimum;
        for (int corner = 1; corner < corners.Length; corner++)
        {
            Vector3 transformed = Vector3.TransformPoint(corners[corner], model);
            minimum = Vector3.Min(minimum, transformed);
            maximum = Vector3.Max(maximum, transformed);
        }
        _records[slot] = new GpuInstanceRecord
        {
            Model = model,
            BoundsMinimum = new Vector4(Vector3.Min(minimum, maximum), 1f),
            BoundsMaximum = new Vector4(Vector3.Max(minimum, maximum), 1f),
            MeshHandle = meshHandle,
            MaterialHandle = materialHandle,
            Flags = flags,
            SourceIndex = (uint)slot,
        };
        if (!_dirtySlots.Contains(slot))
            _dirtySlots.Add(slot);
        _revision++;
        return slot;
    }

    public bool Remove(RenderItem item)
    {
        if (!_slots.Remove(item, out int slot))
            return false;
        _records[slot] = default;
        _freeSlots.Push(slot);
        if (!_dirtySlots.Contains(slot))
            _dirtySlots.Add(slot);
        _revision++;
        return true;
    }

    public void RemoveMissing(ISet<RenderItem> current)
    {
        foreach (RenderItem item in _slots.Keys.Where(item => !current.Contains(item)).ToArray())
            Remove(item);
    }

    public void Clear()
    {
        _slots.Clear();
        _records.Clear();
        _freeSlots.Clear();
        _dirtySlots.Clear();
        _revision++;
    }

    public IBuffer Upload(int frameSlot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int slot = Math.Abs(frameSlot) % _framesInFlight;
        ulong bytes = Math.Max((ulong)Marshal.SizeOf<GpuInstanceRecord>(),
            (ulong)Math.Max(1, _records.Count) * (uint)Marshal.SizeOf<GpuInstanceRecord>());
        if (_buffers[slot] is null || _buffers[slot]!.Size < bytes)
        {
            IBuffer? old = _buffers[slot];
            _buffers[slot] = _device.CreateBuffer(new BufferDescription
            {
                Size = bytes,
                Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
                ElementStride = (uint)Marshal.SizeOf<GpuInstanceRecord>(),
                Memory = MemoryUsage.CpuToGpu,
            });
            old?.Dispose();
            _uploadedRevisions[slot] = -1;
        }
        if (_uploadedRevisions[slot] != _revision)
        {
            _device.UploadBufferData(_buffers[slot]!, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_records)));
            _uploadedRevisions[slot] = _revision;
            _dirtySlots.Clear();
        }
        return _buffers[slot]!;
    }

    public IReadOnlyList<int> Cull(in Matrix4x4 viewProjection, Span<int> destination)
    {
        int count = 0;
        foreach ((_, int slot) in _slots)
        {
            if (count == destination.Length)
                break;
            GpuInstanceRecord record = _records[slot];
            if (FrustumCulling.IsVisible(
                new Vector3(record.BoundsMinimum.X, record.BoundsMinimum.Y, record.BoundsMinimum.Z),
                new Vector3(record.BoundsMaximum.X, record.BoundsMaximum.Y, record.BoundsMaximum.Z), viewProjection))
                destination[count++] = slot;
        }
        return destination[..count].ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (IBuffer? buffer in _buffers)
            buffer?.Dispose();
        _buffers.AsSpan().Clear();
        _slots.Clear();
        _records.Clear();
        _freeSlots.Clear();
        _dirtySlots.Clear();
    }
}
