using Engine.RHI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class GpuResourceRetirementTests
{
    private sealed class Resource : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void QueueReleasesOnlyWhenItsFrameSlotIsDrained()
    {
        GpuResourceRetirementQueue queue = new();
        Resource first = new();
        Resource second = new();
        queue.Retire(0, first);
        queue.Retire(1, second);

        Assert.Equal(1, queue.Drain(0));
        Assert.True(first.Disposed);
        Assert.False(second.Disposed);
        Assert.Equal(1, queue.DrainAll());
        Assert.True(second.Disposed);
    }

    [Fact]
    public void QueueRejectsNullResources()
    {
        GpuResourceRetirementQueue queue = new();
        Assert.Throws<ArgumentNullException>(() => queue.Retire(0, null!));
    }
}
