using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainSceneSerializationTests
{
    [Fact]
    public void TerrainMaterialSlotsRoundTripThroughSceneSerializer()
    {
        var scene = new Scene.Scene("Terrain materials");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.BaseMaterial = new AssetReference("guid:11111111111111111111111111111111");
        terrain.Layer1Material = new AssetReference("guid:22222222222222222222222222222222");
        terrain.Layer2Material = new AssetReference("guid:33333333333333333333333333333333");
        terrain.Layer3Material = new AssetReference("guid:44444444444444444444444444444444");

        var registry = new ComponentRegistry();
        registry.Register(() => new Terrain());
        Scene.Scene loaded = SceneManager.FromJson(SceneSerializer.ToJson(scene), registry);
        Terrain restored = Assert.Single(loaded.EnumerateHierarchy())
            .GetComponent<Terrain>()!;

        Assert.Equal(terrain.BaseMaterial, restored.BaseMaterial);
        Assert.Equal(terrain.Layer1Material, restored.Layer1Material);
        Assert.Equal(terrain.Layer2Material, restored.Layer2Material);
        Assert.Equal(terrain.Layer3Material, restored.Layer3Material);
    }
}
