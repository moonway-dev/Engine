using System.Runtime.CompilerServices;

namespace Engine.RHI;

public sealed class TextureMemoryBudget
{
    private static readonly ConditionalWeakTable<IDevice, TextureMemoryBudget> Budgets = new();
    private static readonly ConditionalWeakTable<ITexture, Allocation> Allocations = new();
    private readonly object _gate = new();
    private long _automaticLimit = 1024L * 1024 * 1024;
    private long? _manualLimit;
    private long _bytes;
    public static TextureMemoryBudget For(IDevice device) => Budgets.GetValue(device, static device => new() { _automaticLimit = RecommendedLimit(device.Features.DedicatedVideoMemory) });
    public static long RecommendedLimit(ulong dedicatedBytes) => dedicatedBytes == 0
        ? 1024L * 1024 * 1024 : (long)Math.Min(dedicatedBytes / 2, (ulong)long.MaxValue);
    public long Bytes { get { lock (_gate) return _bytes; } }
    public long? ManualLimit { get { lock (_gate) return _manualLimit; } }
    public long Limit
    {
        get { lock (_gate) return _manualLimit ?? _automaticLimit; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_gate)
            {
                if (value < _bytes) throw new InvalidOperationException("The texture budget is below the current allocation.");
                _manualLimit = value;
            }
        }
    }

    public void UseAutomaticLimit()
    {
        lock (_gate) _manualLimit = null;
    }

    public void SetAutomaticLimit(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        lock (_gate) _automaticLimit = value;
    }

    private sealed class Allocation(TextureMemoryBudget owner, long bytes) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (owner._gate) owner._bytes -= bytes;
        }
    }

    public static ITexture Create(IDevice device, in TextureDescription description, Func<TextureDescription, ITexture> create)
    {
        ulong bytes = 0;
        uint layers = description.Dimension == TextureDimension.Cube ? 6u : Math.Max(1, description.ArrayLayers);
        for (int mip = 0; mip < Math.Max(1u, description.MipLevels); mip++)
            bytes = checked(bytes + description.Format.SizeBytes((uint)Math.Max(1, description.Extent.Width >> mip),
                (uint)Math.Max(1, description.Extent.Height >> mip), description.Dimension == TextureDimension.Texture3D
                    ? Math.Max(1u, description.Depth >> mip) : 1u) * layers * description.SampleCount);
        TextureMemoryBudget budget = For(device);
        long size = checked((long)bytes);
        lock (budget._gate)
        {
            if (size > (budget._manualLimit ?? budget._automaticLimit) - budget._bytes)
                throw new InvalidOperationException("The shared texture memory budget is exhausted.");
            budget._bytes += size;
        }
        Allocation allocation = new(budget, size);
        try
        {
            ITexture texture = create(description);
            Allocations.Add(texture, allocation);
            return texture;
        }
        catch { allocation.Dispose(); throw; }
    }

    public static void Release(ITexture texture)
    {
        if (!Allocations.TryGetValue(texture, out Allocation? allocation)) return;
        Allocations.Remove(texture);
        allocation.Dispose();
    }
}
