using Engine.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Tests.Rendering;

public sealed class TerrainWeightStorageTests(ITestOutputHelper output)
{
    [Fact]
    public void FileSaveAppendsChangedBlocksAndIgnoresIncompleteFinalPatch()
    {
        string path = Path.GetTempFileName();
        try
        {
            TerrainData data = new(257, 257);
            data.ResizeLayers(8);
            data.SetLayerWeight(160, 160, 7, 0.75f);
            data.SaveFile(path);
            byte[] snapshot = File.ReadAllBytes(path);
            using (FileStream source = File.OpenRead(path))
                data = TerrainData.FromStream(source);
            Assert.Equal(0, data.ResidentWeightBlocks);
            Assert.Equal(0, data.CompressedWeightBytes);
            data.SetHeight(8, 9, 2.5f);
            data.SetLayerWeight(10, 11, 5, 0.5f);
            data.SaveFile(path);
            byte[] recorded = File.ReadAllBytes(path);
            Assert.True(recorded.AsSpan(0, snapshot.Length).SequenceEqual(snapshot));
            Assert.InRange(recorded.Length - snapshot.Length, 1, 20_000);
            Assert.Equal(0.75f, data.GetLayerWeight(160, 160, 7));
            using (FileStream append = File.Open(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                append.Write(recorded.AsSpan(snapshot.Length, 41));
            using (FileStream source = File.OpenRead(path))
                data = TerrainData.FromStream(source);
            Assert.Equal(2.5f, data.GetHeight(8, 9));
            Assert.Equal(0.5f, data.GetLayerWeight(10, 11, 5));
            Assert.Equal(0.75f, data.GetLayerWeight(160, 160, 7));
            data.SetHeight(8, 9, 4f);
            data.SaveFile(path);
            using FileStream repaired = File.OpenRead(path);
            Assert.Equal(4f, TerrainData.FromStream(repaired).GetHeight(8, 9));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LargeMostlyEmptyAlphamapDoesNotAllocateAllLayers()
    {
        TerrainData data = new(17, 17);
        data.ResizeLayers(48);
        data.ResizeAlphamaps(2048, 2048);
        Assert.Equal(0, data.ResidentWeightBytes);
        data.SetLayerWeight(1000, 1000, 47, 0.75f);
        Assert.Equal(2 * 64 * 64 * sizeof(float), data.ResidentWeightBytes);
        using MemoryStream stream = new();
        data.Save(stream);
        Assert.True(stream.Length < 32768);
        output.WriteLine($"2048x2048, 48 layers, one painted sample: resident {data.ResidentWeightBytes} bytes, serialized {stream.Length} bytes; former dense weight storage {2048L * 2048 * 48 * 4} bytes");
    }

    [Fact]
    public void EvictedBlocksReloadExactWeightsAndKeepEditsAcrossSave()
    {
        TerrainData data = new(17, 17);
        data.ResizeLayers(48);
        data.ResizeAlphamaps(257, 129);
        for (int x = 1; x < 257; x += 64)
            data.SetLayerWeight(x, 1, 47, MathF.BitDecrement(1f));
        data.TrimWeightBlocks(1);
        Assert.Equal(1, data.ResidentWeightBlocks);
        Assert.True(data.CompressedWeightBytes > 0);
        Assert.Equal(MathF.BitDecrement(1f), data.GetLayerWeight(1, 1, 47));
        data.SetLayerWeight(65, 1, 47, 0.125f);
        using MemoryStream stream = new();
        data.Save(stream);
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal(0, loaded.ResidentWeightBlocks);
        Assert.Equal(0.125f, loaded.GetLayerWeight(65, 1, 47));
        Assert.Equal(MathF.BitDecrement(1f), loaded.GetLayerWeight(129, 1, 47));
        Assert.False(loaded.IsModified);
        loaded.SetHeight(1, 1, 2);
        Assert.True(loaded.IsModified);
    }

    [Fact]
    public void ReducingLayerPaletteRedistributesRemovedWeightsToBase()
    {
        TerrainData data = new(3, 3);
        data.ResizeLayers(48);
        data.SetLayerWeight(1, 1, 47, 0.75f);
        data.ResizeLayers(4);
        Assert.Equal((1f, 0f, 0f, 0f), data.GetLayerWeights(1, 1));
        data.ResizeLayers(48);
        Assert.Equal(0, data.GetLayerWeight(1, 1, 47));
    }

    [Fact]
    public void VersionFiveDenseFileMigratesToBlocksWithoutLosingPrecision()
    {
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write(0x4E525254u);
            writer.Write(5);
            writer.Write(2); writer.Write(2); writer.Write(4);
            writer.Write(2); writer.Write(2);
            for (int i = 0; i < 4; i++) writer.Write((float)i);
            for (int i = 0; i < 4; i++)
            {
                writer.Write(0.125f); writer.Write(0.875f); writer.Write(0f); writer.Write(0f);
            }
        }
        stream.Position = 0;
        TerrainData data = TerrainData.FromStream(stream);
        Assert.Equal(0.125f, data.GetLayerWeight(1, 1, 0));
        Assert.Equal(0.875f, data.GetLayerWeight(1, 1, 1));
        Assert.Equal(3f, data.GetHeight(1, 1));
    }
}
