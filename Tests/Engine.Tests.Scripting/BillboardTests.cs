using Engine.Mathematics;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class BillboardTests
{
    [Fact]
    public void FacesAssignedCamera()
    {
        Engine.Scene.Scene scene = new("Billboard tests");
        GameObject camera = scene.CreateObject("ChaseCamera");
        camera.Transform.Position = new Vector3(0f, 0f, 10f);
        camera.AddComponent<Engine.Scene.Camera>();
        GameObject marker = scene.CreateObject("Marker");
        Billboard billboard = new() { Camera = camera.Id };
        typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!
            .SetValue(billboard, marker.AddComponent<Script>());

        billboard.OnUpdate();
        Vector3 forward = marker.Transform.Rotation.Rotate(Vector3.Forward);
        Assert.Equal(0f, forward.X, 3);
        Assert.Equal(0f, forward.Y, 3);
        Assert.Equal(-1f, forward.Z, 3);

        camera.Transform.Position = new Vector3(10f, 0f, 0f);
        billboard.OnUpdate();
        forward = marker.Transform.Rotation.Rotate(Vector3.Forward);
        Assert.Equal(-1f, forward.X, 3);
        Assert.Equal(0f, forward.Z, 3);
    }

    [Fact]
    public void StaysStillWithoutCamera()
    {
        Engine.Scene.Scene scene = new("Billboard tests");
        GameObject marker = scene.CreateObject("Marker");
        Billboard billboard = new();
        typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!
            .SetValue(billboard, marker.AddComponent<Script>());

        billboard.OnUpdate();

        Assert.Equal(Quaternion.Identity, marker.Transform.Rotation);
    }
}
