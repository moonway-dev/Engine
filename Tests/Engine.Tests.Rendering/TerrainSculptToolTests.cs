using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

[CollectionDefinition("Terrain painting", DisableParallelization = true)]
public sealed class TerrainPaintingCollection;

[Collection("Terrain painting")]
public sealed class TerrainSculptToolTests
{
    [Theory]
    [InlineData(0.00000008f)]
    [InlineData(0.00000004f)]
    [InlineData(0.00000001f)]
    public void ErasingNearlyOpaqueLayerPreservesNormalizedWeights(float remainingWeight)
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            TerrainSculptTool.Brush = TerrainBrush.Paint;
            TerrainSculptTool.PaintLayer = 1;
            terrain.Layer1Material = new AssetReference("blue.mat");
            float[,,] weights = new float[1, 1, 4];
            weights[0, 0, 0] = remainingWeight;
            weights[0, 0, 1] = MathF.BitDecrement(1f);
            terrain.Data!.SetAlphamaps(8, 8, weights);
            tool.Update(terrain, handles, true, true, true, false, true);
            tool.Update(terrain, handles, true, false, false, false, true);
            Assert.Equal((1f, 0f, 0f, 0f), terrain.Data.GetLayerWeights(8, 8));
            using (FileStream stream = File.OpenRead(path))
                Assert.Equal((1f, 0f, 0f, 0f), TerrainData.FromStream(stream).GetLayerWeights(8, 8));
            Assert.True(context.Undo());
            Assert.Equal(remainingWeight, terrain.Data.GetLayerWeight(8, 8, 0));
            Assert.True(context.Redo());
            Assert.Equal((1f, 0f, 0f, 0f), terrain.Data.GetLayerWeights(8, 8));
        });
    }

    [Fact]
    public void SmoothingAcrossTileBoundaryUsesSameSourceForBothTiles()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.TileGroup = "ground";
            Terrain neighbor = terrain.Scene.CreateObject("Neighbor").AddComponent<Terrain>();
            neighbor.Data = new TerrainData(9, 9);
            neighbor.SizeX = neighbor.SizeZ = 8;
            neighbor.Transform.Position = new Vector3(8, 0, 0);
            neighbor.TileGroup = "ground";
            neighbor.HeightDataAsset = new AssetReference(Path.Combine(Path.GetDirectoryName(path)!, "neighbor.terrain"));
            terrain.Data!.SetHeight(7, 4, 9);
            TerrainSculptTool.Brush = TerrainBrush.Smooth;
            handles.Origin = new Vector3(8, 20, 4);
            tool.Update(terrain, handles, true, true, true, false);
            Assert.Equal(1f, terrain.Data.GetHeight(8, 4), 5);
            Assert.Equal(terrain.Data.GetHeight(8, 4), neighbor.Data.GetHeight(0, 4), 5);
            tool.Cancel();
            Assert.Equal(0f, terrain.Data.GetHeight(8, 4));
            Assert.Equal(0f, neighbor.Data.GetHeight(0, 4));
        });
    }

    [Fact]
    public void StrokeAcrossTileBoundarySavesAndUndoesBothTiles()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.TileGroup = "ground";
            Terrain neighbor = terrain.Scene.CreateObject("Neighbor").AddComponent<Terrain>();
            neighbor.Data = new TerrainData(9, 9);
            neighbor.SizeX = neighbor.SizeZ = 8;
            neighbor.Transform.Position = new Vector3(8, 0, 0);
            neighbor.TileGroup = "ground";
            string neighborPath = Path.Combine(Path.GetDirectoryName(path)!, "neighbor.terrain");
            neighbor.HeightDataAsset = new AssetReference(neighborPath);
            using (FileStream stream = File.Create(neighborPath)) neighbor.Data.Save(stream);
            handles.Origin = new Vector3(8, 20, 4);
            tool.Update(terrain, handles, true, true, true, false);
            tool.Update(terrain, handles, true, false, false, false);
            Assert.Equal(1f, terrain.Data!.GetHeight(8, 4));
            Assert.Equal(1f, neighbor.Data.GetHeight(0, 4));
            Assert.Equal(1, context.History.UndoCount);
            using (FileStream stream = File.OpenRead(neighborPath))
                Assert.Equal(1f, TerrainData.FromStream(stream).GetHeight(0, 4));
            Assert.True(context.Undo());
            Assert.Equal(0f, terrain.Data.GetHeight(8, 4));
            Assert.Equal(0f, neighbor.Data.GetHeight(0, 4));
            Assert.True(context.Redo());
            Assert.Equal(1f, terrain.Data.GetHeight(8, 4));
            Assert.Equal(1f, neighbor.Data.GetHeight(0, 4));
        });
    }

    [Fact]
    public void FoliageBrushPaintsAndErasesBothTilesWithUndoRedoAndCancel()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.TileGroup = "foliage";
            Terrain neighbor = terrain.Scene.CreateObject("Neighbor").AddComponent<Terrain>();
            neighbor.Data = new TerrainData(9, 9);
            neighbor.SizeX = neighbor.SizeZ = 8;
            neighbor.Transform.Position = new Vector3(8, 0, 0);
            neighbor.TileGroup = terrain.TileGroup;
            string neighborPath = Path.Combine(Path.GetDirectoryName(path)!, "foliage-neighbor.terrain");
            neighbor.HeightDataAsset = new AssetReference(neighborPath);
            neighbor.Data.SaveFile(neighborPath);
            TerrainFoliagePrototype prototype = new(Guid.NewGuid(), TerrainFoliageKind.Texture, Texture: new AssetReference("grass.png"));
            terrain.Data!.SetFoliagePrototype(prototype);
            terrain.Data.SaveFile(path);
            TerrainSculptTool.Brush = TerrainBrush.Foliage;
            TerrainSculptTool.FoliagePrototype = prototype.Id;
            TerrainSculptTool.Preset = TerrainBrushPreset.Hard;
            TerrainSculptTool.Strength = 1f;
            TerrainSculptTool.Radius = 1f;
            handles.Origin = new Vector3(8, 20, 4);
            tool.Update(terrain, handles, true, true, true, false);
            Assert.NotEmpty(terrain.Data.GetFoliageBlocks(prototype.Id));
            Assert.NotEmpty(neighbor.Data.GetFoliageBlocks(prototype.Id));
            tool.Update(terrain, handles, true, false, true, true);
            Assert.Empty(terrain.Data.GetFoliageBlocks(prototype.Id));
            Assert.Null(neighbor.Data.GetFoliagePrototype(prototype.Id));
            Assert.False(neighbor.Data.IsModified);
            Assert.Equal(0, context.History.UndoCount);

            Stroke(false);
            using (FileStream stream = File.OpenRead(neighborPath))
                Assert.NotEmpty(TerrainData.FromStream(stream).GetFoliageBlocks(prototype.Id));
            Assert.True(context.Undo());
            Assert.Empty(terrain.Data.GetFoliageBlocks(prototype.Id));
            Assert.Null(neighbor.Data.GetFoliagePrototype(prototype.Id));
            Assert.True(context.Redo());
            Assert.NotEmpty(neighbor.Data.GetFoliageBlocks(prototype.Id));
            Stroke(true);
            Assert.Empty(terrain.Data.GetFoliageBlocks(prototype.Id));
            Assert.Empty(neighbor.Data.GetFoliageBlocks(prototype.Id));
            Assert.True(context.Undo());
            Assert.NotEmpty(terrain.Data.GetFoliageBlocks(prototype.Id));
            Assert.NotEmpty(neighbor.Data.GetFoliageBlocks(prototype.Id));
            Assert.True(context.Redo());
            Assert.Empty(neighbor.Data.GetFoliageBlocks(prototype.Id));

            void Stroke(bool erase)
            {
                tool.Update(terrain, handles, true, true, true, false, erase);
                tool.Update(terrain, handles, true, false, false, false, erase);
            }
        });
    }

    [Fact]
    public void TextureResolutionAllowsPaintingBetweenHeightVerticesAndUndoRedo()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.TextureResolution = 64;
            TerrainSculptTool.Brush = TerrainBrush.Paint;
            TerrainSculptTool.PaintLayer = 1;
            TerrainSculptTool.Radius = 0.08f;
            terrain.Layer1Material = new AssetReference("blue.mat");
            handles.Origin = new(30f / 63f * 8f, 20f, 31f / 63f * 8f);
            long heightRevision = terrain.Data!.GetHeightChunkRevision(0, 0, 8);
            tool.Update(terrain, handles, true, true, true, false);
            tool.Update(terrain, handles, true, false, false, false);
            Assert.Equal((64, 64), (terrain.Data.AlphamapWidth, terrain.Data.AlphamapDepth));
            Assert.Equal(1f, terrain.Data.GetLayerWeight(30, 31, 1));
            Assert.Equal(0f, terrain.Data.GetLayerWeight(31, 31, 1));
            Assert.Equal(heightRevision, terrain.Data.GetHeightChunkRevision(0, 0, 8));
            using (FileStream stream = File.OpenRead(path))
                Assert.Equal(1f, TerrainData.FromStream(stream).GetLayerWeight(30, 31, 1));
            Assert.True(context.Undo());
            Assert.Equal(0f, terrain.Data.GetLayerWeight(30, 31, 1));
            Assert.True(context.Redo());
            Assert.Equal(1f, terrain.Data.GetLayerWeight(30, 31, 1));
        });
    }

    [Fact]
    public void PaintUndoRestoresStrokeCoordinatesAfterAlphamapResize()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.TextureResolution = 64;
            TerrainSculptTool.Brush = TerrainBrush.Paint;
            TerrainSculptTool.PaintLayer = 1;
            TerrainSculptTool.Radius = 0.08f;
            terrain.Layer1Material = new AssetReference("blue.mat");
            handles.Origin = new(50f / 63f * 8f, 20f, 51f / 63f * 8f);
            tool.Update(terrain, handles, true, true, true, false);
            tool.Update(terrain, handles, true, false, false, false);
            terrain.Data!.ResizeAlphamaps(16, 16);
            Assert.True(context.Undo());
            Assert.Equal((64, 64), (terrain.Data.AlphamapWidth, terrain.Data.AlphamapDepth));
            Assert.Equal(0f, terrain.Data.GetLayerWeight(50, 51, 1));
            Assert.True(context.Redo());
            Assert.Equal(1f, terrain.Data.GetLayerWeight(50, 51, 1));
            using FileStream stream = File.OpenRead(path);
            Assert.Equal(1f, TerrainData.FromStream(stream).GetLayerWeight(50, 51, 1));
        });
    }

    [Fact]
    public void ScaledTerrainStrokeSavesAndUndoesAsOneCommand()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            terrain.Transform.LocalScale = new Vector3(2f, 1f, 2f);
            terrain.HeightScale = 4f;
            handles.Origin = new(8f, 20f, 8f);
            Assert.True(tool.Update(terrain, handles, true, true, true, false));
            tool.Update(terrain, handles, true, false, false, false);
            Assert.Equal(0.25f, terrain.Data!.GetHeight(4, 4));
            Assert.Equal(0f, terrain.Data.GetHeight(5, 4));
            Assert.Equal(1, context.History.UndoCount);
            using (FileStream stream = File.OpenRead(path))
                Assert.Equal(0.25f, TerrainData.FromStream(stream).GetHeight(4, 4));
            Assert.True(context.Undo());
            Assert.Equal(0f, terrain.Data.GetHeight(4, 4));
            Assert.True(context.Redo());
            Assert.Equal(0.25f, terrain.Data.GetHeight(4, 4));
        });
    }

    [Fact]
    public void ReverseStrokeAndCancelRestoreHeightWithoutCreatingUndo()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            tool.Update(terrain, handles, true, true, true, false, true);
            Assert.Equal(-1f, terrain.Data!.GetHeight(4, 4));
            tool.Update(terrain, handles, false, false, true, true);
            Assert.Equal(0f, terrain.Data.GetHeight(4, 4));
            Assert.Equal(0, context.History.UndoCount);
        });
    }

    [Fact]
    public void SetHeightUsesExplicitHeightAndCanBeCancelled()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            TerrainSculptTool.Brush = TerrainBrush.Flatten;
            TerrainSculptTool.SampleHeight = false;
            TerrainSculptTool.TargetHeight = 12f;
            terrain.HeightScale = 3f;
            tool.Update(terrain, handles, true, true, true, false);
            Assert.Equal(4f, terrain.Data!.GetHeight(4, 4));
            tool.Cancel();
            Assert.Equal(0f, terrain.Data.GetHeight(4, 4));
        });
    }

    [Fact]
    public void HeightStampMarksOneRegionAndEditingEndsOnCommitOrCancel()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            long revision = terrain.Data!.Revision;
            tool.Update(terrain, handles, true, true, true, false);
            Assert.True(terrain.IsEditing);
            Assert.Equal(revision + 1, terrain.Data.Revision);
            tool.Update(terrain, handles, true, false, false, false);
            Assert.False(terrain.IsEditing);
            tool.Update(terrain, handles, true, true, true, false);
            Assert.True(terrain.IsEditing);
            tool.Cancel();
            Assert.False(terrain.IsEditing);
        });
    }

    [Fact]
    public void PreviewMatchesMaskOpacityAndSurfaceWithoutChangingData()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            TerrainSculptTool.Preset = TerrainBrushPreset.Soft;
            TerrainSculptTool.Strength = 0.8f;
            terrain.HeightScale = 3f;
            terrain.Transform.LocalScale = new(2f, 1f, 2f);
            for (int z = 0; z < terrain.Data!.Depth; z++)
                for (int x = 0; x < terrain.Data.Width; x++)
                    terrain.Data.SetHeight(x, z, x * 0.1f);
            handles.Origin = new(8f, 20f, 8f);
            long revision = terrain.Data.Revision;
            tool.Update(terrain, handles, true, false, false, false);
            Assert.NotEmpty(handles.Preview);
            float maximum = handles.Preview.Max(vertex => vertex.Color.A);
            Assert.InRange(maximum, 0.49f, 0.53f);
            Assert.Contains(handles.Preview, vertex => vertex.Color.A < maximum * 0.3f);
            Assert.All(handles.Preview, vertex =>
            {
                Assert.InRange(vertex.Position.X, 0f, 16f);
                Assert.InRange(vertex.Position.Z, 0f, 16f);
                Assert.InRange(MathF.Abs(vertex.Position.X * 0.15f + 0.01f - vertex.Position.Y), 0f, 0.00001f);
            });
            handles.Preview.Clear();
            TerrainSculptTool.Strength = 0.2f;
            tool.Update(terrain, handles, true, false, false, false);
            Assert.Equal(maximum * 0.25f, handles.Preview.Max(vertex => vertex.Color.A), 5);
            Assert.Equal(revision, terrain.Data.Revision);
        });
    }

    [Fact]
    public void CustomPreviewAndStampUseSameRotatedAlphaMask()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            byte[] image = new byte[18 + 16];
            image[2] = 2;
            image[12] = image[14] = 2;
            image[16] = 32;
            image[17] = 0x28;
            byte[] pixels = [255, 255, 255, 0, 255, 255, 255, 255, 255, 255, 255, 128, 0, 0, 0, 255];
            pixels.CopyTo(image, 18);
            string texture = Path.Combine(Path.GetDirectoryName(path)!, "mask.tga");
            File.WriteAllBytes(texture, image);
            TerrainSculptTool.BrushTexture = context.Materials.GetReference(texture);
            TerrainSculptTool.Preset = TerrainBrushPreset.Texture;
            TerrainSculptTool.Radius = 2f;
            TerrainSculptTool.Rotation = 90f;
            TerrainSculptTool.Strength = 0.4f;
            TerrainBrushMask mask = TerrainBrushMask.Load(context, TerrainSculptTool.BrushTexture);
            tool.Update(terrain, handles, true, true, true, false);
            Assert.All(handles.Preview, vertex =>
            {
                float u = (vertex.Position.X - 4f) / 4f + 0.5f;
                float v = (vertex.Position.Z - 4f) / 4f + 0.5f;
                Assert.InRange(MathF.Abs(mask.Sample(u, v, 90f) * 0.4f * 0.65f - vertex.Color.A), 0f, 0.00001f);
            });
            Assert.NotEmpty(handles.Preview);
            for (int z = 2; z <= 6; z++)
                for (int x = 2; x <= 6; x++)
                {
                    float expected = mask.Sample((x - 4f) / 4f + 0.5f, (z - 4f) / 4f + 0.5f, 90f) * 0.4f;
                    Assert.InRange(MathF.Abs(expected - terrain.Data!.GetHeight(x, z)), 0f, 0.00001f);
                }
            tool.Cancel();
        });
    }

    [Fact]
    public void AssignedTextureLayerStrokePaintsErasesAndPersistsThroughUndoRedo()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            TerrainSculptTool.Brush = TerrainBrush.Paint;
            TerrainSculptTool.PaintLayer = 1;
            TerrainSculptTool.Strength = 0.4f;
            terrain.Layer1Material = new AssetReference("blue.mat");
            long heightRevision = terrain.Data!.GetHeightChunkRevision(0, 0, 8);
            tool.Update(terrain, handles, true, true, true, false);
            Assert.Equal(0.4f, terrain.Data.GetLayerWeight(8, 8, 1), 5);
            tool.Update(terrain, handles, true, false, false, false);
            using (FileStream stream = File.OpenRead(path))
                Assert.Equal(0.4f, TerrainData.FromStream(stream).GetLayerWeight(8, 8, 1), 5);
            Assert.True(context.Undo());
            Assert.Equal(0f, terrain.Data.GetLayerWeight(8, 8, 1));
            Assert.True(context.Redo());
            Assert.Equal(0.4f, terrain.Data.GetLayerWeight(8, 8, 1), 5);
            tool.Update(terrain, handles, true, true, true, false, true);
            tool.Update(terrain, handles, true, false, false, false, true);
            Assert.Equal(0f, terrain.Data.GetLayerWeight(8, 8, 1));
            Assert.Equal(heightRevision, terrain.Data.GetHeightChunkRevision(0, 0, 8));
        });
    }

    [Fact]
    public void PaintStrokeLeavesHeightsUnchangedAndRestoresNormalizedWeights()
    {
        WithTerrain((context, terrain, tool, handles, path) =>
        {
            TerrainSculptTool.Brush = TerrainBrush.Paint;
            TerrainSculptTool.PaintLayer = 0;
            terrain.Data!.SetLayerWeight(8, 8, 1, 1f);
            long heightRevision = terrain.Data.GetHeightChunkRevision(0, 0, 8);
            tool.Update(terrain, handles, true, true, true, false);
            tool.Update(terrain, handles, true, false, false, false);
            Assert.Equal((1f, 0f, 0f, 0f), terrain.Data.GetLayerWeights(8, 8));
            Assert.Equal(heightRevision, terrain.Data.GetHeightChunkRevision(0, 0, 8));
            Assert.True(context.Undo());
            Assert.Equal((0f, 1f, 0f, 0f), terrain.Data.GetLayerWeights(8, 8));
        });
    }

    private static void WithTerrain(Action<EditorContext, Terrain, TerrainSculptTool, Handles, string> action)
    {
        var previous = (TerrainSculptTool.Enabled, TerrainSculptTool.Brush, TerrainSculptTool.Preset,
            TerrainSculptTool.Radius, TerrainSculptTool.Strength, TerrainSculptTool.Rotation,
            TerrainSculptTool.SampleHeight, TerrainSculptTool.TargetHeight, TerrainSculptTool.PaintLayer, TerrainSculptTool.BrushTexture);
        string root = Directory.CreateTempSubdirectory("terrain-stroke-").FullName;
        try
        {
            var scene = new Scene.Scene("Terrain stroke");
            using var context = new EditorContext(new SceneDocument(new DelegatingSceneHost(scene), scene), root);
            Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
            terrain.Data = new TerrainData(9, 9);
            terrain.TextureResolution = 16;
            terrain.Data.ResizeAlphamaps(16, 16);
            terrain.SizeX = terrain.SizeZ = 8f;
            string path = Path.Combine(root, "test.terrain");
            using (FileStream stream = File.Create(path))
                terrain.Data.Save(stream);
            terrain.HeightDataAsset = context.Materials.GetReference(path);
            TerrainSculptTool.Enabled = true;
            TerrainSculptTool.Brush = TerrainBrush.Raise;
            TerrainSculptTool.Preset = TerrainBrushPreset.Hard;
            TerrainSculptTool.Radius = 1.5f;
            TerrainSculptTool.Strength = 1f;
            TerrainSculptTool.Rotation = 0f;
            var tool = new TerrainSculptTool(context);
            try { action(context, terrain, tool, new Handles(), path); }
            finally { tool.Cancel(); }
        }
        finally
        {
            (TerrainSculptTool.Enabled, TerrainSculptTool.Brush, TerrainSculptTool.Preset,
                TerrainSculptTool.Radius, TerrainSculptTool.Strength, TerrainSculptTool.Rotation,
                TerrainSculptTool.SampleHeight, TerrainSculptTool.TargetHeight, TerrainSculptTool.PaintLayer, TerrainSculptTool.BrushTexture) = previous;
            Directory.Delete(root, true);
        }
    }

    private sealed class Handles : SceneHandles
    {
        internal Vector3 Origin = new(4f, 20f, 4f);
        public override Vector3 RayOrigin => Origin;
        public override Vector3 RayDirection => -Vector3.Up;
        public override bool IsDragging => false;
        public override bool IsActive(string id) => false;
        public override float GetHandleSize(Vector3 position, float pixels = 90f) => 1f;
        public override void FilledTriangle(Vector3 a, Vector3 b, Vector3 c, Color colorA, Color colorB, Color colorC)
        {
            Preview.Add((a, colorA));
            Preview.Add((b, colorB));
            Preview.Add((c, colorC));
        }
        internal readonly List<(Vector3 Position, Color Color)> Preview = [];
        public override void Line(Vector3 start, Vector3 end, float width = 2f) { }
        public override void Circle(Vector3 center, Vector3 normal, float radius, float width = 2f) { }
        public override void Arrow(Vector3 start, Vector3 end) { }
        public override void Cube(Vector3 center, Quaternion rotation, float size) { }
        public override Vector3 Slider(string id, Vector3 position, Vector3 direction, float size = 0f, HandleCap cap = HandleCap.Arrow) => position;
        public override Vector3 PlaneHandle(string id, Vector3 position, Vector3 normal, float size = 0f) => position;
        public override Quaternion RotationHandle(string id, Vector3 center, Vector3 axis, Quaternion rotation, float radius = 0f) => rotation;
        public override void SetValue<T>(string member, T value) { }
    }
}
