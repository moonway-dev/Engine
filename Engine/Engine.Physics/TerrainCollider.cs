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
        int gridStep = Math.Max(1, (int)Math.Ceiling((double)Math.Max(data.Width - 1, data.Depth - 1) / 128));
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
            int[] selectedColumns = Enumerable.Range(0, columns).Where(i => i == 0 || i == columns - 1 || (x * resolution + i) % gridStep == 0).ToArray();
            int[] selectedRows = Enumerable.Range(0, rows).Where(i => i == 0 || i == rows - 1 || (z * resolution + i) % gridStep == 0).ToArray();
            foreach (int row in selectedRows)
                if (row != rows - 1 || z == countZ - 1)
                    for (int i = 0; i + 1 < selectedColumns.Length; i++)
                        DebugDraw.DrawLine(Vector3.TransformPoint(points[row * columns + selectedColumns[i]], matrix),
                            Vector3.TransformPoint(points[row * columns + selectedColumns[i + 1]], matrix), GizmoColor);
            foreach (int column in selectedColumns)
                if (column != columns - 1 || x == countX - 1)
                    for (int i = 0; i + 1 < selectedRows.Length; i++)
                        DebugDraw.DrawLine(Vector3.TransformPoint(points[selectedRows[i] * columns + column], matrix),
                            Vector3.TransformPoint(points[selectedRows[i + 1] * columns + column], matrix), GizmoColor);
        }
    }
}
