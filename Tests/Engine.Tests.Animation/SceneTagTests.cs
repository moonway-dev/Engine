using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class SceneTagTests
{
    [Fact]
    public void TagsRoundTripAndFindOnlyActiveObjects()
    {
        var scene = new Scene.Scene("Tags");
        var active = scene.CreateObject("Active");
        active.Tag = "Player";
        var inactive = scene.CreateObject("Inactive");
        inactive.Tag = "Player";
        inactive.Active = false;
        Assert.Same(active, scene.FindWithTag("Player"));
        Assert.Single(scene.FindAllWithTag("Player"));
        Assert.Null(scene.FindWithTag("player"));
        var restored = SceneSerializer.FromJson(SceneSerializer.ToJson(scene), new ComponentRegistry());
        Assert.Equal("Player", restored.FindById(active.Id)!.Tag);
        Assert.Single(restored.FindAllWithTag("Player"));
        var prefab = PrefabAsset.Capture(active, "player.prefab");
        Assert.Equal("Player", prefab.Instantiate(restored).Tag);
    }
}
