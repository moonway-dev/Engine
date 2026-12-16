using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class VehicleRampTests
{
    [Fact]
    public void VehicleSubstepsPreserveForcesAndUseCurrentSuspensionPose()
    {
        PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("Vehicle substeps");
        GameObject car = scene.CreateObject("Car");
        car.Transform.Position = new(0f, 20f, 0f);
        Rigidbody rigidbody = car.AddComponent<Rigidbody>();
        rigidbody.Mass = 100f;
        rigidbody.UseGravity = false;
        rigidbody.LinearDamping = 0f;
        rigidbody.AngularDamping = 0f;
        car.AddComponent<BoxCollider>();
        car.AddComponent<ConstantForce>().Force = new(1200f, 0f, 0f);
        WheelCollider wheel = scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
        wheel.Radius = 0.36f;
        List<WheelContact> samples = [];
        wheel.ForceModel = contact =>
        {
            samples.Add(contact);
            return default;
        };
        physics.AttachScene(scene);
        try
        {
            Assert.True(physics.TryGetBodyHandle(car, out var body));
            physics.World.SetBodyVelocity(body, new(0f, 0f, 150f));
            physics.FixedUpdate(new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0));
            Vector3 velocity = physics.World.GetBodyLinearVelocity(body);
            Assert.InRange(velocity.X, 0.199f, 0.201f);
            Assert.InRange(MathF.Abs(velocity.Y), 0f, 0.001f);
            Assert.InRange(velocity.Z, 149.999f, 150.001f);
            Assert.True(samples.Count > 1);
            Assert.InRange(samples.Sum(sample => sample.DeltaTime), 1f / 60f - 0.000001f, 1f / 60f + 0.000001f);
            Assert.True(samples[^1].Anchor.Z - samples[0].Anchor.Z > 2f);
        }
        finally
        {
            physics.Shutdown();
        }
    }

    [Theory]
    [InlineData(50f, 8, 60, false, false)]
    [InlineData(100f, 8, 60, false, false)]
    [InlineData(150f, 8, 60, false, false)]
    [InlineData(50f, 4, 60, true, false)]
    [InlineData(100f, 4, 60, true, false)]
    [InlineData(150f, 4, 60, true, false)]
    [InlineData(50f, 16, 30, false, false)]
    [InlineData(100f, 16, 30, false, false)]
    [InlineData(150f, 16, 30, false, false)]
    [InlineData(50f, 8, 120, false, false)]
    [InlineData(100f, 8, 120, false, false)]
    [InlineData(150f, 8, 120, false, false)]
    [InlineData(50f, 8, 60, false, true)]
    [InlineData(100f, 8, 60, false, true)]
    [InlineData(150f, 8, 60, false, true)]
    public void CarCrossesRampWithoutFalseImpacts(float speed, int chunkResolution, int tickRate, bool reverse, bool mesh)
    {
        PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("Vehicle ramp");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(9, 201);
        terrain.Width = 9;
        terrain.Depth = 201;
        terrain.SizeX = 8f;
        terrain.SizeZ = 200f;
        terrain.HeightScale = 1f;
        terrain.ChunkResolution = chunkResolution;
        if (mesh)
        {
            PhysicsMeshData geometry = new(
                [new(0f, 0f, 0f), new(8f, 0f, 0f), new(0f, 0f, 30f), new(8f, 0f, 30f),
                 new(0f, 8f, 70f), new(8f, 8f, 70f), new(0f, 8f, 200f), new(8f, 8f, 200f)],
                [0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5, 4, 6, 5, 5, 6, 7]);
            physics.MeshDataResolver = owner => owner == terrain.Owner ? geometry : null;
            terrain.Owner.AddComponent<MeshCollider>();
        }
        else
            terrain.Owner.AddComponent<TerrainCollider>();
        for (int z = 0; z < terrain.Data.Depth; z++)
            for (int x = 0; x < terrain.Data.Width; x++)
                terrain.Data.SetHeight(x, z, MathF.Max(0f, MathF.Min((reverse ? 200 - z : z) - 30f, 40f)) * 0.2f);
        GameObject car = scene.CreateObject("Car");
        car.Transform.Position = new(4f, 0.5f, reverse ? 190f : 10f);
        Rigidbody rigidbody = car.AddComponent<Rigidbody>();
        rigidbody.Mass = 2000f;
        rigidbody.LinearDamping = 0f;
        rigidbody.AngularDamping = 0f;
        rigidbody.CollisionDetection = RigidbodyCollisionDetection.Continuous;
        BoxCollider chassis = car.AddComponent<BoxCollider>();
        chassis.Center = new(0f, 0.35f, 0f);
        chassis.Size = new(1.8f, 0.5f, 4f);
        List<WheelCollider> wheels = [];
        foreach (float x in new[] { -0.9f, 0.9f })
            foreach (float z in new[] { -1.4f, 1.4f })
            {
                WheelCollider wheel = scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
                wheel.LocalAnchor = new(x, 0f, z);
                wheel.Radius = 0.36f;
                wheel.Width = 0.25f;
                wheel.SuspensionDistance = 0.23f;
                wheel.Frequency = 2.25f;
                wheel.MaxSuspensionForce = 18000f;
                wheels.Add(wheel);
            }
        physics.AttachScene(scene);
        float deltaTime = 1f / tickRate;
        FrameTime frame = new(deltaTime, deltaTime, 0f, deltaTime, 0);
        try
        {
            for (int i = 0; i < tickRate * 3; i++)
                physics.FixedUpdate(frame);
            Assert.True(physics.TryGetBodyHandle(car, out var body));
            float direction = reverse ? -1f : 1f;
            physics.World.SetBodyVelocity(body, new(0f, 0f, speed * direction));
            PhysicsRollbackSnapshot snapshot = physics.CaptureRollbackState();
            var visual = wheels.Select(wheel => wheel.CaptureRollbackState()).ToArray();
            List<string> log = [];
            int steps = 0;
            bool airborne = false;
            float previousZ = car.Transform.Position.Z;
            float previousLateralSpeed = 0f;
            while (steps < tickRate * 3 && (car.Transform.Position.Z - (reverse ? 190f : 10f)) * direction < 80f)
            {
                physics.FixedUpdate(frame);
                Vector3 velocity = physics.World.GetBodyLinearVelocity(body);
                float distance = (car.Transform.Position.Z - previousZ) * direction;
                log.Add($"{steps}: p={car.Transform.Position} v={velocity} w={body.AngularVelocity} distance={distance}");
                Assert.True(velocity.Z * direction > speed * 0.75f && MathF.Abs(velocity.X) < speed * 0.02f && velocity.Length < speed * 1.05f,
                    string.Join(Environment.NewLine, log));
                Assert.True(MathF.Abs(velocity.X - previousLateralSpeed) < 30f * deltaTime + 0.25f, string.Join(Environment.NewLine, log));
                previousLateralSpeed = velocity.X;
                Assert.True(distance > speed * deltaTime * 0.65f, string.Join(Environment.NewLine, log));
                if (steps == 0)
                    for (int i = 0; i < wheels.Count; i++)
                    {
                        var state = wheels[i].CaptureRollbackState();
                        Assert.Equal(visual[i].LastTravel, state.PreviousTravel);
                        Assert.Equal(visual[i].LastRoll, state.PreviousRoll);
                        Assert.Equal(visual[i].LastSteer, state.PreviousSteer);
                    }
                airborne |= car.Transform.Position.Y > terrain.SampleHeight(car.Transform.Position) + 1f
                    && wheels.All(wheel => !wheel.IsGrounded);
                previousZ = car.Transform.Position.Z;
                steps++;
            }
            Assert.True((car.Transform.Position.Z - (reverse ? 190f : 10f)) * direction >= 80f, string.Join(Environment.NewLine, log));
            Assert.True(airborne, string.Join(Environment.NewLine, log));
            ulong hash = physics.World.Simulation.ComputeHash();
            var wheelStates = wheels.Select(wheel => wheel.CaptureRollbackState()).ToArray();
            physics.RestoreRollbackState(snapshot);
            for (int i = 0; i < steps; i++)
                physics.FixedUpdate(frame);
            Assert.Equal(hash, physics.World.Simulation.ComputeHash());
            Assert.Equal(wheelStates, wheels.Select(wheel => wheel.CaptureRollbackState()).ToArray());
        }
        finally
        {
            physics.Shutdown();
        }
    }
}
