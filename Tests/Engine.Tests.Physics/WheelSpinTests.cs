using BodyHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using StaticHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class WheelSpinTests
{
    private const float Step = 1f / 60f;

    [Fact]
    public void AirborneTorqueSpinsWheelUp()
    {
        float spin = 0f;
        for (int step = 0; step < 60; step++)
            spin = WheelCollider.IntegrateWheelSpin(spin, 40f, 0f, airborne: true, Step);

        Assert.InRange(spin, 8.7f, 8.9f);
    }

    [Fact]
    public void AirborneCoastingDecaysWithoutFreezing()
    {
        float spin = 80f;
        float previous = spin;
        for (int step = 0; step < 60; step++)
        {
            spin = WheelCollider.IntegrateWheelSpin(spin, 0f, 0f, airborne: true, Step);
            Assert.True(spin < previous);
            previous = spin;
        }

        Assert.InRange(spin, 60f, 79f);
    }

    [Fact]
    public void GroundedCoastingKeepsMoreSpeedThanAirborne()
    {
        float airborne = 80f;
        float grounded = 80f;
        for (int step = 0; step < 60; step++)
        {
            airborne = WheelCollider.IntegrateWheelSpin(airborne, 0f, 0f, airborne: true, Step);
            grounded = WheelCollider.IntegrateWheelSpin(grounded, 0f, 0f, airborne: false, Step);
        }

        Assert.True(grounded > airborne);
        Assert.True(grounded < 80f);
    }

    [Fact]
    public void BrakeStopsSpinWithoutReversing()
    {
        float spin = 50f;
        for (int step = 0; step < 240; step++)
            spin = WheelCollider.IntegrateWheelSpin(spin, 0f, 120f, airborne: true, Step);

        Assert.Equal(0f, spin);
    }

    [Fact]
    public void SpinIsClampedAtMaximum()
    {
        float spin = 0f;
        for (int step = 0; step < 600; step++)
            spin = WheelCollider.IntegrateWheelSpin(spin, 4000f, 0f, airborne: true, Step);

        Assert.Equal(220f, spin);
    }

    [Fact]
    public void AirborneApplySpinsWheelWithTorqueAndCoastsDownWithoutIt()
    {
        using PhysicsWorld world = new(new Vector3(0f, -9.81f, 0f));
        PhysicsColliderSpec body = new(
            PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new Vector3(1f, 0.4f, 2f), 0f, string.Empty, null);
        BodyHandle chassisBody = world.AddDynamic(new Vector3(0f, 20f, 0f), Quaternion.Identity, [body], 1200f);

        Scene.Scene scene = new("Wheel spin");
        GameObject chassis = scene.CreateObject("Car");
        GameObject wheelObject = scene.CreateObject("Wheel");
        wheelObject.SetParent(chassis);
        WheelCollider wheel = wheelObject.AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0.8f, 0f, 1.2f);
        wheel.MotorTorque = 30f;

        for (int step = 0; step < 60; step++)
            wheel.Apply(world, chassisBody, chassis.Transform, wheelObject.Transform, 300f, Step);

        Assert.False(wheel.IsGrounded);
        float spinning = wheel.SpinAngularVelocity;
        Assert.InRange(spinning, 6.5f, 6.8f);

        wheel.MotorTorque = 0f;
        for (int step = 0; step < 60; step++)
            wheel.Apply(world, chassisBody, chassis.Transform, wheelObject.Transform, 300f, Step);

        float coasting = wheel.SpinAngularVelocity;
        Assert.True(coasting < spinning);
        Assert.True(coasting > spinning * 0.5f);
    }
}
