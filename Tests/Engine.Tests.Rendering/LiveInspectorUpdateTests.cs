using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Editor.Inspection;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class LiveInspectorUpdateTests
{
    private sealed class AutoPropertyComponent : Component
    {
        public int Value { get; set; }
    }

    [Fact]
    public void ComponentPropertyEditUndoAndRedoPublishFallbackChanges()
    {
        string root = Path.Combine(Path.GetTempPath(), "EngineLiveInspectorTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Scene.Scene scene = new("Inspector");
            AutoPropertyComponent component = scene.CreateObject("Object").AddComponent<AutoPropertyComponent>();
            using EditorContext context = new(new SceneDocument(new DelegatingSceneHost(scene), scene), root);

            long initialVersion = scene.ChangeVersion;
            InspectorEditing.SetComponentProperty(context, component.Id, nameof(component.Value),
                target => ((AutoPropertyComponent)target).Value,
                (target, value) => ((AutoPropertyComponent)target).Value = value,
                7, false);
            Assert.Equal(7, component.Value);
            AssertComponentChange(scene, initialVersion);

            long appliedVersion = scene.ChangeVersion;
            Assert.True(context.Undo());
            Assert.Equal(0, component.Value);
            AssertComponentChange(scene, appliedVersion);

            long undoneVersion = scene.ChangeVersion;
            Assert.True(context.Redo());
            Assert.Equal(7, component.Value);
            AssertComponentChange(scene, undoneVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertComponentChange(Scene.Scene scene, long previousVersion)
    {
        Assert.Equal(previousVersion + 1, scene.ChangeVersion);
        SceneChange change = Assert.Single(scene.ChangesSince(previousVersion));
        Assert.Equal(SceneChangeKind.ComponentChanged, change.Kind);
    }
}
