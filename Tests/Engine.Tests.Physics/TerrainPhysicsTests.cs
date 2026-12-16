using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class TerrainPhysicsTests : IDisposable
{
    private readonly PhysicsModule _physics = new();
    private readonly Scene.Scene _scene = new("Terrain collision tests");

    public TerrainPhysicsTests()
    {
        _physics.Initialize(ApplicationBuilder.Create().Build().Context);
        _physics.AttachScene(_scene);
    }

    public void Dispose() => _physics.Shutdown();

    [Fact]
    public void ColliderGizmoDrawsUniqueTriangleEdgesAndUpdatesWithTerrainAndTransform()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        TerrainCollider collider = terrain.Owner.AddComponent<TerrainCollider>();
        terrain.Data = new TerrainData(5, 4);
        terrain.SizeX = 8f;
        terrain.SizeZ = 6f;
        terrain.HeightScale = 3f;
        terrain.ChunkResolution = 2;
        terrain.Transform.LocalPosition = new(4f, 2f, -3f);
        terrain.Transform.LocalScale = new(2f, 3f, 4f);
        terrain.Transform.LocalRotation = Quaternion.FromAxisAngle(Vector3.Up, 0.7f);
        try
        {
            Verify();
            terrain.Data.SetHeight(2, 2, 2f);
            terrain.Transform.LocalPosition += Vector3.Up;
            Verify();
            DebugDraw.Clear();
            collider.Enabled = false;
            collider.OnDrawGizmos();
            Assert.False(DebugDraw.HasLines);
        }
        finally
        {
            DebugDraw.Clear();
        }

        void Verify()
        {
            DebugDraw.Clear();
            collider.OnDrawGizmos();
            DebugLineVertex[] actual = DebugDraw.GetSpan().ToArray();
            HashSet<(Vector3, Vector3)> expected = [];
            for (int z = 0; z < 2; z++)
            for (int x = 0; x < 2; x++)
            {
                TerrainGeometry.BuildChunk(terrain, x, z, 0, out Vertex[] vertices, out uint[] indices);
                for (int index = 0; index < indices.Length; index += 3)
                for (int edge = 0; edge < 3; edge++)
                {
                    Vector3 a = Vector3.TransformPoint(vertices[indices[index + edge]].Position, terrain.Transform.WorldMatrix);
                    Vector3 b = Vector3.TransformPoint(vertices[indices[index + (edge + 1) % 3]].Position, terrain.Transform.WorldMatrix);
                    if (!expected.Contains((b, a)))
                        expected.Add((a, b));
                }
            }
            Assert.Equal(expected.Count * 2, actual.Length);
            for (int index = 0; index < actual.Length; index += 2)
            {
                var edge = (actual[index].Position, actual[index + 1].Position);
                Assert.True(expected.Remove(edge) || expected.Remove((edge.Item2, edge.Item1)));
            }
            Assert.Empty(expected);
        }
    }

    [Fact]
    public void TerrainChunkMeshesRaycastUpdateLocallyAndAreRemovedOnDetach()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Owner.AddComponent<TerrainCollider>();
        terrain.Data = new TerrainData(5, 5);
        terrain.Width = 5;
        terrain.Depth = 5;
        terrain.SizeX = 4f;
        terrain.SizeZ = 4f;
        terrain.ChunkResolution = 2;

        _physics.Synchronize();
        PhysicsWorld world = _physics.World;
        Vector3 changedChunkRayOrigin = new(0.25f, 10f, 0.25f);
        Vector3 untouchedChunkRayOrigin = new(3f, 10f, 3f);
        Assert.True(world.RayCast(changedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit initialChanged));
        Assert.True(world.RayCast(untouchedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit initialUntouched));
        Assert.Equal(10f, initialChanged.Distance, 1);
        Assert.Equal(10f, initialUntouched.Distance, 1);

        terrain.Data.SetHeight(0, 0, 2f);
        _physics.Synchronize();

        Assert.True(world.RayCast(changedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit updatedChanged));
        Assert.True(world.RayCast(untouchedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit updatedUntouched));
        Assert.NotEqual(initialChanged.Distance, updatedChanged.Distance);
        Assert.Equal(initialUntouched.Distance, updatedUntouched.Distance, 1);

        terrain.Data.SetPaint(4, 4, 1f);
        _physics.Synchronize();

        Assert.True(world.RayCast(changedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit paintedChanged));
        Assert.True(world.RayCast(untouchedChunkRayOrigin, -Vector3.Up, 20f, out PhysicsRayHit paintedUntouched));
        Assert.Equal(updatedChanged.Distance, paintedChanged.Distance, 1);
        Assert.Equal(updatedUntouched.Distance, paintedUntouched.Distance, 1);

        _physics.DetachScene(_scene);
        Assert.False(_physics.IsWorldInitialized);

        _physics.AttachScene(new Scene.Scene("Empty scene after terrain detach"));
        Assert.False(_physics.World.RayCast(changedChunkRayOrigin, -Vector3.Up, 20f, out _));
        Assert.False(_physics.World.RayCast(untouchedChunkRayOrigin, -Vector3.Up, 20f, out _));
    }

    [Fact]
    public void EditingDefersCollisionUpdatesUntilStrokeFinishesOrSimulationStarts()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Owner.AddComponent<TerrainCollider>();
        terrain.Data = new TerrainData(5, 5);
        terrain.SizeX = terrain.SizeZ = 4f;
        terrain.ChunkResolution = 2;
        _physics.SimulationActive = false;
        _physics.Synchronize();
        Vector3 origin = new(0.25f, 10f, 0.25f);
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out PhysicsRayHit initial));
        terrain.IsEditing = true;
        terrain.Data.SetHeight(0, 0, 2f);
        _physics.Synchronize();
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out PhysicsRayHit deferred));
        Assert.Equal(initial.Distance, deferred.Distance);
        terrain.IsEditing = false;
        _physics.Synchronize();
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out PhysicsRayHit committed));
        Assert.True(committed.Distance < initial.Distance);
        terrain.IsEditing = true;
        terrain.Data.SetHeight(0, 0, 4f);
        _physics.SimulationActive = true;
        _physics.Synchronize();
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out PhysicsRayHit simulated));
        Assert.True(simulated.Distance < committed.Distance);
    }

    [Fact]
    public void TerrainCollisionRequiresEnabledColliderAndUsesItsPhysicsLayer()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(5, 5);
        terrain.Width = 5;
        terrain.Depth = 5;
        terrain.SizeX = 4f;
        terrain.SizeZ = 4f;
        TerrainCollider collider = terrain.Owner.AddComponent<TerrainCollider>();
        collider.PhysicsLayer = 3;
        collider.Enabled = false;
        Vector3 origin = new(1f, 10f, 1f);

        _physics.Synchronize();
        Assert.False(_physics.World.RayCast(origin, -Vector3.Up, 20f, out _));

        collider.Enabled = true;
        _physics.Synchronize();
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out _, layerMask: 1 << 3));
        Assert.False(_physics.World.RayCast(origin, -Vector3.Up, 20f, out _, layerMask: 1 << 2));

        collider.Enabled = false;
        _physics.Synchronize();
        Assert.False(_physics.World.RayCast(origin, -Vector3.Up, 20f, out _));
    }

    [Fact]
    public void TerrainColliderRemainsActiveWhenTerrainComponentIsDisabled()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(5, 5);
        terrain.Width = 5;
        terrain.Depth = 5;
        terrain.SizeX = 4f;
        terrain.SizeZ = 4f;
        terrain.Owner.AddComponent<TerrainCollider>();
        terrain.Enabled = false;
        Vector3 origin = new(1f, 10f, 1f);

        _physics.Synchronize();

        Assert.True(terrain.Owner.IsActiveInHierarchy);
        Assert.False(terrain.IsActiveInHierarchy);
        Assert.True(_physics.World.RayCast(origin, -Vector3.Up, 20f, out _));
    }

    [Theory]
    [InlineData(50f, 0f)]
    [InlineData(350f, 0f)]
    [InlineData(350f, 0.1f)]
    public void FastBodyCrossesTerrainChunkSeamsWithoutFalseImpacts(float speed, float slope)
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(201, 5);
        terrain.Width = 201;
        terrain.Depth = 5;
        terrain.SizeX = 200f;
        terrain.SizeZ = 8f;
        terrain.HeightScale = 1f;
        terrain.ChunkResolution = 4;
        terrain.Owner.AddComponent<TerrainCollider>();
        for (int z = 0; z < terrain.Data.Depth; z++)
            for (int x = 0; x < terrain.Data.Width; x++)
                terrain.Data.SetHeight(x, z, x * slope);
        _physics.Synchronize();
        PhysicsWorld world = _physics.World;
        Quaternion rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, MathF.Atan(slope));
        Vector3 start = new Vector3(5f, 5f * slope, 4f) + rotation.Rotate(new(0f, 0.51f, 0f));
        var body = world.AddDynamic(start, rotation,
            [new(PhysicsColliderKind.Box, Vector3.Zero, Quaternion.Identity, new(2f, 1f, 4f), 0f, string.Empty, null)], 1000f);
        world.ConfigureBody(body, new(LinearDamping: 0f, AngularDamping: 0f));
        world.SetBodyVelocity(body, rotation.Rotate(new(speed, 0f, 0f)));
        float previousX = rotation.Inverse.Rotate(start).X;
        for (int step = 0; step < 30; step++)
        {
            world.Step(1f / 60f);
            Vector3 velocity = rotation.Inverse.Rotate(world.GetBodyLinearVelocity(body));
            Vector3 position = rotation.Inverse.Rotate(world.GetBodyPosition(body));
            Assert.InRange(velocity.X, speed - 5f, speed + 0.1f);
            Assert.InRange(MathF.Abs(velocity.Y), 0f, 0.5f);
            Assert.InRange(position.Y, 0.49f, 0.52f);
            Assert.True(position.X - previousX >= velocity.X / 60f - 0.1f);
            previousX = position.X;
        }
    }

    [Fact]
    public void TerrainColliderCoversRemainderAndHasNoGapsAcrossChunkSeams()
    {
        Terrain terrain = _scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(10, 7);
        terrain.Width = 10;
        terrain.Depth = 7;
        terrain.SizeX = 9f;
        terrain.SizeZ = 6f;
        terrain.ChunkResolution = 4;
        terrain.HeightScale = 1f;
        for (int z = 0; z < terrain.Data.Depth; z++)
            for (int x = 0; x < terrain.Data.Width; x++)
                terrain.Data.SetHeight(x, z, x * 0.25f + z * 0.1f);
        terrain.Owner.AddComponent<TerrainCollider>();

        _physics.Synchronize();

        for (float x = 0.1f; x < 8.99f; x += 0.2f)
        for (float z = 0.1f; z < 5.99f; z += 0.2f)
        {
            float expectedHeight = x * 0.25f + z * 0.1f;
            Assert.True(_physics.World.RayCast(new Vector3(x, 20f, z), -Vector3.Up, 30f, out PhysicsRayHit hit));
            Assert.InRange(MathF.Abs((20f - expectedHeight) - hit.Distance), 0f, 0.01f);
        }
    }
}
