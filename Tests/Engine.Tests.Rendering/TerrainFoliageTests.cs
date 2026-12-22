using System.Buffers.Binary;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainFoliageTests
{
    [Fact]
    public void FoliageRoundTripsWithAssetsAndLoadsVersionSevenWithoutFoliage()
    {
        TerrainData data = new(9, 9);
        data.SetHeight(2, 3, 4f);
        data.SetPaint(2, 3, 0.5f);
        using MemoryStream stream = new();
        data.Save(stream);
        byte[] versionSeven = stream.ToArray()[..^8];
        BinaryPrimitives.WriteInt32LittleEndian(versionSeven.AsSpan(4), 7);
        TerrainData legacy = TerrainData.FromStream(new MemoryStream(versionSeven));
        Assert.Empty(legacy.FoliagePrototypes);
        Assert.Equal(4f, legacy.GetHeight(2, 3));
        Assert.Equal(0.5f, legacy.GetPaint(2, 3));

        TerrainFoliagePrototype mesh = new(Guid.NewGuid(), TerrainFoliageKind.StaticMesh,
            new AssetReference("guid:de305d54-75b4-431b-adb2-eb6b9e546014"), new AssetReference("Materials/oak.mat"));
        TerrainFoliagePrototype texture = new(Guid.NewGuid(), TerrainFoliageKind.Texture, Texture: new AssetReference("Textures/grass.png"),
            Width: 0.4f, Height: 0.3f, AlphaCutoff: 0.7f, Seed: -19);
        data.SetFoliagePrototype(mesh);
        data.SetFoliagePrototype(texture);
        data.SetFoliageDensityBlock(texture.Id, 2, 3, DenseBlock(7));
        stream.SetLength(0);
        data.Save(stream);
        stream.Position = 0;
        TerrainData restored = TerrainData.FromStream(stream);
        Assert.Equal(mesh, restored.GetFoliagePrototype(mesh.Id));
        Assert.Equal(texture, restored.GetFoliagePrototype(texture.Id));
        Assert.Equal(new[] { mesh.Mesh, mesh.Material, texture.Texture }, restored.GetFoliageAssetReferences().ToArray());
        Assert.Equal(DenseBlock(7), restored.GetFoliageDensityBlock(texture.Id, 2, 3));
        Assert.False(restored.IsModified);
    }

    [Fact]
    public void DensityKeepsExistingCandidatesAndAnchorsToTerrainTriangles()
    {
        TerrainData data = new(65, 65);
        TerrainFoliagePrototype p = new(Guid.Parse("e161f5fd-f9f1-4e17-8df5-258f06c35cac"), TerrainFoliageKind.StaticMesh,
            MinScale: 0.5f, MaxScale: 2f, RotationRange: 90f, InstancesPerCell: 8, Seed: 12);
        data.SetFoliagePrototype(p);
        data.SetHeight(1, 1, 1f);
        Assert.Equal(0f, data.SampleTriangleHeight(0.25f / 64f, 0.25f / 64f));
        Assert.Equal(0.0625f, data.SampleHeight(0.25f / 64f, 0.25f / 64f));
        byte[] densities = DenseBlock(1);
        densities[0] = 127;
        data.SetFoliageDensityBlock(p.Id, 0, 0, densities);
        List<TerrainFoliageInstance> instances = [];
        Build();
        TerrainFoliageInstance[] original = instances.ToArray();
        Assert.InRange(original.Length, 3, 4);
        Build();
        Assert.Equal(original, instances.ToArray());
        densities[0] = 255;
        data.SetFoliageDensityBlock(p.Id, 0, 0, densities);
        Build();
        Assert.Equal(8, instances.Count);
        Assert.Equal(original, instances.Take(original.Length).ToArray());
        Assert.True(instances.Select(item => item.PositionScale.W).Distinct().Count() > 1);
        Assert.True(instances.Select(item => item.RotationSize.X).Distinct().Count() > 1);
        Assert.All(instances, instance =>
        {
            Vector4 point = instance.PositionScale;
            Assert.InRange(point.W, 0.5f, 2f);
            Assert.InRange(instance.RotationSize.X, -0.708f, 0.708f);
            Assert.Equal(data.SampleTriangleHeight(point.X / 64f, point.Z / 64f) * 10f, point.Y);
        });
        Build(35);
        Assert.NotEqual(original[0], instances[0]);

        void Build(uint tileSeed = 5) => TerrainFoliagePlacement.Build(data, p, 0, 0, 64f, 64f, 10f, tileSeed, instances, out _, out _);
    }

    [Fact]
    public void DensityAndHeightRevisionsRemainLocalAndVisibilityChecksBothBounds()
    {
        TerrainData data = new(129, 129);
        TerrainFoliagePrototype prototype = new(Guid.NewGuid(), TerrainFoliageKind.Texture);
        data.SetFoliagePrototype(prototype);
        long heights = data.GetHeightChunkRevision(0, 0, 32);
        data.SetFoliageDensityBlock(prototype.Id, 0, 0, DenseBlock(1));
        Assert.True(data.FoliageDensityRevision(prototype.Id, 0, 0) > 0);
        Assert.Equal(0, data.FoliageDensityRevision(prototype.Id, 1, 0));
        Assert.Equal(heights, data.GetHeightChunkRevision(0, 0, 32));
        data.SetHeight(8, 3, 10f);
        Assert.True(data.FoliageHeightRevision(0, 0) > 0);
        Assert.True(data.FoliageHeightRevision(1, 0) > 0);
        Assert.Equal(0, data.FoliageHeightRevision(2, 0));
        data.SetFoliageDensityBlock(prototype.Id, 0, 0, DenseBlock(0));
        Assert.Empty(data.GetFoliageBlocks(prototype.Id));

        Vector3 min = new(-0.5f, -0.5f, 0.1f), max = new(0.5f, 0.5f, 0.9f);
        Assert.True(RendererModule.IsFoliageChunkVisible(min, max, Matrix4x4.Identity, Matrix4x4.Identity, Vector3.Zero, 2f));
        Assert.False(RendererModule.IsFoliageChunkVisible(min, max, Matrix4x4.Identity, Matrix4x4.Identity, new Vector3(10f, 0f, 0f), 2f));
        Matrix4x4 offscreen = Matrix4x4.CreateTranslation(new Vector3(3f, 0f, 0f));
        Assert.False(RendererModule.IsFoliageChunkVisible(min, max, offscreen, offscreen, Vector3.Zero, 5f));
    }

    internal static byte[] DenseBlock(int cells)
    {
        byte[] density = new byte[TerrainData.FoliageBlockSize * TerrainData.FoliageBlockSize];
        density.AsSpan(0, cells).Fill(byte.MaxValue);
        return density;
    }
}
