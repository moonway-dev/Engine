using Engine.Assets;
using Engine.Editor;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public class FbxModelLoaderTests
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "triangle.fbx");

    [Fact]
    public void LoadModel_ImportsTrianglePositionsNormalsUvsAndNodeTransform()
    {
        ModelData model = FbxModelLoader.LoadModel(FixturePath);

        Assert.Equal(3, model.Vertices.Length);
        Assert.Equal(3, model.Indices.Length);
        Assert.All(model.Indices, index => Assert.InRange(index, 0u, (uint)model.Vertices.Length - 1));
        Assert.All(model.Vertices, vertex => Assert.Equal(1f, vertex.Normal.Length, 4));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(1f, 1f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0f, 1f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0f, 0f));
        Assert.All(model.Vertices, vertex => Assert.InRange(vertex.Position.X, 9.999f, 11.001f));
        Assert.Single(model.Parts);
        Assert.Equal("TriangleNode", model.Parts[0].Name);
        Assert.Equal(0, model.Parts[0].FirstIndex);
        Assert.Equal(3, model.Parts[0].IndexCount);
        var extracted = model.ExtractPart(model.Parts[0].Id);
        Assert.Equal(3, extracted.Vertices.Length);
        Assert.Equal(3, extracted.Indices.Length);
    }

    [Fact]
    public void LoadModel_CancelledImportStopsBeforeNativeImport()
    {
        Assert.Throws<OperationCanceledException>(() => FbxModelLoader.LoadModel(FixturePath, new CancellationToken(true)));
    }

    [Fact]
    public void WarmFbxImportInstantiatesNestedNodesWithLocalGeometry()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "hierarchy.fbx");
        string directory = Path.Combine(Path.GetTempPath(), "EngineFbxCacheTests", Guid.NewGuid().ToString("N"));
        try
        {
            ModelData cold = ModelCache.Load(source, directory, out _);
            ModelData model = ModelCache.Load(source, directory, out bool cacheHit);
            Assert.True(cacheHit);
            Assert.Equal(cold.Nodes, model.Nodes);
            Assert.Equal(cold.Parts, model.Parts);

            Scene.Scene scene = new("Import");
            GameObject root = scene.CreateObject("Model");
            root.Transform.LocalPosition = new Vector3(100f, 0f, 0f);
            EditorOverlay.InstantiateModel(scene, root, "hierarchy.fbx", model);

            GameObject group = Assert.Single(root.Children);
            GameObject child = Assert.Single(group.Children);
            GameObject grandchild = Assert.Single(child.Children);
            Assert.Equal("Group", group.Name);
            Assert.Equal("Child", child.Name);
            Assert.Equal("Grandchild", grandchild.Name);
            Assert.Equal(new Vector3(10f, 0f, 0f), group.Transform.LocalPosition);
            Assert.Equal(new Vector3(2f, 3f, 1f), group.Transform.LocalScale);
            Assert.Equal(new Vector3(1f, 2f, 0f), child.Transform.LocalPosition);
            Assert.Equal(new Vector3(3f, 0f, 1f), grandchild.Transform.LocalPosition);
            Assert.InRange(Vector3.Distance(new Vector3(104f, 8f, 1f), grandchild.Transform.Position), 0f, 0.001f);
            Assert.Null(group.GetComponent<MeshRenderer>());
            Assert.Null(child.GetComponent<MeshRenderer>());

            MeshRenderer renderer = grandchild.GetComponent<MeshRenderer>()!;
            ModelPart part = Assert.Single(model.Parts);
            Assert.Equal(part.LocalId, Assert.Single(renderer.Parts).PartId);
            var (localVertices, localIndices) = model.ExtractPart(renderer.Parts[0].PartId);
            var (bakedVertices, bakedIndices) = model.ExtractPart(part.Id);
            Assert.Contains(localVertices, vertex => vertex.Position == Vector3.Zero);
            Assert.All(bakedVertices, vertex => Assert.InRange(vertex.Position.X, 0.999f, 4.001f));
            Assert.Equal(bakedIndices, localIndices);
            for (int i = 0; i < localVertices.Length; i++)
            {
                Vector3 world = Vector3.TransformPoint(localVertices[i].Position, grandchild.Transform.WorldMatrix);
                Vector3 expected = bakedVertices[i].Position + root.Transform.Position;
                Assert.InRange(Vector3.Distance(expected, world), 0f, 0.001f);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void MeshPayloadPartsShareTheLogicalOwnerAndKeepTheirTransformAfterRoundTrip()
    {
        ModelData model = FbxModelLoader.LoadModel(FixturePath);
        ModelPart part = Assert.Single(model.Parts) with { NodeIndex = 2 };
        model = model with
        {
            Nodes =
            [
                new("Door", -1, new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.One),
                new("mesh_Door_$AssimpFbx$_GeometricTranslation", 0, new Vector3(0f, 3f, 0f), Quaternion.Identity, Vector3.One),
                new("mesh_Door", 1, new Vector3(0f, 0f, 4f), Quaternion.Identity, Vector3.One),
            ],
            Parts = [part, part with { Id = "Door#1" }],
        };
        Scene.Scene scene = new("Import");
        scene.ComponentRegistry.Register(static () => new MeshRenderer());
        GameObject root = scene.CreateObject("Model");
        EditorOverlay.InstantiateModel(scene, root, "door.fbx", model);

        Scene.Scene restored = SceneManager.FromJson(scene.ToJson(), scene.ComponentRegistry);
        GameObject door = restored.FindByName("Door")!;
        GameObject geometry = restored.FindByName("mesh_Door")!;
        MeshRenderer renderer = Assert.Single(door.Components.OfType<MeshRenderer>());
        Assert.Equal(model.Parts.Select(part => part.LocalId), renderer.Parts.Select(part => part.PartId));
        Assert.All(renderer.Parts, part => Assert.Same(geometry, part.MeshTransform.Resolve(restored)));
        Assert.Equal(new Vector3(2f, 3f, 4f), geometry.Transform.Position);
        Assert.Empty(geometry.Components);
    }

    [Fact]
    public void ModelCache_ColdAndWarmLoadsUseFbxImporter()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineFbxCacheTests", Guid.NewGuid().ToString("N"));
        try
        {
            ModelData cold = ModelCache.Load(FixturePath, directory, out bool first);
            ModelData warm = ModelCache.Load(FixturePath, directory, out bool second);

            Assert.False(first);
            Assert.True(second);
            Assert.Equal(cold.Indices, warm.Indices);
            Assert.Equal(cold.Parts, warm.Parts);
            Assert.Equal(cold.Vertices.Select(vertex => vertex.Position), warm.Vertices.Select(vertex => vertex.Position));
            Assert.Equal(cold.Vertices.Select(vertex => vertex.UV), warm.Vertices.Select(vertex => vertex.UV));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}
