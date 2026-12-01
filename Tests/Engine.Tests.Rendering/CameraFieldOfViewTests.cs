using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class CameraFieldOfViewTests
{
    [Fact]
    public void SceneCameraUsesDegrees()
    {
        Engine.Scene.Camera camera = new();

        Assert.Equal(60f, camera.FieldOfView);
        Assert.Equal(60f, camera.FieldOfViewY / Engine.Mathematics.MathUtil.DegToRad, 3);
    }

    [Fact]
    public void DegreelessAliasKeepsRadianScriptsWorking()
    {
        Engine.Scene.Camera camera = new();
        camera.FieldOfViewY = 1f;

        Assert.Equal(1f / Engine.Mathematics.MathUtil.DegToRad, camera.FieldOfView, 3);
    }

    [Fact]
    public void LegacyRadianFieldOfViewFallsBackToDegreesDefault()
    {
        const string json = """
            {
              "version": 2,
              "name": "Legacy camera",
              "objects": [
                {
                  "name": "Camera",
                  "transform": { "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] },
                  "components": [ { "type": "Camera", "properties": { "FieldOfViewY": 1.25 } } ]
                }
              ]
            }
            """;
        Engine.Scene.Scene scene = Engine.Scene.SceneManager.FromJson(json);
        Engine.Scene.Camera camera = Assert.Single(scene.EnumerateHierarchy()
            .Select(gameObject => gameObject.GetComponent<Engine.Scene.Camera>())
            .OfType<Engine.Scene.Camera>());

        Assert.Equal(60f, camera.FieldOfView);
        Assert.Equal(0.1f, camera.NearPlane);
    }

    [Fact]
    public void Serialize_RoundTripsFieldOfView()
    {
        Engine.Scene.Scene scene = new("Camera fov");
        GameObject owner = scene.CreateObject("Camera");
        Engine.Scene.Camera camera = owner.AddComponent<Engine.Scene.Camera>();
        camera.FieldOfView = 42f;

        Engine.Scene.Scene loaded = Engine.Scene.SceneManager.FromJson(scene.ToJson());
        Engine.Scene.Camera restored = Assert.Single(loaded.EnumerateHierarchy()
            .Where(gameObject => gameObject.GetComponent<Engine.Scene.Camera>() is not null))
            .GetComponent<Engine.Scene.Camera>()!;

        Assert.Equal(42f, restored.FieldOfView, 3);
    }
}