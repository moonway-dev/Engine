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
