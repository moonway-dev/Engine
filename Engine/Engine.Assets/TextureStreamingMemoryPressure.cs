using Engine.RHI;

namespace Engine.Assets;

internal sealed class TextureStreamingMemoryPressure
{
    private const ulong MiB = 1024 * 1024;
    private int _recoverySamples;
    private ulong _admittedBytes;
    private ulong _reserve;

    public GpuMemoryHeapBudget? Heap { get; private set; }
    public bool IsPressured { get; private set; }

    private ulong Headroom
    {
        get
        {
            if (Heap is not { } heap || heap.UsedBytes >= heap.BudgetBytes)
                return 0;
            ulong available = heap.BudgetBytes - heap.UsedBytes;
            return available - Math.Min(available, _admittedBytes);
        }
    }

    public void Update(GpuMemoryHeapBudget? heap)
    {
        if (heap?.HeapIndex != Heap?.HeapIndex || heap?.Kind != Heap?.Kind)
        {
            IsPressured = false;
            _recoverySamples = 0;
        }
        Heap = heap;
        _admittedBytes = 0;
        if (heap is not { } current)
        {
            _reserve = 0;
            return;
        }
        _reserve = Math.Min(current.BudgetBytes / 4, Math.Clamp(current.BudgetBytes / 10, 64 * MiB, 512 * MiB));
        if (Headroom <= _reserve)
        {
            ReportPressure();
            return;
        }
        if (IsPressured)
        {
            _recoverySamples = Headroom >= _reserve + _reserve / 2 ? _recoverySamples + 1 : 0;
            if (_recoverySamples >= 2)
                IsPressured = false;
        }
    }

    public bool CanAllocate(long bytes, bool reduction, bool initial = false)
    {
        if (Heap is null)
            return true;
        ulong headroom = Headroom;
        if (reduction)
            return (ulong)bytes <= headroom;
        return (!IsPressured || initial) && headroom > _reserve && (ulong)bytes <= headroom - _reserve;
    }

    public void Charge(long bytes) => _admittedBytes += (ulong)bytes;

    public void ReportPressure()
    {
        IsPressured = true;
        _recoverySamples = 0;
    }
}
