namespace Engine.RHI;

public enum GpuMemoryHeapKind
{
    Local,
    NonLocal,
}

public readonly record struct GpuMemoryHeapBudget(int HeapIndex, GpuMemoryHeapKind Kind, ulong BudgetBytes, ulong UsedBytes);
