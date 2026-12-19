using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class IncrementalSceneTests
{
    [Fact]
    public void SceneIndexesComponentsAndPublishesMutations()
    {
        Scene.Scene scene = new("Incremental");
        long initial = scene.ChangeVersion;
        GameObject object1 = scene.CreateObject("Object");
        InstanceGroupComponent group = object1.AddComponent<InstanceGroupComponent>();
        group.AddInstance(Vector3.Zero, Quaternion.Identity, Vector3.One);
        object1.Transform.Position = new Vector3(2f, 0f, 0f);

        Assert.Contains(group, scene.ComponentsOfType<InstanceGroupComponent>());
        IReadOnlyList<SceneChange> changes = scene.ChangesSince(initial);
        Assert.Contains(changes, change => change.Kind == SceneChangeKind.ComponentAdded);
        Assert.Contains(changes, change => change.Kind == SceneChangeKind.ComponentChanged);
        Assert.Contains(changes, change => change.Kind == SceneChangeKind.TransformChanged);
    }

    [Fact]
    public void InterpolatedWorldMatrixCacheInvalidatesOnTransformChange()
    {
        Scene.Scene scene = new("Transforms");
        GameObject object1 = scene.CreateObject("Object");
        Matrix4x4 first = object1.Transform.GetInterpolatedWorldMatrix(0.5f);
        Assert.Equal(first, object1.Transform.GetInterpolatedWorldMatrix(0.5f));
        object1.Transform.Position = new Vector3(4f, 0f, 0f);
        Matrix4x4 second = object1.Transform.GetInterpolatedWorldMatrix(0.5f);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void SnapshotRestoreKeepsInstanceGroupData()
    {
        Scene.Scene source = new("Snapshot");
        GameObject object1 = source.CreateObject("Group");
        InstanceGroupComponent group = object1.AddComponent<InstanceGroupComponent>();
        group.MeshAsset = "mesh.asset";
        group.MaterialAsset = "material.asset";
        group.AddInstance(new Vector3(1f, 2f, 3f), Quaternion.Identity, Vector3.One);

        Scene.Scene clone = source.Clone(CloneIdPolicy.GenerateNewIds);
        InstanceGroupComponent restored = clone.FindComponents<InstanceGroupComponent>().Single();
        Assert.Equal("mesh.asset", restored.MeshAsset.Key);
        Assert.Single(restored.Instances);
        Assert.Equal(new Vector3(1f, 2f, 3f), restored.Instances[0].Position);
    }
}
