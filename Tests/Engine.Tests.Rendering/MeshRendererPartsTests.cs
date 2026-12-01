using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class MeshRendererPartsTests
{
    public MeshRendererPartsTests() =>
        Engine.Scene.ComponentRegistry.RegisterGlobal(() => new MeshRenderer());

    [Fact]
    public void Serialize_RoundTripsMultiPartRenderer()
    {
        Engine.Scene.Scene scene = new("Mesh parts");
        GameObject owner = scene.CreateObject("Car");
        MeshRenderer renderer = owner.AddComponent<MeshRenderer>();
        renderer.ResourceKey = "Models/Car.fbx";
        renderer.Parts.Add(new MeshPart
        {
            PartId = "body#1",
            MaterialAsset = new AssetReference("Materials/Paint.mat"),
            Properties = new MaterialProperties { AlbedoColor = new Vector3(0.2f, 0.4f, 0.6f), Metallic = 0.7f },
        });
        renderer.Parts.Add(new MeshPart
        {
            PartId = "glass#2",
            Properties = new MaterialProperties { Roughness = 0.1f, AlbedoTexture = new AssetReference("Textures/Glass.png") },
        });

        Engine.Scene.Scene loaded = Engine.Scene.SceneManager.FromJson(scene.ToJson());
        MeshRenderer restored = Assert.Single(loaded.EnumerateHierarchy()
            .Where(gameObject => gameObject.GetComponent<MeshRenderer>() is not null))
            .GetComponent<MeshRenderer>()!;

        Assert.Equal("Models/Car.fbx", restored.ResourceKey);
        Assert.Equal(2, restored.Parts.Count);
        Assert.Equal("body#1", restored.Parts[0].PartId);
        Assert.Equal("Materials/Paint.mat", restored.Parts[0].MaterialAsset.Key);
        Assert.Equal(0.6f, restored.Parts[0].Properties.AlbedoColor.Z, 4);
        Assert.Equal(0.7f, restored.Parts[0].Properties.Metallic, 4);
        Assert.Equal("glass#2", restored.Parts[1].PartId);
        Assert.Equal(0.1f, restored.Parts[1].Properties.Roughness, 4);
        Assert.Equal("Textures/Glass.png", restored.Parts[1].Properties.AlbedoTexture.Key);
    }
}
