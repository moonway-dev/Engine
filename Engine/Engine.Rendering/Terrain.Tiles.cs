using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class Terrain
{
    [InspectorGroup("Tiles")]
    public string TileGroup { get; set; } = string.Empty;

    [InspectorGroup("Tiles")]
    [InspectorRange(0f, 1000000f)]
    public float StreamingDistance { get; set; }

    [InspectorGroup("Tiles")]
    [InspectorRange(1f, 4096f)]
    public int ResidentWeightBlockLimit { get; set; } = 128;

    [SceneIgnore]
    [InspectorHidden]
    public bool IsResident => Data is not null;

    public IEnumerable<Terrain> ConnectedTiles() => string.IsNullOrEmpty(TileGroup)
        ? [this]
        : Scene.AllComponents.OfType<Terrain>().Where(terrain => terrain.IsActiveInHierarchy && terrain.TileGroup == TileGroup);

    public float SampleHeightWithNeighbors(float x, float z, bool extrapolate = false)
    {
        TerrainData data = Data ?? throw new InvalidOperationException("Terrain data is not loaded.");
        float Fallback()
        {
            float value = data.SampleHeight(x / (data.Width - 1), z / (data.Depth - 1));
            if (!extrapolate)
                return value;
            float reflectedX = 2 * Math.Clamp(x, 0, data.Width - 1) - x;
            float reflectedZ = 2 * Math.Clamp(z, 0, data.Depth - 1) - z;
            return 2 * value - data.SampleHeight(reflectedX / (data.Width - 1), reflectedZ / (data.Depth - 1));
        }
        if (x >= 0 && z >= 0 && x <= data.Width - 1 && z <= data.Depth - 1 || string.IsNullOrEmpty(TileGroup))
            return Fallback();
        Vector3 world = Vector3.TransformPoint(new Vector3(x * SizeX / (data.Width - 1), 0, z * SizeZ / (data.Depth - 1)), Transform.WorldMatrix);
        foreach (Terrain neighbor in ConnectedTiles())
        {
            if (neighbor == this || neighbor.Data is not { } other)
                continue;
            Vector3 local = Vector3.TransformPoint(world, neighbor.Transform.WorldMatrix.Invert());
            float u = local.X / neighbor.SizeX, v = local.Z / neighbor.SizeZ;
            if (u < -0.00001f || v < -0.00001f || u > 1.00001f || v > 1.00001f)
                continue;
            Vector3 point = Vector3.TransformPoint(new Vector3(local.X, other.SampleHeight(u, v) * neighbor.HeightScale, local.Z), neighbor.Transform.WorldMatrix);
            return Vector3.TransformPoint(point, Transform.WorldMatrix.Invert()).Y / MathF.Max(MathF.Abs(HeightScale), 1e-6f);
        }
        return Fallback();
    }

    public float DistanceTo(Vector3 worldPosition)
    {
        Vector3 local = Vector3.TransformPoint(worldPosition, Transform.WorldMatrix.Invert());
        float x = Math.Clamp(local.X, 0, MathF.Max(SizeX, 0));
        float z = Math.Clamp(local.Z, 0, MathF.Max(SizeZ, 0));
        Vector3 offset = Vector3.TransformDirection(new Vector3(local.X - x, 0, local.Z - z), Transform.WorldMatrix);
        return offset.Length;
    }
}
