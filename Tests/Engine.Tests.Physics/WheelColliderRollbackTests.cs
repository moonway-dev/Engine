using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class WheelColliderRollbackTests
{
    [Fact]
    public void CaptureAndRestorePreservesConfigurationAndRuntimeState()
    {
        Scene.Scene scene = new("Wheel rollback");
        WheelCollider wheel = scene.CreateObject("Wheel").AddComponent<WheelCollider>();
        WheelColliderRollbackState expected = wheel.CaptureRollbackState() with
        {
            LocalAnchor = new Vector3(1f, 2f, 3f),
            Radius = 0.7f,
            Width = 0.4f,
            PhysicsLayer = 3,
            SuspensionDistance = 0.6f,
            VisualCompressionLimit = 0.2f,
            Frequency = 2.4f,
            DampingRatio = 0.7f,
            LateralGrip = 0.8f,
            ForwardGrip = 1.2f,
            MaxSuspensionForce = 14500f,
            MaxLateralAcceleration = 15f,
            FrictionCoefficient = 1.4f,
            AntiRollStiffness = 4200f,
            Load = 1234f,
            SlipFraction = 0.35f,
            MotorTorque = 510f,
            SteerAngle = 17f,
            BrakeTorque = 230f,
            SpinInPlace = true,
            IsGrounded = true,
            ContactPoint = new Vector3(4f, 5f, 6f),
            Compression = 0.25f,
            RollAngle = 2.1f,
            SpinAngularVelocity = 9.3f,
            SmoothedCompression = 0.31f,
            SmoothedNormal = new Vector3(0.1f, 0.9f, 0.2f),
            LastTravel = 0.44f,
            LastRoll = 1.7f,
            PreviousTravel = 0.39f,
            PreviousRoll = 1.3f,
            PreviousSteer = 12f,
            LastSteer = 17f,
            GizmoGravityMagnitude = 9.7f,
            RenderInterpolationAlpha = 0.6f,
            HasVisual = true,
        };

        wheel.RestoreRollbackState(default);
        wheel.RestoreRollbackState(expected);

        Assert.Equal(expected, wheel.CaptureRollbackState());
        Assert.True(wheel.TryGetNetworkVisualState(out WheelVisualState visual));
        Assert.Equal(expected.LastTravel, visual.Travel);
        Assert.Equal(expected.LastRoll, visual.Roll);
        Assert.Equal(expected.LastSteer, visual.SteeringDegrees);
        Assert.Equal(expected.SpinAngularVelocity, wheel.SpinAngularVelocity);
    }
}