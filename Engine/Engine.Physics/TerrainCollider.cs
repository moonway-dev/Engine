using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Physics;

[InspectorCategory("Physics", Order = 40)]
[InspectorTooltip("Enables physics collision for the Terrain component on this object.")]
public sealed class TerrainCollider : Component
{
    [InspectorLayer]
    [InspectorTooltip("Physics layer index from Project Settings; the collision matrix decides which layers interact.")]
    public int PhysicsLayer { get; set; }

    private sealed record Preview(long Revision, Vector3[] Points);
    private readonly Dictionary<(int X, int Z), Preview> _preview = [];
    private TerrainData? _data;
    private (int Resolution, float SizeX, float SizeZ, float HeightScale) _settings;
    private static readonly Vector4 GizmoColor = new(0.2f, 1f, 0.35f, 1f);

    public override void OnDrawGizmos()
    {
        if (!IsActiveInHierarchy || Owner.GetComponent<Terrain>() is not { Data: { } data } terrain)
            return;
        int resolution = Math.Clamp(terrain.ChunkResolution, 2, 1024);
        var settings = (resolution, terrain.SizeX, terrain.SizeZ, terrain.HeightScale);
        if (!ReferenceEquals(_data, data) || _settings != settings)
        {
            _preview.Clear();
            _data = data;
            _settings = settings;
        }
        int countX = (data.Width - 2) / resolution + 1;
        int countZ = (data.Depth - 2) / resolution + 1;
        Matrix4x4 matrix = terrain.Transform.WorldMatrix;
        for (int z = 0; z < countZ; z++)
        for (int x = 0; x < countX; x++)
        {
            long revision = data.GetHeightChunkRevision(x, z, resolution);
            if (!_preview.TryGetValue((x, z), out Preview? preview) || preview.Revision != revision)
            {
                TerrainGeometry.BuildChunk(terrain, x, z, 0, out Vertex[] vertices, out _);
                preview = new(revision, Array.ConvertAll(vertices, vertex => vertex.Position));
                _preview[(x, z)] = preview;
            }
            int columns = Math.Min(resolution, data.Width - 1 - x * resolution) + 1;
            int rows = Math.Min(resolution, data.Depth - 1 - z * resolution) + 1;
            Vector3[] points = preview.Points;
            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                int index = row * columns + column;
                Vector3 a = Vector3.TransformPoint(points[index], matrix);
                if (column + 1 < columns && (row + 1 < rows || z + 1 == countZ))
                    DebugDraw.DrawLine(a, Vector3.TransformPoint(points[index + 1], matrix), GizmoColor);
                if (row + 1 < rows && (column + 1 < columns || x + 1 == countX))
                    DebugDraw.DrawLine(a, Vector3.TransformPoint(points[index + columns], matrix), GizmoColor);
                if (column + 1 < columns && row + 1 < rows)
                    DebugDraw.DrawLine(Vector3.TransformPoint(points[index + 1], matrix),
                        Vector3.TransformPoint(points[index + columns], matrix), GizmoColor);
            }
        }
    }
}
