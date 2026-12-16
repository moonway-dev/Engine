using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Physics;

public sealed partial class PhysicsModule
{
    private sealed record TerrainBody(StaticHandle Handle, TerrainData Data, long Revision, int Resolution,
        float SizeX, float SizeZ, float HeightScale, Vector3 Scale, Vector3 Position, Quaternion Rotation, int Layer);

    private readonly Dictionary<(Terrain Terrain, int X, int Z), TerrainBody> _terrainBodies = [];

    private void SyncTerrainBodies()
    {
        HashSet<(Terrain Terrain, int X, int Z)> active = [];
        foreach (Terrain terrain in _attachedScene!.AllComponents.OfType<Terrain>())
        {
            TerrainCollider? collider = terrain.Owner.GetComponent<TerrainCollider>();
            if (!terrain.Owner.IsActiveInHierarchy || collider is not { IsActiveInHierarchy: true } || terrain.Data is not { } data)
                continue;
            int resolution = Math.Clamp(terrain.ChunkResolution, 2, 1024);
            int layer = Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1);
            int countX = (data.Width - 1 + resolution - 1) / resolution;
            int countZ = (data.Depth - 1 + resolution - 1) / resolution;
            Vector3 scale = terrain.Transform.Scale;
            Vector3 position = terrain.Transform.Position;
            Quaternion rotation = terrain.Transform.Rotation;
            for (int z = 0; z < countZ; z++)
            for (int x = 0; x < countX; x++)
            {
                var key = (terrain, x, z);
                active.Add(key);
                if (!SimulationActive && terrain.IsEditing && _terrainBodies.ContainsKey(key))
                    continue;
                long revision = data.GetHeightChunkRevision(x, z, resolution);
                if (_terrainBodies.TryGetValue(key, out TerrainBody? body)
                    && ReferenceEquals(body.Data, data) && body.Revision == revision && body.Resolution == resolution
                    && body.SizeX == terrain.SizeX && body.SizeZ == terrain.SizeZ && body.HeightScale == terrain.HeightScale
                    && body.Scale == scale && body.Layer == layer)
                {
                    if (body.Position != position || body.Rotation != rotation)
                    {
                        _world!.SetStaticPose(body.Handle, position, rotation);
                        _terrainBodies[key] = body with { Position = position, Rotation = rotation };
                    }
                    continue;
                }
                TerrainGeometry.BuildChunk(terrain, x, z, 0, out Vertex[] vertices, out uint[] indices);
                var mesh = new PhysicsMeshData(Array.ConvertAll(vertices, vertex => vertex.Position), indices);
                var spec = new PhysicsColliderSpec(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity,
                    scale, 0f, $"terrain:{terrain.Id}:{x}:{z}", mesh,
                    Layer: layer);
                StaticHandle handle = _world!.AddStatic(position, rotation, [spec]);
                if (body is not null)
                    _world.RemoveStatic(body.Handle);
                _terrainBodies[key] = new TerrainBody(handle, data, revision, resolution, terrain.SizeX,
                    terrain.SizeZ, terrain.HeightScale, scale, position, rotation, layer);
            }
        }
        foreach (var key in _terrainBodies.Keys.Where(key => !active.Contains(key)).ToArray())
        {
            _world!.RemoveStatic(_terrainBodies[key].Handle);
            _terrainBodies.Remove(key);
        }
    }

    private void ClearTerrainBodies()
    {
        if (_world is not null)
            foreach (TerrainBody body in _terrainBodies.Values)
                _world.RemoveStatic(body.Handle);
        _terrainBodies.Clear();
    }
}
