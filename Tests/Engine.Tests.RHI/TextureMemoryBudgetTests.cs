using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class TextureMemoryBudgetTests
{
    [Fact]
    public void SharedBudgetReservesBeforeAllocationAndReleasesOnce()
    {
        using NullDevice device = new();
        TextureMemoryBudget budget = TextureMemoryBudget.For(device);
        budget.Limit = 512;
        TextureDescription description = new() { Extent = new Size2D(8, 8), Format = TextureFormat.R8G8B8A8UNorm };
        ITexture first = device.CreateTexture(description);
        ITexture second = device.CreateTexture(description);
        Assert.Equal(512, budget.Bytes);
        Assert.Throws<InvalidOperationException>(() => device.CreateTexture(description));
        Assert.Equal(512, budget.Bytes);
        first.Dispose();
        first.Dispose();
        Assert.Equal(256, budget.Bytes);
        using ITexture replacement = device.CreateTexture(description);
        Assert.Equal(512, budget.Bytes);
        second.Dispose();
        Assert.Equal(256, budget.Bytes);
    }

    [Fact]
    public void BudgetIncludesArrayLayersCompressedMipTailsAndAllocationFailure()
    {
        using NullDevice device = new();
        TextureMemoryBudget budget = TextureMemoryBudget.For(device);
        TextureDescription description = new()
        {
            Extent = new Size2D(8, 8), Format = TextureFormat.BC4Unorm, MipLevels = 4,
            ArrayLayers = 3, Dimension = TextureDimension.Texture2DArray,
        };
        using (ITexture texture = device.CreateTexture(description))
            Assert.Equal((32 + 8 + 8 + 8) * 3, budget.Bytes);
        Assert.Equal(0, budget.Bytes);
        Assert.Throws<ArgumentException>(() => TextureMemoryBudget.Create(device, description, _ => throw new ArgumentException("allocation")));
        Assert.Equal(0, budget.Bytes);
    }
}
