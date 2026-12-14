using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12Timestamps : IDisposable
{
    private const int Capacity = 256;
    private readonly ComPtr<ID3D12QueryHeap> _heap;
    private readonly D3D12Buffer _readback;
    private readonly List<string> _names = [];
    private readonly Stack<int> _scopes = [];
    private bool _overflow;

    public D3D12Timestamps(D3D12Device device)
    {
        QueryHeapDesc description = new() { Count = Capacity * 2, Type = QueryHeapType.Timestamp };
        D3D12Map.Throw(device.Device.CreateQueryHeap(ref description, out _heap), "CreateQueryHeap (timestamps)");
        try
        {
            _readback = (D3D12Buffer)device.CreateBuffer(new BufferDescription
            {
                Size = Capacity * 2 * sizeof(ulong),
                Usage = BufferUsage.TransferDestination,
                Memory = MemoryUsage.GpuToCpu,
            });
        }
        catch
        {
            _heap.Dispose();
            throw;
        }
    }

    public void Reset()
    {
        _names.Clear();
        _scopes.Clear();
        _overflow = false;
    }

    public void Begin(ComPtr<ID3D12GraphicsCommandList> list, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_names.Count == Capacity)
        {
            _overflow = true;
            _scopes.Push(-1);
            return;
        }
        int index = _names.Count;
        _names.Add(name);
        _scopes.Push(index);
        list.EndQuery(_heap, QueryType.Timestamp, (uint)index * 2);
    }

    public void End(ComPtr<ID3D12GraphicsCommandList> list)
    {
        if (!_scopes.TryPop(out int index))
            throw new InvalidOperationException("No timestamp scope is active.");
        if (index >= 0)
            list.EndQuery(_heap, QueryType.Timestamp, (uint)index * 2 + 1);
    }

    public void Resolve(ComPtr<ID3D12GraphicsCommandList> list)
    {
        if (_scopes.Count != 0)
            throw new InvalidOperationException("A timestamp scope is still active.");
        if (_names.Count != 0)
            list.ResolveQueryData(_heap, QueryType.Timestamp, 0, (uint)_names.Count * 2, _readback.Resource, 0);
    }

    public GpuFrameTiming? Read(long frameNumber, ulong frequency)
    {
        if (_names.Count == 0)
            return null;
        GpuPassTiming[] passes = new GpuPassTiming[_names.Count];
        ulong* ticks = (ulong*)_readback.Map();
        try
        {
            for (int i = 0; i < passes.Length; i++)
            {
                ulong start = ticks[i * 2];
                ulong end = ticks[i * 2 + 1];
                if (end < start)
                    return new GpuFrameTiming(frameNumber, [], true);
                passes[i] = new GpuPassTiming(_names[i], (end - start) * 1000.0 / frequency);
            }
        }
        finally
        {
            _readback.Unmap();
        }
        return new GpuFrameTiming(frameNumber, passes, _overflow);
    }

    public void Dispose()
    {
        _readback.Dispose();
        _heap.Dispose();
    }
}
