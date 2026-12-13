using BodyHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using StaticHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class PhysicsModuleTests : IDisposable
{
    private readonly PhysicsModule _physics = new();
    private readonly Scene.Scene _scene = new("Physics tests");
    private readonly FrameTime _time = new(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);

    public PhysicsModuleTests()
    {
        _physics.Initialize(ApplicationBuilder.Create().Build().Context);
        _physics.AttachScene(_scene);
    }

    private GameObject Ground()
    {
        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0, -0.75f, 0);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        BoxCollider collider = ground.AddComponent<BoxCollider>();
        collider.Size = new Vector3(24, 0.25f, 24);
        collider.Center = new Vector3(0, -0.125f, 0);
        return ground;
    }

    private GameObject Crate()
    {
        GameObject crate = _scene.CreateObject("Crate");
        crate.Transform.Position = new Vector3(0, 4.5f, 0);
        crate.AddComponent<Rigidbody>();
        crate.AddComponent<BoxCollider>().Size = new Vector3(1.4f);
        return crate;
    }

    private void Step(int count)
    {
        for (int i = 0; i < count; i++)
            _physics.FixedUpdate(_time);
    }

    [Fact]
    public void PrepareFramePublishesCurrentInterpolatedPoseBeforeScriptQueries()
    {
        GameObject crate = Crate();
        Vector3 previous = crate.Transform.Position;
        Step(1);
        Vector3 current = crate.Transform.Position;
        FrameTime frame = new(1f / 144f, 1f / 144f, 0.1f, 1f / 60f, 1, 0.5f);
        _physics.PrepareFrame(frame);
        Assert.True(_physics.TryGetRenderPose(crate, out Vector3 position, out _));
        Assert.Equal(Vector3.Lerp(previous, current, 0.5f), position);
        Assert.Equal(position, crate.Transform.GetInterpolatedWorldMatrix(0.5f).Translation);
        _physics.Update(frame);
        Assert.Equal(current, crate.Transform.Position);
    }

    [Fact]
    public void CrateRestsWithBottomOnVisibleGround()
    {
        Ground();
        GameObject crate = Crate();
        Step(300);
        Assert.InRange(crate.Transform.Position.Y - 0.7f, -0.77f, -0.73f);
    }

    [Fact]
    public void MovingGroundWakesSettledCrate()
    {
        GameObject ground = Ground();
        GameObject crate = Crate();
        Step(300);
        ground.Transform.Position -= new Vector3(0, 2, 0);
        Step(180);
        Assert.InRange(crate.Transform.Position.Y - 0.7f, -2.77f, -2.73f);
    }

    [Fact]
    public void RotatingGroundChangesStaticColliderPose()
    {
        GameObject ground = Ground();
        _physics.Update(_time);
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.4f);
        ground.Transform.Rotation = rotation;
        _physics.Update(_time);
        Assert.True(_physics.TryGetStaticHandle(ground, out StaticHandle staticHandle));
        Assert.InRange(staticHandle.Rotation.Z, rotation.Z - 0.0001f, rotation.Z + 0.0001f);
        Assert.InRange(staticHandle.Position.X, ground.Transform.Position.X - 0.0001f, ground.Transform.Position.X + 0.0001f);
        Assert.InRange(staticHandle.Position.Y, ground.Transform.Position.Y - 0.0001f, ground.Transform.Position.Y + 0.0001f);
    }

    [Fact]
    public void UpdatesDoNotAdvanceSimulationOrDuplicateBodies()
    {
        GameObject crate = Crate();
        for (int i = 0; i < 500; i++)
            _physics.Update(_time);
        Assert.Equal(4.5f, crate.Transform.Position.Y);
        Assert.Equal(1, _physics.World.BodyCount);
        Step(60);
        Assert.True(crate.Transform.Position.Y < 1f);
    }

    [Fact]
    public void DynamicTransformEditIsNotOverwritten()
    {
        GameObject crate = Crate();
        Step(30);
        crate.Transform.Position = new Vector3(5, 10, 2);
        Step(1);
        Assert.InRange(crate.Transform.Position.Y, 9.8f, 10f);
        Assert.InRange(crate.Transform.Position.X, 4.999f, 5.001f);
    }

    [Fact]
    public void DynamicTransformRotationPreservesAngularVelocity()
    {
        GameObject crate = Crate();
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(crate, out BodyHandle handle));
        _physics.World.SetBodyVelocity(handle, Vector3.Zero, new Vector3(0f, 0f, 2f));
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitY, 0.5f);
        crate.Transform.Rotation = rotation;

        _physics.Update(_time);

        Vector3 angularVelocity = _physics.World.GetBodyAngularVelocity(handle);
        Assert.InRange(angularVelocity.Length, 1.99f, 2f);
        Assert.Equal(rotation, _physics.World.GetBodyRotation(handle));
    }

    [Fact]
    public void DynamicTransformEditKeepsBodyMovingUnderGravity()
    {
        GameObject crate = Crate();
        _physics.Update(_time);
        crate.Transform.Position = new Vector3(0f, 10f, 0f);

        Step(1);

        Assert.InRange(crate.Transform.Position.Y, 9.99f, 10f);
        Assert.True(_physics.World.BodyCount > 0);
    }

    [Fact]
    public void ResizingDynamicColliderPreservesLinearAndAngularVelocity()
    {
        GameObject crate = Crate();
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(crate, out BodyHandle handle));
        _physics.World.SetBodyVelocity(handle, new Vector3(1f, -3f, 2f), new Vector3(0f, 2f, 0f));
        crate.GetComponent<BoxCollider>()!.Size = new Vector3(2f);

        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(crate, out handle));

        Vector3 linear = _physics.World.GetBodyLinearVelocity(handle);
        Vector3 angular = _physics.World.GetBodyAngularVelocity(handle);
        Assert.InRange(linear.X, 0.99f, 1.01f);
        Assert.InRange(linear.Y, -3.01f, -2.99f);
        Assert.InRange(linear.Z, 1.99f, 2.01f);
        Assert.InRange(angular.Y, 1.99f, 2.01f);
    }

    [Fact]
    public void ColliderResizeAndKindChangesReplaceExistingBody()
    {
        Ground();
        GameObject crate = Crate();
        Step(300);
        Rigidbody body = crate.GetComponent<Rigidbody>()!;
        crate.GetComponent<BoxCollider>()!.Size = new Vector3(2f);
        crate.Transform.Position = new Vector3(0, 3, 0);
        Step(180);
        Assert.InRange(crate.Transform.Position.Y, 0.23f, 0.27f);
        body.Kind = RigidBodyKind.Static;
        _physics.Update(_time);
        Assert.Equal(2, _physics.World.StaticCount);
        body.Kind = RigidBodyKind.Dynamic;
        _physics.Update(_time);
        Assert.Equal(1, _physics.World.StaticCount);
    }

    [Fact]
    public void ColliderScaleChangeRebuildsShapeUsingObjectScaleProduct()
    {
        Ground();
        GameObject crate = _scene.CreateObject("ScaledCrate");
        crate.Transform.Position = new Vector3(0f, 4f, 0f);
        crate.Transform.LocalScale = new Vector3(1f, 1.5f, 1f);
        crate.AddComponent<Rigidbody>();
        BoxCollider collider = crate.AddComponent<BoxCollider>();

        Step(300);

        Assert.InRange(crate.Transform.Position.Y, -0.02f, 0.02f);
        collider.ColliderScale = new Vector3(1f, 2f, 1f);
        crate.Transform.Position = new Vector3(0f, 3f, 0f);

        Step(180);

        Assert.InRange(crate.Transform.Position.Y, 0.73f, 0.77f);
    }

    [Fact]
    public void CapsuleWithMatchingVisibleBoundsRestsOnGround()
    {
        Ground();
        GameObject capsuleGuy = _scene.CreateObject("CapsuleGuy");
        capsuleGuy.Transform.Position = new Vector3(0f, 2.6f, 0f);
        capsuleGuy.Transform.LocalScale = new Vector3(0.5f, 1.07f, 0.5f);
        capsuleGuy.AddComponent<Rigidbody>();
        CapsuleCollider collider = capsuleGuy.AddComponent<CapsuleCollider>();
        collider.Radius = 1f;
        collider.Height = 2f;

        Step(300);

        float visibleBottom = capsuleGuy.Transform.Position.Y - 1.07f;
        Assert.InRange(visibleBottom, -0.78f, -0.72f);
    }

    [Fact]
    public void CapsuleWithFreezeRotationStaysUprightUnderContact()
    {
        Ground();
        GameObject capsuleGuy = _scene.CreateObject("CapsuleGuy");
        capsuleGuy.Transform.Position = new Vector3(0f, 2.6f, 0f);
        capsuleGuy.Transform.LocalScale = new Vector3(0.5f, 1.07f, 0.5f);
        Rigidbody body = capsuleGuy.AddComponent<Rigidbody>();
        body.Constraints = RigidbodyConstraints.FreezeRotation;
        CapsuleCollider collider = capsuleGuy.AddComponent<CapsuleCollider>();
        collider.Radius = 1f;
        collider.Height = 2f;
        GameObject bumper = _scene.CreateObject("Bumper");
        bumper.Transform.Position = new Vector3(0.65f, 0.2f, 0f);
        bumper.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        bumper.AddComponent<BoxCollider>().Size = new Vector3(0.4f, 0.4f, 0.8f);

        Step(300);

        Assert.True(Vector3.Dot(capsuleGuy.Transform.Up, Vector3.Up) > 0.999f);
        Assert.True(body.AngularVelocity.Length < 0.001f);
    }

    [Fact]
    public void CapsuleWithSmallInitialTiltTipsOver()
    {
        Ground();
        GameObject capsuleGuy = _scene.CreateObject("CapsuleGuy");
        capsuleGuy.Transform.Position = new Vector3(0f, 2.6f, 0f);
        capsuleGuy.Transform.LocalScale = new Vector3(0.5f, 1.07f, 0.5f);
        capsuleGuy.Transform.Rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.08f);
        capsuleGuy.AddComponent<Rigidbody>();
        CapsuleCollider collider = capsuleGuy.AddComponent<CapsuleCollider>();
        collider.Radius = 1f;
        collider.Height = 2f;

        Step(300);

        Assert.True(Vector3.Dot(capsuleGuy.Transform.Up, Vector3.Up) < 0.95f);
    }

    [Fact]
    public void BodyWithoutColliderIsNotSimulated()
    {
        GameObject floating = _scene.CreateObject("Floating");
        floating.Transform.Position = new Vector3(0, 5f, 0);
        floating.AddComponent<Rigidbody>();
        Step(60);
        Assert.Equal(5f, floating.Transform.Position.Y);
        Assert.Equal(0, _physics.World.BodyCount);
    }

    [Fact]
    public void MeshColliderUsesObjectScaleAndSupportsFallingBodies()
    {
        Vector3[] vertices =
        [
            new(-0.5f, 0f, -0.5f),
            new(0.5f, 0f, -0.5f),
            new(0.5f, 0f, 0.5f),
            new(-0.5f, 0f, 0.5f),
        ];
        uint[] indices = [0, 1, 2, 0, 2, 3];
        _physics.MeshDataResolver = gameObject => gameObject.Name == "MeshGround" ? new PhysicsMeshData(vertices, indices) : null;
        GameObject ground = _scene.CreateObject("MeshGround");
        ground.Transform.LocalScale = new Vector3(4f, 1f, 4f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<MeshCollider>();
        GameObject crate = _scene.CreateObject("Crate");
        crate.Transform.Position = new Vector3(1.5f, 2f, 0f);
        crate.AddComponent<Rigidbody>();
        crate.AddComponent<BoxCollider>().Size = new Vector3(0.5f);

        Step(240);

        Assert.InRange(crate.Transform.Position.Y, 0.2f, 0.4f);
        Assert.InRange(crate.Transform.Position.X, 1.49f, 1.51f);
    }

    [Fact]
    public void PendingMeshImportDoesNotWarnAndRegistersWhenMeshBecomesAvailable()
    {
        MemoryLogSink sink = new();
        PhysicsModule physics = new();
        Scene.Scene scene = new("Pending mesh import");
        GameObject meshObject = scene.CreateObject("Pending mesh");
        meshObject.AddComponent<MeshCollider>();
        PhysicsMeshData mesh = new(
            [new Vector3(-1f, 0f, -1f), new Vector3(1f, 0f, -1f), new Vector3(0f, 0f, 1f)],
            [0, 1, 2]);
        physics.MeshLoadPending = _ => true;
        physics.MeshDataResolver = _ => null;
        physics.Initialize(ApplicationBuilder.Create().AddLoggerSink(sink).Build().Context);
        physics.AttachScene(scene);
        try
        {
            physics.Update(new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0));

            Assert.False(physics.TryGetStaticHandle(meshObject, out _));
            Assert.DoesNotContain(sink.GetEntries(), entry => entry.Level == LogLevel.Warning);

            physics.MeshLoadPending = _ => false;
            physics.MeshDataResolver = _ => mesh;
            physics.Update(new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0));

            Assert.True(physics.TryGetStaticHandle(meshObject, out _));
        }
        finally
        {
            physics.Shutdown();
        }
    }
    [Fact]
    public void ConvexMeshColliderSupportsDynamicBodies()
    {
        Vector3[] cubeVertices =
        [
            new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f),
            new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f), new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f),
        ];
        uint[] cubeIndices =
        [
            0, 1, 2, 0, 2, 3,
            5, 4, 7, 5, 7, 6,
            4, 0, 3, 4, 3, 7,
            1, 5, 6, 1, 6, 2,
            3, 2, 6, 3, 6, 7,
            4, 5, 1, 4, 1, 0,
        ];
        Vector3[] planeVertices =
        [
            new(-0.5f, 0f, -0.5f), new(0.5f, 0f, -0.5f), new(0.5f, 0f, 0.5f), new(-0.5f, 0f, 0.5f),
        ];
        uint[] planeIndices = [0, 1, 2, 0, 2, 3];
        _physics.MeshDataResolver = gameObject => gameObject.Name switch
        {
            "ConvexCrate" => new PhysicsMeshData(cubeVertices, cubeIndices),
            "ConvexGround" => new PhysicsMeshData(planeVertices, planeIndices),
            _ => null,
        };
        GameObject ground = _scene.CreateObject("ConvexGround");
        ground.Transform.LocalScale = new Vector3(8f, 1f, 8f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<MeshCollider>();
        GameObject crate = _scene.CreateObject("ConvexCrate");
        crate.Transform.Position = new Vector3(0f, 3f, 0f);
        crate.AddComponent<Rigidbody>();
        MeshCollider collider = crate.AddComponent<MeshCollider>();
        collider.Convex = true;

        Step(240);

        Assert.True(_physics.TryGetBodyHandle(crate, out _));
        Assert.InRange(crate.Transform.Position.Y, 0.4f, 0.6f);
        Assert.InRange(crate.Transform.Position.X, -0.05f, 0.05f);
    }

    [Fact]
    public void ConvexMeshColliderOnChildObjectCollides()
    {
        Vector3[] vertices =
        [
            new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f),
            new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f), new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f),
        ];
        uint[] indices =
        [
            0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7,
            1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0,
        ];
        _physics.MeshDataResolver = gameObject => gameObject.Name == "Body" ? new PhysicsMeshData(vertices, indices) : null;

        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0, -0.25f, 0);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(40f, 0.5f, 40f);

        GameObject wall = _scene.CreateObject("Wall");
        wall.Transform.Position = new Vector3(0, 1.5f, -8f);
        wall.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        wall.AddComponent<BoxCollider>().Size = new Vector3(20f, 4f, 1f);

        GameObject car = _scene.CreateObject("Car");
        car.Transform.Position = new Vector3(0, 0.55f, 0);
        car.AddComponent<Rigidbody>();
        GameObject body = _scene.CreateObject("Body");
        body.SetParent(car);
        body.Transform.LocalPosition = new Vector3(0, 0.5f, 0);
        body.AddComponent<MeshCollider>().Convex = true;

        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(car, out BodyHandle handle));
        _physics.World.SetBodyVelocity(handle, new Vector3(0f, 0f, -14f), Vector3.Zero);

        Step(120);

        Assert.InRange(car.Transform.Position.Z, -7.2f, -6.8f);
        Assert.True(car.Transform.Position.Y > -0.2f);
    }

    [Fact]
    public void ChildMeshColliderInertiaFollowsChildRotation()
    {
        Vector3[] vertices =
        [
            new(-0.5f, -2f, -0.5f), new(0.5f, -2f, -0.5f), new(0.5f, 2f, -0.5f), new(-0.5f, 2f, -0.5f),
            new(-0.5f, -2f, 0.5f), new(0.5f, -2f, 0.5f), new(0.5f, 2f, 0.5f), new(-0.5f, 2f, 0.5f),
        ];
        uint[] indices =
        [
            0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7,
            1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0,
        ];
        _physics.MeshDataResolver = gameObject => gameObject.Name == "Body" ? new PhysicsMeshData(vertices, indices) : null;

        GameObject car = _scene.CreateObject("Car");
        car.Transform.Position = new Vector3(0, 5, 0);
        Rigidbody body = car.AddComponent<Rigidbody>();
        body.Mass = 800f;
        GameObject child = _scene.CreateObject("Body");
        child.SetParent(car);
        child.Transform.LocalRotation = Quaternion.FromAxisAngle(Vector3.Right, -MathF.PI * 0.5f);
        child.AddComponent<MeshCollider>().Convex = true;

        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(car, out BodyHandle handle));
        var inertia = handle.Inertia;

        float yaw = inertia.M22;
        float roll = inertia.M33;
        Assert.InRange(yaw, 900f, 1400f);
        Assert.InRange(roll, 90f, 200f);
    }

    [Fact]
    public void TriangleMeshColliderIsStillSkippedForDynamicBodies()
    {
        Vector3[] vertices =
        [
            new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f),
            new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f), new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f),
        ];
        uint[] indices =
        [
            0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7,
            1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0,
        ];
        _physics.MeshDataResolver = gameObject => gameObject.Name == "TriangleCrate" ? new PhysicsMeshData(vertices, indices) : null;
        Ground();
        GameObject crate = _scene.CreateObject("TriangleCrate");
        crate.Transform.Position = new Vector3(0f, 3f, 0f);
        crate.AddComponent<Rigidbody>();
        crate.AddComponent<MeshCollider>();

        Step(120);

        Assert.False(_physics.TryGetBodyHandle(crate, out _));
        Assert.Equal(3f, crate.Transform.Position.Y, 3);
    }

    [Fact]
    public void DisabledRigidBodyRemovesPhysicsBodyWithoutCreatingStaticFallback()
    {
        GameObject crate = Crate();
        Rigidbody body = crate.GetComponent<Rigidbody>()!;
        BoxCollider collider = crate.GetComponent<BoxCollider>()!;
        _physics.Update(_time);
        Assert.Equal(1, _physics.World.BodyCount);
        Assert.True(_physics.TryGetBodyHandle(crate, out _));

        _physics.SimulationActive = false;
        body.Enabled = false;
        _physics.Update(_time);

        Assert.Equal(0, _physics.World.BodyCount);
        Assert.Equal(0, _physics.World.StaticCount);
        Assert.False(_physics.TryGetBodyHandle(crate, out _));
        Assert.False(_physics.TryGetStaticHandle(crate, out _));

        body.Enabled = true;
        _physics.Update(_time);

        Assert.Equal(1, _physics.World.BodyCount);
        Assert.Equal(0, _physics.World.StaticCount);
        Assert.True(_physics.TryGetBodyHandle(crate, out _));
        Assert.True(collider.IsActiveInHierarchy);
    }

    [Fact]
    public void DisabledColliderIsRemovedFromRaycastsAndReenabledWhilePaused()
    {
        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        BoxCollider collider = ground.AddComponent<BoxCollider>();
        collider.Size = new Vector3(10f, 1f, 10f);
        _physics.Update(_time);
        Assert.True(_physics.World.RayCast(new Vector3(0f, 2f, 0f), Vector3.Down, 4f, out _));

        _physics.SimulationActive = false;
        collider.Enabled = false;
        _physics.Update(_time);
        Assert.Equal(0, _physics.World.StaticCount);
        Assert.False(_physics.World.RayCast(new Vector3(0f, 2f, 0f), Vector3.Down, 4f, out _));

        collider.Enabled = true;
        _physics.Update(_time);
        Assert.Equal(1, _physics.World.StaticCount);
        Assert.True(_physics.World.RayCast(new Vector3(0f, 2f, 0f), Vector3.Down, 4f, out _));
    }

    [Fact]
    public void DisabledColliderLeavesOtherCompoundCollidersActive()
    {
        GameObject compound = _scene.CreateObject("Compound");
        compound.Transform.Position = new Vector3(0f, 4f, 0f);
        compound.AddComponent<Rigidbody>();
        BoxCollider left = compound.AddComponent<BoxCollider>();
        left.Center = new Vector3(-2f, 0f, 0f);
        SphereCollider right = compound.AddComponent<SphereCollider>();
        right.Center = new Vector3(2f, 0f, 0f);
        _physics.Update(_time);
        Assert.True(_physics.World.RayCast(new Vector3(-2f, 4f, 3f), Vector3.Forward, 6f, out _));
        Assert.True(_physics.World.RayCast(new Vector3(2f, 4f, 3f), Vector3.Forward, 6f, out _));

        left.Enabled = false;
        _physics.Update(_time);

        Assert.False(_physics.World.RayCast(new Vector3(-2f, 4f, 3f), Vector3.Forward, 6f, out _));
        Assert.True(_physics.World.RayCast(new Vector3(2f, 4f, 3f), Vector3.Forward, 6f, out _));
        Assert.True(_physics.TryGetBodyHandle(compound, out _));
    }

    [Fact]
    public void InactiveParentRemovesChildBodyAndRestoresOnReactivation()
    {
        GameObject parent = _scene.CreateObject("Parent");
        GameObject child = _scene.CreateObject("Child");
        child.SetParent(parent);
        child.AddComponent<Rigidbody>();
        child.AddComponent<BoxCollider>();
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(child, out _));

        parent.Active = false;
        _physics.Update(_time);

        Assert.Equal(0, _physics.World.BodyCount);
        Assert.False(_physics.TryGetBodyHandle(child, out _));

        parent.Active = true;
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(child, out _));
    }

    [Fact]
    public void ChangingBodySettingsWhilePausedAppliesWithoutAdvancingSimulation()
    {
        GameObject crate = Crate();
        Rigidbody body = crate.GetComponent<Rigidbody>()!;
        _physics.SimulationActive = false;
        body.UseGravity = false;
        body.LinearDamping = 0f;
        body.Constraints = RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotation;
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(crate, out BodyHandle handle));
        System.Numerics.Vector3 velocity = new(3f, 4f, 5f);
        _physics.World.SetBodyVelocity(handle, new Vector3(velocity.X, velocity.Y, velocity.Z));
        _physics.Update(_time);

        Assert.Equal(4.5f, crate.Transform.Position.Y);
        Assert.Equal(0f, _physics.World.GetBodyLinearVelocity(handle).X);
        Assert.Equal(4f, _physics.World.GetBodyLinearVelocity(handle).Y);

        _physics.SimulationActive = true;
        Step(60);

        Assert.InRange(crate.Transform.Position.Y, 8.4f, 8.6f);
        Assert.Equal(0f, crate.Transform.Position.X);
    }

    [Fact]
    public void ColliderWithoutRigidBodyCreatesStaticCollision()
    {
        GameObject ground = _scene.CreateObject("ColliderGround");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent<BoxCollider>().Size = new Vector3(10f, 1f, 10f);
        GameObject crate = _scene.CreateObject("DynamicCrate");
        crate.Transform.Position = new Vector3(0f, 3f, 0f);
        crate.AddComponent<Rigidbody>();
        crate.AddComponent<BoxCollider>().Size = Vector3.One;

        Step(240);

        Assert.InRange(crate.Transform.Position.Y, 0.48f, 0.52f);
        Assert.Equal(1, _physics.World.StaticCount);
    }

    [Fact]
    public void OffsetCompoundBodyKeepsTransformAtAuthoredOrigin()
    {
        GameObject crate = _scene.CreateObject("OffsetBody");
        crate.Transform.Position = new Vector3(2f, 3f, 4f);
        crate.AddComponent<Rigidbody>();
        crate.AddComponent<BoxCollider>().Center = new Vector3(1.5f, 0f, 0f);
        _physics.Update(_time);

        Assert.True(_physics.TryGetBodyHandle(crate, out BodyHandle bodyHandle));
        Vector3 centerOfMass = _physics.World.GetBodyPosition(bodyHandle);
        Assert.Equal(new Vector3(3.5f, 3f, 4f), centerOfMass);
        Assert.Equal(new Vector3(2f, 3f, 4f), crate.Transform.Position);

        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitY, 0.8f);
        crate.Transform.Rotation = rotation;
        _physics.Update(_time);

        Vector3 rotatedCenterOfMass = _physics.World.GetBodyPosition(bodyHandle);
        Vector3 expected = crate.Transform.Position + rotation.Rotate(new Vector3(1.5f, 0f, 0f));
        Assert.True((rotatedCenterOfMass - expected).Length < 0.0001f);
    }

    [Fact]
    public void RigidbodySettingsRoundTripWithoutPersistingSleepState()
    {
        GameObject crate = Crate();
        Rigidbody body = crate.GetComponent<Rigidbody>()!;
        body.Kind = RigidBodyKind.Kinematic;
        body.Mass = 4.5f;
        body.LinearDamping = 0.25f;
        body.AngularDamping = 0.75f;
        body.UseGravity = false;
        body.DetectCollisions = false;
        body.Interpolation = RigidbodyInterpolation.Extrapolate;
        body.CollisionDetection = RigidbodyCollisionDetection.Continuous;
        body.Constraints = RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotationZ;
        _physics.Update(_time);
        body.Sleep();

        string json = _scene.ToJson();
        Assert.DoesNotContain("isAwake", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isSleeping", json, StringComparison.OrdinalIgnoreCase);
        Scene.Scene restored = SceneManager.FromJson(json);
        Rigidbody restoredBody = Assert.IsType<Rigidbody>(restored.FindByName("Crate")!.GetComponent<Rigidbody>());

        Assert.Equal(RigidBodyKind.Kinematic, restoredBody.Kind);
        Assert.Equal(4.5f, restoredBody.Mass);
        Assert.Equal(0.25f, restoredBody.LinearDamping);
        Assert.Equal(0.75f, restoredBody.AngularDamping);
        Assert.False(restoredBody.UseGravity);
        Assert.False(restoredBody.DetectCollisions);
        Assert.Equal(RigidbodyInterpolation.Extrapolate, restoredBody.Interpolation);
        Assert.Equal(RigidbodyCollisionDetection.Continuous, restoredBody.CollisionDetection);
        Assert.Equal(RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotationZ, restoredBody.Constraints);
        Assert.True(restoredBody.IsAwake);
        Assert.False(restoredBody.IsSleeping);
    }

    [Fact]
    public void LegacySceneKindPropertyRestoresRigidBodyKind()
    {
        Scene.Scene restored = SceneManager.FromJson("""
            {
              "version": 1,
              "name": "Legacy",
              "objects": [
                {
                  "id": "10000000-0000-0000-0000-000000000001",
                  "name": "Body",
                  "components": [
                    {
                      "type": "RigidBody",
                      "properties": { "Kind": "Kinematic", "Mass": 3.0 }
                    }
                  ]
                }
              ]
            }
            """);

        Rigidbody body = restored.FindByName("Body")!.GetComponent<Rigidbody>()!;
        Assert.Equal(RigidBodyKind.Kinematic, body.Kind);
        Assert.Equal(3f, body.Mass);
    }

    [Fact]
    public void SceneReplacementClearsOldBodies()
    {
        Ground();
        Crate();
        Step(1);
        _physics.AttachScene(new Scene.Scene("Empty"));
        Step(1);
        Assert.Equal(0, _physics.World.StaticCount);
        Assert.Equal(0, _physics.World.BodyCount);
    }

    [Fact]
    public void RotatingGroundMakesSettledCrateMove()
    {
        GameObject ground = Ground();
        GameObject crate = Crate();
        Step(300);
        ground.Transform.Rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.5f);
        Step(120);
        Assert.True(MathF.Abs(crate.Transform.Position.X) > 0.2f);
    }

    [Fact]
    public void KinematicRotationTracksTransform()
    {
        GameObject crate = Crate();
        crate.GetComponent<Rigidbody>()!.Kind = RigidBodyKind.Kinematic;
        _physics.Update(_time);
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitY, 0.7f);
        crate.Transform.Rotation = rotation;
        _physics.Update(_time);
        Assert.True(_physics.TryGetBodyHandle(crate, out BodyHandle bodyHandle));
        Quaternion actual = _physics.World.GetBodyRotation(bodyHandle);
        Assert.True((actual.Rotate(Vector3.UnitX) - rotation.Rotate(Vector3.UnitX)).Length < 0.0001f);
    }

    public void Dispose() => _physics.Shutdown();

    [Fact]
    public void ChildCollidersFoldIntoParentBody()
    {
        GameObject ground = Ground();
        GameObject platform = _scene.CreateObject("Platform");
        platform.Transform.Position = new Vector3(0, 2.5f, 0);
        platform.AddComponent<Rigidbody>();
        BoxCollider body = platform.AddComponent<BoxCollider>();
        body.Size = new Vector3(0.4f, 0.3f, 0.4f);
        body.Center = new Vector3(0, 0.15f, 0);
        GameObject bumper = _scene.CreateObject("Bumper");
        bumper.SetParent(platform);
        BoxCollider plate = bumper.AddComponent<BoxCollider>();
        plate.Size = new Vector3(2f, 0.3f, 2f);
        plate.Center = new Vector3(0, -0.45f, 0);

        Step(240);
        Assert.InRange(platform.Transform.Position.Y, -0.25f, -0.05f);
        Assert.False(_physics.TryGetStaticHandle(bumper, out _),
            "A collider child without its own rigidbody must be folded into the parent body, not registered as static.");
        _ = ground;
    }

    [Fact]
    public void Layers_BlockCollisionsWhenMaskDisallows()
    {
        Ground();
        GameObject crate = Crate();
        crate.Transform.Position = new Vector3(0, 0.8f, 0);
        BoxCollider collider = crate.GetComponent<BoxCollider>()!;
        collider.PhysicsLayer = 1;
        _physics.SetLayerMasks([-1L & ~(1L << 1), -1L & ~(1L << 0)]);
        Step(120);
        Assert.True(crate.Transform.Position.Y < -1f,
            $"The crate should fall through the ground on a blocked layer, but it is at {crate.Transform.Position.Y}");
        _physics.SetLayerMasks([-1L, -1L]);
        crate.Transform.Position = new Vector3(3, 4.5f, 0);
        _physics.Synchronize();
        if (_physics.TryGetBodyHandle(crate, out BodyHandle crateHandle))
            _physics.World.SetBodyVelocity(crateHandle, Vector3.Zero);
        Step(300);
        Assert.InRange(crate.Transform.Position.Y - 0.7f, -0.77f, -0.73f);
    }

    [Fact]
    public void LayerMasksSurviveSceneReattachmentAndFilterCompoundColliders()
    {
        GameObject ground = Ground();
        ground.GetComponent<BoxCollider>()!.PhysicsLayer = 3;

        GameObject car = _scene.CreateObject("Layered car");
        car.Transform.Position = new Vector3(0f, 4f, 0f);
        car.AddComponent<Rigidbody>();
        BoxCollider raisedBox = car.AddComponent<BoxCollider>();
        raisedBox.Size = Vector3.One;
        raisedBox.Center = new Vector3(0f, 0.5f, 0f);
        raisedBox.PhysicsLayer = 1;
        GameObject lowCollider = _scene.CreateObject("Low child collider");
        lowCollider.SetParent(car);
        BoxCollider childBox = lowCollider.AddComponent<BoxCollider>();
        childBox.Size = new Vector3(0.4f);
        childBox.Center = new Vector3(0f, -0.7f, 0f);
        childBox.PhysicsLayer = 2;

        _physics.SetLayerMasks([-1, -5, -11, -9]);
        _physics.AttachScene(_scene);
        Step(300);

        Assert.InRange(car.Transform.Position.Y, -0.82f, -0.68f);
        Assert.False(_physics.TryGetStaticHandle(lowCollider, out _));
    }
    [Fact]
    public void Layers_KeepDefaultCollisionWhenMasksAllowEverything()
    {
        GameObject ground = Ground();
        GameObject crate = Crate();
        Step(300);
        Assert.InRange(crate.Transform.Position.Y - 0.7f, -0.77f, -0.73f);
        _ = ground;
    }

    [Fact]
    public void WheelColliderComponentAddsPhysicalSphereToChassisBody()
    {
        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0, 0f, 0);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        BoxCollider groundCollider = ground.AddComponent<BoxCollider>();
        groundCollider.Size = new Vector3(24, 0.25f, 24);
        groundCollider.Center = new Vector3(0, -0.125f, 0);

        GameObject car = _scene.CreateObject("Car");
        car.Transform.Position = new Vector3(0, 0.6f, 0);
        car.AddComponent<Rigidbody>();
        BoxCollider body = car.AddComponent<BoxCollider>();
        body.Size = new Vector3(0.4f, 0.3f, 0.6f);
        body.Center = new Vector3(0, 0.3f, 0);
        GameObject wheelFront = _scene.CreateObject("WheelFront");
        wheelFront.SetParent(car);
        WheelCollider wheel = wheelFront.AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0, 0.3f, -1.2f);
        wheel.Radius = 0.5f;
        GameObject wheelRear = _scene.CreateObject("WheelRear");
        wheelRear.SetParent(car);
        WheelCollider wheelRearComponent = wheelRear.AddComponent<WheelCollider>();
        wheelRearComponent.LocalAnchor = new Vector3(0, 0.3f, 1.2f);
        wheelRearComponent.Radius = 0.5f;

        GameObject obstacle = _scene.CreateObject("Obstacle");
        obstacle.Transform.Position = new Vector3(0, 0.25f, -2.4f);
        obstacle.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        BoxCollider obstacleCollider = obstacle.AddComponent<BoxCollider>();
        obstacleCollider.Size = new Vector3(1.5f, 0.5f, 0.5f);
        obstacleCollider.Center = new Vector3(0, 0f, 0);

        Step(120);
        if (_physics.TryGetBodyHandle(car, out BodyHandle carHandle))
        {
            _physics.World.SetBodyVelocity(carHandle, new Vector3(0, 0, -3f));
            _physics.World.SetBodyAwake(carHandle, true);
        }
        Step(240);
        Assert.True(car.Transform.Position.Z > -1.6f,
            $"The front wheel cylinder should stop the car at the obstacle face (its edge extends to carZ - 1.7), but the car reached {car.Transform.Position.Z}");
        bool sideHit = _physics.World.RayCast(car.Transform.Position + new Vector3(0.3f, 3f, -1.2f), new Vector3(0, -1f, 0), 6f, out Engine.Physics.PhysicsRayHit sideRay);
        float sideTop = car.Transform.Position.Y + 3f - sideRay.Distance;
        Assert.True(!sideHit || sideTop < car.Transform.Position.Y + 0.45f,
            $"The wheel collider must be a narrow cylinder: a ray 0.3 m off the axle hit at {sideTop:F2}, which is above the chassis and inside a sphere-shaped wheel.");
        _ = wheel;
        _ = wheelRearComponent;
        _ = ground;
        _ = obstacleCollider;
    }
}
