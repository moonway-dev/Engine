using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainDataTests
{
    [Theory]
    [InlineData(0.00000008f)]
    [InlineData(0.00000004f)]
    [InlineData(0.00000001f)]
    public void ChangingNearlyOpaqueLayerUsesActualRemainingWeights(float remainingWeight)
    {
        TerrainData data = new(3, 3);
        float[,,] weights = new float[1, 1, 4];
        weights[0, 0, 0] = remainingWeight;
        weights[0, 0, 1] = MathF.BitDecrement(1f);
        data.SetAlphamaps(1, 1, weights);
        data.SetLayerWeight(1, 1, 1, 0f);
        Assert.Equal((1f, 0f, 0f, 0f), data.GetLayerWeights(1, 1));
        using MemoryStream stream = new();
        data.Save(stream);
        stream.Position = 0;
        Assert.Equal((1f, 0f, 0f, 0f), TerrainData.FromStream(stream).GetLayerWeights(1, 1));
    }

    [Fact]
    public void IndependentAlphamapsPreserveHeightsAndRoundTripHighResolutionPaint()
    {
        TerrainData data = new(5, 3);
        data.SetHeight(2, 1, 8f);
        long heightRevision = data.GetHeightChunkRevision(0, 0, 4);
        data.ResizeLayers(7);
        data.ResizeAlphamaps(33, 17);
        data.SetLayerWeight(23, 9, 6, 1f);
        Assert.Equal(0f, data.GetLayerWeight(22, 9, 6));
        Assert.Equal(1f, data.GetLayerWeight(23, 9, 6));
        Assert.Equal(heightRevision, data.GetHeightChunkRevision(0, 0, 4));
        using MemoryStream stream = new();
        data.Save(stream);
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal((5, 3, 33, 17, 7), (loaded.Width, loaded.Depth, loaded.AlphamapWidth, loaded.AlphamapDepth, loaded.WeightLayerCount));
        Assert.Equal(1f, loaded.GetLayerWeight(23, 9, 6));
        Assert.Equal(0f, loaded.GetLayerWeight(22, 9, 6));
        Assert.Equal(8f, loaded.GetHeight(2, 1));
        long cursor = loaded.PaintRevision;
        loaded.SetLayerWeight(24, 10, 5, 1f);
        TerrainDirtyRegion dirty = loaded.GetPaintDirtyRegionSince(cursor)!.Value;
        Assert.Equal((24, 10, 24, 10), (dirty.MinX, dirty.MinZ, dirty.MaxX, dirty.MaxZ));
    }

    [Fact]
    public void ResizingAlphamapsInterpolatesNormalizedWeightsAndInvalidatesFullMap()
    {
        TerrainData data = new(3, 3);
        data.SetLayerWeight(2, 2, 1, 1f);
        long cursor = data.PaintRevision;
        data.ResizeAlphamaps(5, 5);
        Assert.Equal(0.25f, data.GetLayerWeight(3, 3, 1));
        Assert.Equal(0.75f, data.GetLayerWeight(3, 3, 0));
        Assert.Equal(1f, data.GetLayerWeight(4, 4, 1));
        TerrainDirtyRegion dirty = data.GetPaintDirtyRegionSince(cursor)!.Value;
        Assert.Equal((0, 0, 4, 4), (dirty.MinX, dirty.MinZ, dirty.MaxX, dirty.MaxZ));
    }

    [Fact]
    public void AdditionalLayersSurviveSaveAndLoad()
    {
        TerrainData data = new(3, 3);
        data.ResizeLayers(6);
        data.SetLayerWeight(1, 1, 5, 0.7f);
        using MemoryStream stream = new();
        data.Save(stream);
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal(6, loaded.WeightLayerCount);
        Assert.Equal(0.7f, loaded.GetLayerWeight(1, 1, 5));
        Assert.Equal(0.3f, loaded.GetLayerWeight(1, 1, 0), 5);
    }

    [Fact]
    public void HeightRegionsUseRowMajorCoordinatesAndRejectInvalidWritesAtomically()
    {
        var data = new TerrainData(6, 5);
        float[,] values = { { 1f, 2f, 3f }, { 4f, 5f, 6f } };
        data.SetHeights(2, 1, values);
        Assert.Equal(1f, data.GetHeight(2, 1));
        Assert.Equal(6f, data.GetHeight(4, 2));
        Assert.Equal(0f, data.GetHeight(1, 1));
        Assert.Equal(values.Cast<float>(), data.GetHeights(2, 1, 3, 2).Cast<float>());
        long revision = data.Revision;
        float[,] invalid = { { 100f, float.NaN } };
        Assert.Throws<ArgumentOutOfRangeException>(() => data.SetHeights(2, 1, invalid));
        Assert.Equal(revision, data.Revision);
        Assert.Equal(1f, data.GetHeight(2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => data.GetHeights(5, 1, 2, 1));
    }

    [Fact]
    public void AlphamapRegionsPreserveHeightRevisionsAndRejectInvalidWritesAtomically()
    {
        var data = new TerrainData(5, 5);
        float[,,] values = { { { 0.1f, 0.2f, 0.3f, 0.4f }, { 0f, 0f, 1f, 0f } } };
        data.SetAlphamaps(2, 1, values);
        Assert.Equal(values.Cast<float>(), data.GetAlphamaps(2, 1, 2, 1).Cast<float>());
        Assert.Equal(0, data.GetHeightChunkRevision(0, 0, 4));
        long revision = data.Revision;
        values[0, 0, 0] = 0.5f;
        Assert.Throws<ArgumentException>(() => data.SetAlphamaps(2, 1, values));
        Assert.Equal(revision, data.Revision);
        Assert.Equal(0.1f, data.GetLayerWeight(2, 1, 0));
    }

    [Fact]
    public void SaveAndLoadPreservesDimensionsAndHeights()
    {
        var source = new TerrainData(3, 2);
        source.SetHeight(2, 1, 12.5f);
        source.SetPaint(1, 0, 0.75f);
        using var stream = new MemoryStream();
        source.Save(stream);
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal(3, loaded.Width);
        Assert.Equal(2, loaded.Depth);
        Assert.Equal(12.5f, loaded.GetHeight(2, 1));
        Assert.Equal(0.75f, loaded.GetPaint(1, 0));
        Assert.Equal(0f, loaded.SampleHeight(0.5f, 1f));
    }

    [Fact]
    public void VersionOneDataLoadsWithZeroPaintWeights()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x4E525254u);
            writer.Write(1);
            writer.Write(2);
            writer.Write(2);
            writer.Write(1f);
            writer.Write(2f);
            writer.Write(3f);
            writer.Write(4f);
        }
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal(4f, loaded.GetHeight(1, 1));
        Assert.Equal(0f, loaded.GetPaint(1, 1));
        Assert.Equal(1f, loaded.GetLayerWeight(1, 1, 0));
    }

    [Fact]
    public void VersionTwoPaintMigratesToBaseAndSecondLayer()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x4E525254u);
            writer.Write(2);
            writer.Write(2);
            writer.Write(2);
            writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(0f);
            writer.Write(0f); writer.Write(0.35f); writer.Write(1f); writer.Write(0.8f);
        }
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        Assert.Equal(0.65f, loaded.GetLayerWeight(1, 0, 0), 5);
        Assert.Equal(0.35f, loaded.GetLayerWeight(1, 0, 1), 5);
        Assert.Equal(0f, loaded.GetLayerWeight(1, 0, 2));
        Assert.Equal(0f, loaded.GetLayerWeight(0, 0, 1));
        Assert.Equal(1f, loaded.GetLayerWeight(0, 1, 1));
        Assert.Equal(0.8f, loaded.GetLayerWeight(1, 1, 1));
        Assert.Equal(0.2f, loaded.GetLayerWeight(1, 1, 0), 5);
    }

    [Fact]
    public void LayerWeightsNormalizeAndRoundTripAllLayers()
    {
        var source = new TerrainData(2, 2);
        source.SetLayerWeight(0, 0, 2, 0.4f);
        Assert.Equal(0.6f, source.GetLayerWeight(0, 0, 0));
        source.SetLayerWeight(0, 0, 3, 0.2f);
        AssertWeights(source.GetLayerWeights(0, 0), 0.48f, 0f, 0.32f, 0.2f);
        source.SetLayerWeights(1, 1, (0.1f, 0.2f, 0.3f, 0.4f));
        using var stream = new MemoryStream();
        source.Save(stream);
        stream.Position = 0;
        TerrainData loaded = TerrainData.FromStream(stream);
        AssertWeights(loaded.GetLayerWeights(0, 0), 0.48f, 0f, 0.32f, 0.2f);
        AssertWeights(loaded.GetLayerWeights(1, 1), 0.1f, 0.2f, 0.3f, 0.4f);
    }

    [Fact]
    public void LayerWeightEditsLeaveHeightRevisionsAloneAndTrackDirtyBounds()
    {
        var data = new TerrainData(9, 9);
        data.GetChunkRevision(0, 0, 4);
        data.GetChunkRevision(1, 0, 4);
        Assert.Equal(0, data.GetHeightChunkRevision(0, 0, 4));
        data.SetLayerWeight(1, 1, 2, 0.5f);
        Assert.Equal(1, data.GetChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetChunkRevision(1, 0, 4));
        Assert.Equal(0, data.GetHeightChunkRevision(0, 0, 4));
        data.SetLayerWeight(7, 7, 3, 0.25f);
        Assert.Single(data.DirtyRegions);
        Assert.Equal((1, 1, 7, 7), (data.DirtyRegions[0].MinX, data.DirtyRegions[0].MinZ, data.DirtyRegions[0].MaxX, data.DirtyRegions[0].MaxZ));
        Assert.Equal(0, data.GetHeightChunkRevision(1, 1, 4));
    }

    [Fact]
    public void PaintChangesUpdateLocalChunkRevisions()
    {
        var data = new TerrainData(9, 9);
        data.GetChunkRevision(0, 0, 4);
        data.GetChunkRevision(1, 0, 4);
        data.SetPaint(1, 1, 0.5f);
        Assert.Equal(1, data.GetChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetChunkRevision(1, 0, 4));
    }

    [Fact]
    public void PaintDirtyRegionsUseIndependentRevisionCursorsAndUnionEdits()
    {
        TerrainData data = new(12, 10);
        long firstCursor = data.PaintRevision;
        data.SetPaint(2, 3, 0.25f);
        long secondCursor = data.PaintRevision;
        data.SetPaint(8, 7, 0.5f);

        TerrainDirtyRegion? first = data.GetPaintDirtyRegionSince(firstCursor);
        TerrainDirtyRegion? second = data.GetPaintDirtyRegionSince(secondCursor);
        Assert.Equal((2, 3, 8, 7), (first!.Value.MinX, first.Value.MinZ, first.Value.MaxX, first.Value.MaxZ));
        Assert.Equal((8, 7, 8, 7), (second!.Value.MinX, second.Value.MinZ, second.Value.MaxX, second.Value.MaxZ));
        Assert.Null(data.GetPaintDirtyRegionSince(data.PaintRevision));
    }

    [Fact]
    public void PaintDirtyRegionsIgnoreHeightEditsAndInitialCursorRequestsFullBounds()
    {
        TerrainData data = new(7, 5);
        data.SetHeight(3, 2, 1f);
        Assert.Equal(0, data.PaintRevision);
        Assert.Null(data.GetPaintDirtyRegionSince(data.PaintRevision));

        data.SetPaint(1, 1, 0.5f);
        TerrainDirtyRegion? initial = data.GetPaintDirtyRegionSince(-1);
        Assert.Equal((0, 0, 6, 4), (initial!.Value.MinX, initial.Value.MinZ, initial.Value.MaxX, initial.Value.MaxZ));
        Assert.Equal((1, 1, 1, 1), (data.GetPaintDirtyRegionSince(0)!.Value.MinX,
            data.GetPaintDirtyRegionSince(0)!.Value.MinZ, data.GetPaintDirtyRegionSince(0)!.Value.MaxX,
            data.GetPaintDirtyRegionSince(0)!.Value.MaxZ));
    }

    [Fact]
    public void PaintDirtyRegionHistoryOverflowFallsBackToFullBounds()
    {
        TerrainData data = new(4, 3);
        for (int i = 0; i < 257; i++)
            data.SetPaint(1, 1, (i & 1) == 0 ? 0.25f : 0.5f);

        TerrainDirtyRegion? dirty = data.GetPaintDirtyRegionSince(0);
        Assert.Equal((0, 0, 3, 2), (dirty!.Value.MinX, dirty.Value.MinZ, dirty.Value.MaxX, dirty.Value.MaxZ));
    }

    [Fact]
    public void PaintDirtyRegionAfterLoadUsesReplacementDimensions()
    {
        TerrainData target = new(3, 3);
        long cursor = target.PaintRevision;
        TerrainData replacement = new(8, 6);
        using MemoryStream stream = new();
        replacement.Save(stream);
        stream.Position = 0;

        target.Load(stream);

        TerrainDirtyRegion? dirty = target.GetPaintDirtyRegionSince(cursor);
        Assert.Equal((0, 0, 7, 5), (dirty!.Value.MinX, dirty.Value.MinZ, dirty.Value.MaxX, dirty.Value.MaxZ));
    }

    [Fact]
    public void LoadingIntoExistingDataAdvancesRevisionsAndInvalidatesChunks()
    {
        var target = new TerrainData(5, 5);
        target.SetHeight(0, 0, 1f);
        long before = target.GetChunkRevision(0, 0, 2);
        var replacement = new TerrainData(5, 5);
        replacement.SetHeight(4, 4, 7f);
        using var stream = new MemoryStream();
        replacement.Save(stream);
        stream.Position = 0;

        target.Load(stream);

        Assert.True(target.GetChunkRevision(0, 0, 2) > before);
        Assert.Equal(7f, target.GetHeight(4, 4));
        Assert.Single(target.DirtyRegions);
        Assert.Equal((0, 0, 4, 4), (target.DirtyRegions[0].MinX, target.DirtyRegions[0].MinZ, target.DirtyRegions[0].MaxX, target.DirtyRegions[0].MaxZ));
    }

    [Fact]
    public void HeightChunkRevisionsIgnorePaintAndOnlyTrackAffectedChunks()
    {
        var data = new TerrainData(9, 9);
        Assert.Equal(0, data.GetHeightChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetHeightChunkRevision(1, 0, 4));

        data.SetPaint(1, 1, 0.25f);
        Assert.Equal(0, data.GetHeightChunkRevision(0, 0, 4));

        data.SetHeight(1, 1, 3f);
        Assert.Equal(1, data.GetHeightChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetHeightChunkRevision(1, 0, 4));
    }

    [Fact]
    public void PaintRevisionsIgnoreHeightsAndTrackOnlyChangedChunks()
    {
        TerrainData data = new(9, 9);
        Assert.Equal(0, data.GetPaintChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetPaintChunkRevision(1, 1, 4));
        data.SetHeight(1, 1, 3f);
        Assert.Equal(0, data.GetPaintChunkRevision(0, 0, 4));
        data.SetPaint(1, 1, 0.5f);
        Assert.Equal(1, data.GetPaintChunkRevision(0, 0, 4));
        Assert.Equal(0, data.GetPaintChunkRevision(1, 1, 4));
        long revision = data.GetHeightChunkRevision(0, 0, 4);
        data.SetAlphamaps(0, 0, data.GetAlphamaps(0, 0, 3, 3));
        Assert.Equal(1, data.GetPaintChunkRevision(0, 0, 4));
        Assert.Equal(revision, data.GetHeightChunkRevision(0, 0, 4));
        using MemoryStream stream = new();
        new TerrainData(9, 9).Save(stream);
        stream.Position = 0;
        data.Load(stream);
        Assert.Equal(2, data.GetPaintChunkRevision(0, 0, 4));
        Assert.Equal(2, data.GetPaintChunkRevision(1, 1, 4));
    }

    [Fact]
    public void BoundaryEditsReviseChunksAffectedByNormalHalo()
    {
        var data = new TerrainData(9, 9);
        data.SetHeight(4, 4, 1f);
        Assert.Equal(1, data.GetChunkRevision(0, 0, 4));
        Assert.Equal(1, data.GetChunkRevision(1, 0, 4));
        Assert.Equal(1, data.GetChunkRevision(0, 1, 4));
        Assert.Equal(1, data.GetChunkRevision(1, 1, 4));

        data.SetHeight(1, 1, 2f);
        Assert.Equal(2, data.GetChunkRevision(0, 0, 4));
        Assert.Equal(1, data.GetChunkRevision(1, 0, 4));
        Assert.Equal(1, data.GetChunkRevision(0, 1, 4));
        Assert.Equal(1, data.GetChunkRevision(1, 1, 4));
        Assert.Single(data.DirtyRegions);
        Assert.Equal((1, 1, 4, 4), (data.DirtyRegions[0].MinX, data.DirtyRegions[0].MinZ, data.DirtyRegions[0].MaxX, data.DirtyRegions[0].MaxZ));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 1)]
    public void DimensionsRequireAtLeastTwoSamples(int width, int depth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TerrainData(width, depth));
    }

    private static void AssertWeights((float Layer0, float Layer1, float Layer2, float Layer3) actual, float layer0, float layer1, float layer2, float layer3)
    {
        Assert.Equal(layer0, actual.Layer0, 5);
        Assert.Equal(layer1, actual.Layer1, 5);
        Assert.Equal(layer2, actual.Layer2, 5);
        Assert.Equal(layer3, actual.Layer3, 5);
    }
}
