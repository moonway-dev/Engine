using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class HighSpeedCollisionTests
{
    [Theory]
    [InlineData(0f)]
    [InlineData(1000000f)]
    public void FastBoxAboveRotatedMeshKeepsVelocityAwayFromWorldOrigin(float offset)
    {
        using PhysicsWorld world = new(Vector3.Zero);
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.4f);
        Vector3 origin = new(offset, offset, -offset);
        PhysicsMeshData mesh = new(
            [new(-10f, 0f, -10f), new(10f, 0f, -10f), new(-10f, 0f, 10f), new(10f, 0f, 10f)],
            [0, 2, 1, 1, 2, 3]);
        var body = world.AddDynamic(origin + rotation.Rotate(new(-5f, 0.6f, 0f)), rotation,
            [new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 1f, 4f), 0f, string.Empty, null)], 1f);
        world.AddStatic(origin, rotation,
            [new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "rotated", mesh)]);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false));
        Vector3 velocity = rotation.Rotate(new(350f, 0f, 0f));
        world.SetBodyVelocity(body, velocity);
        for (int i = 0; i < 10; i++)
            world.Step(1f / 60f);
        Assert.InRange((world.GetBodyLinearVelocity(body) - velocity).Length, 0f, 0.05f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FastBoxStillCollidesWithMeshSurface(bool reverseOrder)
    {
        using PhysicsWorld world = new(Vector3.Zero);
        PhysicsMeshData mesh = new(
            [new(-20f, 0f, -20f), new(20f, 0f, -20f), new(-20f, 0f, 20f), new(20f, 0f, 20f)],
            [0, 2, 1, 1, 2, 3]);
        PhysicsColliderSpec ground = new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "ground", mesh);
        PhysicsColliderSpec box = new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, string.Empty, null);
        if (!reverseOrder)
            world.AddStatic(Vector3.Zero, Quaternion.Identity, [ground]);
        var body = world.AddDynamic(new(0f, 5f, 0f), Quaternion.Identity, [box], 1f);
        if (reverseOrder)
            world.AddStatic(Vector3.Zero, Quaternion.Identity, [ground]);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false,
            CollisionDetection: RigidbodyCollisionDetection.Continuous));
        world.SetBodyVelocity(body, new(50f, -200f, 0f));
        byte[] snapshot = world.Simulation.Snapshot();
        for (int i = 0; i < 10; i++)
            world.Step(1f / 60f);
        ulong hash = world.Simulation.ComputeHash();
        Assert.True(world.GetBodyPosition(body).Y >= 0.45f);
        Assert.True(world.GetBodyLinearVelocity(body).Y > -50f);
        world.Simulation.Restore(snapshot);
        for (int i = 0; i < 10; i++)
            world.Step(1f / 60f);
        Assert.Equal(hash, world.Simulation.ComputeHash());
    }

    [Theory]
    [InlineData(0.01f, false, 100f)]
    [InlineData(0.01f, true, 100f)]
    [InlineData(0.01f, false, 350f)]
    [InlineData(0.01f, true, 350f)]
    [InlineData(0.1f, false, 350f)]
    [InlineData(0.1f, true, 350f)]
    public void FastBoxAboveTriangulatedSurfaceDoesNotHitTriangleEdges(float clearance, bool continuous, float speed)
    {
        using PhysicsWorld world = new(Vector3.Zero);
        for (int x = 0; x < 20; x++)
        {
            PhysicsMeshData mesh = new(
                [new(x, 0f, -5f), new(x + 1f, 0f, -5f), new(x, 0f, 5f), new(x + 1f, 0f, 5f)],
                [0, 2, 1, 1, 2, 3]);
            world.AddStatic(Vector3.Zero, Quaternion.Identity,
                [new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, $"tile{x}", mesh)]);
        }
        var body = world.AddDynamic(new(-5f, 0.5f + clearance, 0f), Quaternion.Identity,
            [new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 1f, 4f), 0f, string.Empty, null)], 1000f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false,
            CollisionDetection: continuous ? RigidbodyCollisionDetection.Continuous : RigidbodyCollisionDetection.Discrete));
        world.SetBodyVelocity(body, new(speed, 0f, 0f));
        for (int i = 0; i < 30; i++)
            world.Step(1f / 60f);
        Vector3 velocity = world.GetBodyLinearVelocity(body);
        Assert.InRange(velocity.X, speed - 0.05f, speed + 0.05f);
        Assert.InRange(MathF.Abs(velocity.Y), 0f, 0.05f);
    }

    [Theory]
    [InlineData(false, false, 100f)]
    [InlineData(false, true, 100f)]
    [InlineData(true, false, 100f)]
    [InlineData(true, true, 100f)]
    [InlineData(false, false, 350f)]
    [InlineData(false, true, 350f)]
    [InlineData(true, false, 350f)]
    [InlineData(true, true, 350f)]
    public void FastBodyPassingBesideObstacleKeepsItsVelocity(bool mesh, bool continuous, float speed)
    {
        using PhysicsWorld world = new(Vector3.Zero);
        PhysicsMeshData geometry = new(
            [new(-1f, 0f, -1f), new(1f, 0f, -1f), new(-1f, 0f, 1f), new(1f, 0f, 1f)],
            [0, 2, 1, 1, 2, 3]);
        PhysicsColliderSpec obstacle = mesh
            ? new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, "plane", geometry)
            : new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 0.1f, 2f), 0f, string.Empty, null);
        world.AddStatic(Vector3.Zero, Quaternion.Identity, [obstacle]);
        PhysicsColliderSpec sphere = new(PhysicsColliderKind.Sphere, Vector3.Zero, Quaternion.Identity,
            Vector3.One, 0.25f, string.Empty, null);
        var body = world.AddDynamic(new(-5f, 0.35f, 0f), Quaternion.Identity, [sphere], 1f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f, UseGravity: false,
            CollisionDetection: continuous ? RigidbodyCollisionDetection.Continuous : RigidbodyCollisionDetection.Discrete));
        world.SetBodyVelocity(body, new(speed, 0f, 0f));

        for (int i = 0; i < 12; i++)
            world.Step(1f / 60f);

        Vector3 velocity = world.GetBodyLinearVelocity(body);
        Assert.InRange(velocity.X, speed - 0.01f, speed + 0.01f);
        Assert.InRange(MathF.Abs(velocity.Y), 0f, 0.01f);
        Assert.InRange(world.GetBodyPosition(body).X, -5f + speed * 0.2f - 0.01f, -5f + speed * 0.2f + 0.01f);
    }
}
