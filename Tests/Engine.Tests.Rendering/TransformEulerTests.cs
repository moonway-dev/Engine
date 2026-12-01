using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public class TransformEulerTests
{
    [Fact]
    public void LocalEulerAnglesRoundTripAndRotateAboutASingleAxis()
    {
        Scene.Scene scene = new("Euler");
        GameObject gameObject = scene.CreateObject("Wheel");
        Transform transform = gameObject.Transform;

        transform.LocalEulerAngles = new Vector3(10f, 20f, 30f);
        Vector3 euler = transform.LocalEulerAngles;
        Assert.InRange(euler.X, 9.99f, 10.01f);
        Assert.InRange(euler.Y, 19.99f, 20.01f);
        Assert.InRange(euler.Z, 29.99f, 30.01f);

        Vector3 before = transform.LocalEulerAngles;
        transform.LocalEulerAngles = before + new Vector3(0f, 45f, 0f);
        Vector3 after = transform.LocalEulerAngles;
        Assert.InRange(after.X, before.X - 0.01f, before.X + 0.01f);
        Assert.InRange(after.Z, before.Z - 0.01f, before.Z + 0.01f);
        Assert.InRange(after.Y, before.Y + 44.99f, before.Y + 45.01f);

        Vector3 direction = Vector3.TransformDirection(Vector3.Forward, transform.WorldMatrix);
        Assert.InRange(direction.Length, 0.999f, 1.001f);
    }
}
