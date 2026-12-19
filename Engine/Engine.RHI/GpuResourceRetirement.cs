using System.Runtime.CompilerServices;

namespace Engine.RHI;

public sealed class GpuResourceRetirementQueue
{
    private readonly Dictionary<uint, List<IDisposable>> _resources = [];

    public void Retire(uint slot, IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (!_resources.TryGetValue(slot, out List<IDisposable>? resources))
            _resources.Add(slot, resources = []);
        resources.Add(resource);
    }

    public int Drain(uint slot)
    {
        if (!_resources.Remove(slot, out List<IDisposable>? resources))
            return 0;
        foreach (IDisposable resource in resources)
            resource.Dispose();
        return resources.Count;
    }

    public int DrainAll()
    {
        int count = 0;
        foreach (uint slot in _resources.Keys.ToArray())
            count += Drain(slot);
        return count;
    }
}

public static class GpuResourceRetirementScheduler
{
    private static readonly ConditionalWeakTable<IRHI, GpuResourceRetirementQueue> Queues = new();

    public static void Retire(IRHI rhi, IDisposable resource)
    {
        uint frames = Math.Max(1u, rhi.FramesInFlight);
        uint slot = (rhi.CurrentFrameSlot + frames - 1u) % frames;
        Queues.GetOrCreateValue(rhi).Retire(slot, resource);
    }

    public static int Drain(IRHI rhi) =>
        Queues.TryGetValue(rhi, out GpuResourceRetirementQueue? queue) ? queue.Drain(rhi.CurrentFrameSlot) : 0;

    public static int DrainAll(IRHI rhi) =>
        Queues.TryGetValue(rhi, out GpuResourceRetirementQueue? queue) ? queue.DrainAll() : 0;
}
