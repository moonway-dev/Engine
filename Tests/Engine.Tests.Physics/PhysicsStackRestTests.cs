using BodyHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class PhysicsStackRestTests
{
    [Fact]
    public void FiveHeavyCubesRemainStableOnStaticGround()
    {
        using PhysicsWorld world = new(new Vector3(0f, -9.81f, 0f));
        PhysicsColliderSpec ground = GroundSpec();
        PhysicsColliderSpec cube = new(
            PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, Vector3.One, 0f, string.Empty, null);
        world.AddStatic(new Vector3(0f, -1f, 0f), Quaternion.Identity, [ground]);
        BodyHandle[] bodies = Enumerable.Range(0, 5)
            .Select(index => world.AddDynamic(new Vector3(0f, 0.5f + index, 0f), Quaternion.Identity, [cube], 200f))
            .ToArray();
        float[] minimumY = Enumerable.Repeat(float.PositiveInfinity, bodies.Length).ToArray();
        float[] maximumY = Enumerable.Repeat(float.NegativeInfinity, bodies.Length).ToArray();
        float maximumSpeed = 0f;

        for (int step = 0; step < 600; step++)
        {
            world.Step(1f / 60f);
            if (step < 420)
                continue;
            for (int index = 0; index < bodies.Length; index++)
            {
                float y = world.GetBodyPosition(bodies[index]).Y;
                minimumY[index] = MathF.Min(minimumY[index], y);
                maximumY[index] = MathF.Max(maximumY[index], y);
                maximumSpeed = MathF.Max(maximumSpeed, world.GetBodyLinearVelocity(bodies[index]).Length);
            }
        }

        float maximumYRange = maximumY.Zip(minimumY, (maximum, minimum) => maximum - minimum).Max();
        Assert.True(maximumYRange <= 0.002f,
            $"Five 200 kg cubes should settle over the final 180 ticks; max Y range was {maximumYRange:F6} m.");
        Assert.True(maximumSpeed <= 0.05f,
            $"Five 200 kg cubes should remain nearly at rest over the final 180 ticks; max speed was {maximumSpeed:F6} m/s.");
    }

    [Fact]
    public void CarPrefabRemainsStableOnLargeStaticGround()
    {
        string prefabPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "Projects", "SimpleVehicle", "Prefabs", "Car.prefab"));
        PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        try
        {
            Scene.Scene scene = new("Car rest test");
            PrefabAsset prefab = PrefabAsset.Load(prefabPath);
            GameObject car = prefab.Instantiate(scene);
            car.Transform.Position = new Vector3(0f, 0.2f, 0f);
            BoxCollider bodyCollider = car.AddComponent<BoxCollider>();
            bodyCollider.Center = new Vector3(0f, 0.65f, 0f);
            bodyCollider.Size = new Vector3(1.8f, 0.7f, 4f);
            GameObject ground = scene.CreateObject("Ground");
            ground.Transform.Position = new Vector3(0f, -1f, 0f);
            ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
            ground.AddComponent<BoxCollider>().Size = new Vector3(2400f, 2f, 2400f);
            physics.AttachScene(scene);
            Assert.True(physics.TryGetBodyHandle(car, out BodyHandle carBody));
            Rigidbody body = car.GetComponent<Rigidbody>()!;
            WheelCollider[] wheels = scene.AllComponents.OfType<WheelCollider>().ToArray();
            Assert.Equal(4, wheels.Length);
            float minimumY = float.PositiveInfinity;
            float maximumY = float.NegativeInfinity;
            float maximumSpeed = 0f;
            float[] minimumCompression = Enumerable.Repeat(float.PositiveInfinity, wheels.Length).ToArray();
            float[] maximumCompression = Enumerable.Repeat(float.NegativeInfinity, wheels.Length).ToArray();
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0);

            for (int step = 0; step < 600; step++)
            {
                Vector3 velocity = physics.World.GetBodyLinearVelocity(carBody);
                float damping = velocity.LengthSquared <= 0.0025f ? 400f : 0.05f;
                body.LinearDamping = damping;
                body.AngularDamping = damping;
                physics.FixedUpdate(frame);
                if (step < 420)
                    continue;
                float y = physics.World.GetBodyPosition(carBody).Y;
                minimumY = MathF.Min(minimumY, y);
                maximumY = MathF.Max(maximumY, y);
                maximumSpeed = MathF.Max(maximumSpeed, physics.World.GetBodyLinearVelocity(carBody).Length);
                for (int index = 0; index < wheels.Length; index++)
                {
                    minimumCompression[index] = MathF.Min(minimumCompression[index], wheels[index].Compression);
                    maximumCompression[index] = MathF.Max(maximumCompression[index], wheels[index].Compression);
                }
            }

            float yRange = maximumY - minimumY;
            float compressionRange = maximumCompression.Zip(minimumCompression, (maximum, minimum) => maximum - minimum).Max();
            Assert.True(yRange <= 0.001f,
                $"Car prefab should settle over the final 180 ticks; Y range was {yRange:F6} m ({minimumY:F6}..{maximumY:F6}).");
            Assert.True(compressionRange <= 0.001f,
                $"Car wheel compression should settle over the final 180 ticks; max compression range was {compressionRange:F6} m.");
            Assert.True(maximumSpeed <= 0.05f,
                $"Car prefab should remain nearly at rest over the final 180 ticks; max speed was {maximumSpeed:F6} m/s.");
        }
        finally
        {
            physics.Shutdown();
        }
    }

    private static PhysicsColliderSpec GroundSpec() => new(
        PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new Vector3(2400f, 2f, 2400f), 0f, string.Empty, null);
}
