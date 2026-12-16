using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class HighSpeedSurfaceTests
{
    public static TheoryData<bool, bool, float, bool> SlidingCases
    {
        get
        {
            TheoryData<bool, bool, float, bool> cases = new();
            foreach (bool mesh in new[] { false, true })
                foreach (bool hull in new[] { false, true })
                    foreach (float speed in new[] { -350f, -150f, -50f, 50f, 150f, 350f })
                        foreach (bool compound in new[] { false, true })
                            cases.Add(mesh, hull, speed, compound);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(SlidingCases))]
    public void FastBodySlidingAcrossFlatTilesDoesNotHitSeams(bool mesh, bool hull, float speed, bool compound)
    {
        Quaternion rotation = compound ? Quaternion.FromAxisAngle(Vector3.UnitZ, 0.35f) : Quaternion.Identity;
        using PhysicsWorld world = new(rotation.Rotate(new(0f, -9.81f, 0f)));
        for (int x = -200; x < 200; x += 2)
        {
            PhysicsMeshData geometry = new(
                [new(x, 0f, -10f), new(x + 2f, 0f, -10f), new(x, 0f, 10f), new(x + 2f, 0f, 10f)],
                [0, 2, 1, 1, 2, 3]);
            PhysicsColliderSpec tile = mesh
                ? new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, $"tile{x}", geometry)
                : new(PhysicsColliderKind.Box, new(x + 1f, -0.5f, 0f), Quaternion.Identity, new(2f, 1f, 20f), 0f, string.Empty, null);
            world.AddStatic(Vector3.Zero, rotation, [tile]);
        }
        PhysicsMeshData boxMesh = new(
            [new(-1f, -0.5f, -2f), new(1f, -0.5f, -2f), new(-1f, 0.5f, -2f), new(1f, 0.5f, -2f),
             new(-1f, -0.5f, 2f), new(1f, -0.5f, 2f), new(-1f, 0.5f, 2f), new(1f, 0.5f, 2f)],
            [0, 2, 1]);
        PhysicsColliderSpec moving = hull
            ? new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "hull", boxMesh, Convex: true)
            : new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 1f, 4f), 0f, string.Empty, null);
        PhysicsColliderSpec[] colliders = compound
            ? [moving with { Center = new(0f, 0f, -2f) }, moving with { Center = new(0f, 0f, 2f) }]
            : [moving];
        var body = world.AddDynamic(rotation.Rotate(new(-5f, 0.51f, 0f)), rotation, colliders, 1000f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f));
        world.SetBodyVelocity(body, rotation.Rotate(new(speed, 0f, 0f)));
        byte[] snapshot = world.Simulation.Snapshot();
        float previousX = -5f;
        for (int step = 0; step < 30; step++)
        {
            world.Step(1f / 60f);
            Vector3 current = rotation.Inverse.Rotate(world.GetBodyLinearVelocity(body));
            float currentX = rotation.Inverse.Rotate(world.GetBodyPosition(body)).X;
            float distance = (currentX - previousX) * MathF.Sign(speed);
            Assert.True(distance >= MathF.Abs(current.X) / 60f - 0.1f,
                $"Step {step}: moved {distance}, velocity {current}, position {world.GetBodyPosition(body)}, angular {body.AngularVelocity}.");
            previousX = currentX;
            Assert.InRange(current.X * MathF.Sign(speed), MathF.Abs(speed) - 5f, MathF.Abs(speed) + 0.1f);
            Assert.InRange(MathF.Abs(current.Y), 0f, 0.5f);
        }
        Vector3 position = rotation.Inverse.Rotate(world.GetBodyPosition(body));
        float travel = (position.X + 5f) * MathF.Sign(speed);
        Assert.InRange(travel, MathF.Abs(speed) * 0.5f - 1.5f, MathF.Abs(speed) * 0.5f + 0.1f);
        Assert.InRange(position.Y, 0.49f, 0.52f);
        ulong hash = world.Simulation.ComputeHash();
        world.Simulation.Restore(snapshot);
        for (int step = 0; step < 30; step++)
            world.Step(1f / 60f);
        Assert.Equal(hash, world.Simulation.ComputeHash());
    }

    [Theory]
    [InlineData(0.15f)]
    [InlineData(0.24f)]
    public void FastSphereStillHitsExposedMeshEdge(float height)
    {
        using PhysicsWorld world = new(Vector3.Zero);
        PhysicsMeshData mesh = new(
            [new(0f, 0f, -10f), new(10f, 0f, -10f), new(0f, 0f, 10f), new(10f, 0f, 10f)],
            [0, 2, 1, 1, 2, 3]);
        var surface = world.AddStatic(new(100f, 0f, 0f), Quaternion.Identity,
            [new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "edge", mesh)]);
        world.SetStaticPose(surface, Vector3.Zero, Quaternion.Identity);
        var body = world.AddDynamic(new(-1f, height, 0f), Quaternion.Identity,
            [new(PhysicsColliderKind.Sphere, Vector3.Zero, Quaternion.Identity, Vector3.One, 0.25f, string.Empty, null)], 1f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false));
        world.SetBodyVelocity(body, new(100f, 0f, 0f));
        byte[] snapshot = world.Simulation.Snapshot();
        for (int step = 0; step < 6; step++)
            world.Step(1f / 60f);
        Assert.True(world.GetBodyLinearVelocity(body).Y > 1f);
        Assert.True(world.GetBodyPosition(body).Y > height);
        ulong hash = world.Simulation.ComputeHash();
        world.SetStaticPose(surface, new(100f, 0f, 0f), Quaternion.Identity);
        world.Simulation.Restore(snapshot);
        for (int step = 0; step < 6; step++)
            world.Step(1f / 60f);
        Assert.Equal(hash, world.Simulation.ComputeHash());
    }

    [Theory]
    [InlineData(false, 0.1f)]
    [InlineData(true, 0.1f)]
    [InlineData(false, 3f)]
    [InlineData(true, 3f)]
    public void FastBodyStillHitsStepsAndWalls(bool mesh, float height)
    {
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.2f);
        using PhysicsWorld world = new(Vector3.Zero);
        PhysicsMeshData geometry = new(
            [new(5f, 0f, -10f), new(5f, 0f, 10f), new(5f, height, -10f), new(5f, height, 10f),
             new(-10f, -10f, -10f), new(10f, -10f, -10f), new(-10f, -10f, 10f)],
            [0, 0, 0, 4, 6, 5, 0, 2, 1, 1, 2, 3]);
        PhysicsColliderSpec obstacle = mesh
            ? new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "wall", geometry)
            : new(PhysicsColliderKind.Box, new(5.1f, height * 0.5f, 0f), Quaternion.Identity,
                new(0.2f, height, 20f), 0f, string.Empty, null);
        world.AddStatic(Vector3.Zero, rotation, [obstacle]);
        var body = world.AddDynamic(rotation.Rotate(new(0f, 0.505f, 0f)), rotation,
            [new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 1f, 4f), 0f, string.Empty, null)], 1000f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false,
            CollisionDetection: RigidbodyCollisionDetection.Continuous));
        world.SetBodyVelocity(body, rotation.Rotate(new(350f, 0f, 0f)));
        float maximumDeflection = 0f;
        for (int step = 0; step < 4; step++)
        {
            world.Step(1f / 60f);
            Vector3 velocity = rotation.Inverse.Rotate(world.GetBodyLinearVelocity(body));
            maximumDeflection = MathF.Max(maximumDeflection, (velocity - new Vector3(350f, 0f, 0f)).Length);
        }
        Assert.True(maximumDeflection > 1f);
        if (height > 1f)
        {
            Assert.True(rotation.Inverse.Rotate(world.GetBodyPosition(body)).X < 4.1f);
            Assert.True(rotation.Inverse.Rotate(world.GetBodyLinearVelocity(body)).X < 5f);
        }
    }
}
