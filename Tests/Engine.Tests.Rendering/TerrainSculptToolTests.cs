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

    private static void WithTerrain(Action<EditorContext, Terrain, TerrainSculptTool, Handles, string> action)
    {
        var previous = (TerrainSculptTool.Enabled, TerrainSculptTool.Brush, TerrainSculptTool.Preset,
            TerrainSculptTool.Radius, TerrainSculptTool.Strength, TerrainSculptTool.Rotation,
            TerrainSculptTool.SampleHeight, TerrainSculptTool.TargetHeight);
        string root = Directory.CreateTempSubdirectory("terrain-stroke-").FullName;
        try
        {
            var scene = new Scene.Scene("Terrain stroke");
            using var context = new EditorContext(new SceneDocument(new DelegatingSceneHost(scene), scene), root);
            Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
            terrain.Data = new TerrainData(9, 9);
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
                TerrainSculptTool.SampleHeight, TerrainSculptTool.TargetHeight) = previous;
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
