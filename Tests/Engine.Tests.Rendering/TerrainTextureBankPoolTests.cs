using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainTextureBankPoolTests
{
    [Fact]
    public void SharedBanksSurviveUntilLastLeaseIsReleased()
    {
        using NullDevice device = new();
        using ITexture source = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(4, 4), Format = TextureFormat.R8G8B8A8Srgb,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource,
        });
        TerrainTextureBankPool pool = new(device);
        using var first = pool.Acquire([source, source]);
        using var second = pool.Acquire([source, source]);
        Assert.Same(first.Banks[0], second.Banks[0]);
        first.Dispose();
        using var third = pool.Acquire([source, source]);
        Assert.Same(second.Banks[0], third.Banks[0]);
        second.Dispose();
        third.Dispose();
        using var next = pool.Acquire([source, source]);
        Assert.NotSame(first.Banks[0], next.Banks[0]);
    }
}
