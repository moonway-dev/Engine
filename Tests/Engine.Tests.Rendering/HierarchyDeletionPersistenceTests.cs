using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Scene;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Rendering;

public sealed class HierarchyDeletionPersistenceTests
{
    [Fact]
    public void DeletePrefabChildAndOrdinaryRootPersistsThroughSaveAndOpen()
    {
        string path = Path.Combine(Path.GetTempPath(), $"scene-deletion-{Guid.NewGuid():N}.scene");
        try
        {
            var source = new SceneModel("Prefab source");
            var sourceRoot = source.CreateObject("Prefab root");
            var sourceChild = source.CreateObject("Deleted child", sourceRoot);
            source.CreateObject("Deleted grandchild", sourceChild);
            source.CreateObject("Kept child", sourceRoot);
            var prefab = PrefabAsset.Capture(sourceRoot, "prefabs/test.prefab");
            var scene = new SceneModel("Scene");
            var instance = prefab.Instantiate(scene);
            var deleted = Assert.Single(instance.Children, child => child.Name == "Deleted child");
            Guid deletedId = deleted.Id;
            Guid grandchildId = deleted.Children[0].Id;
            var ordinary = scene.CreateObject("Deleted root");
            Guid ordinaryId = ordinary.Id;
            var host = new DelegatingSceneHost(scene);
            using var document = new SceneDocument(host, scene);
            var hierarchy = new HierarchyCommands(document);
            Assert.True(hierarchy.Delete(deleted));
            Assert.True(hierarchy.Delete(ordinary));
            document.SaveAs(path);
            document.Open(path);
            Assert.Null(document.Scene.FindById(deletedId));
            Assert.Null(document.Scene.FindById(grandchildId));
            Assert.Null(document.Scene.FindById(ordinaryId));
            Assert.NotNull(document.Scene.FindByName("Kept child"));
            Assert.NotNull(document.Scene.FindByName("Prefab root")!.PrefabInstance);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
