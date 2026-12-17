using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainUniformLayerTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void FindsUniformLayerAcrossAllSamples(int selected)
    {
        float[,,] weights = new float[3, 4, 7];
        for (int z = 0; z < weights.GetLength(0); z++)
        for (int x = 0; x < weights.GetLength(1); x++)
            weights[z, x, selected] = 1f;

        Assert.Equal(selected, RendererModule.FindUniformTerrainLayer(weights));
    }

    [Fact]
    public void MixedWeightsDoNotSelectUniformLayer()
    {
        float[,,] weights = new float[3, 3, 4];
        for (int z = 0; z < 3; z++)
        for (int x = 0; x < 3; x++)
            weights[z, x, 2] = 1f;
        weights[1, 1, 1] = 0.25f;
        weights[1, 1, 2] = 0.75f;

        Assert.Equal(-1, RendererModule.FindUniformTerrainLayer(weights));
    }

    [Fact]
    public void AdjacentChunksCanSelectDifferentUniformLayers()
    {
        float[,,] left = new float[2, 3, 6];
        float[,,] right = new float[2, 3, 6];
        for (int z = 0; z < 2; z++)
        for (int x = 0; x < 3; x++)
        {
            left[z, x, 1] = 1f;
            right[z, x, 4] = 1f;
        }

        Assert.Equal(1, RendererModule.FindUniformTerrainLayer(left));
        Assert.Equal(4, RendererModule.FindUniformTerrainLayer(right));
    }
}
