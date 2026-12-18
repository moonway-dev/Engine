using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

[InspectorTooltip("Renders a height field terrain using a separate height data asset.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed partial class Terrain : Component
{
    [InspectorGroup("Terrain")]
    [InspectorAssetDrop("TerrainData")]
    public AssetReference HeightDataAsset { get; set; }

    [InspectorGroup("Terrain")]
    [InspectorRange(2f, 65536f)]
    public int Width { get; set; } = 257;

    [InspectorGroup("Terrain")]
    [InspectorRange(2f, 65536f)]
    public int Depth { get; set; } = 257;

    [InspectorGroup("Terrain")]
    [InspectorRange(0.01f, 100000f)]
    public float SizeX { get; set; } = 256f;

    [InspectorGroup("Terrain")]
    [InspectorRange(0.01f, 100000f)]
    public float SizeZ { get; set; } = 256f;

    [InspectorGroup("Rendering")]
    public int TextureResolution { get; set; } = 2048;

    [SceneIgnore]
    [InspectorHidden]
    public int WeightMapResolution => TerrainSurfaceBaker.NormalizeResolution(TextureResolution);

    [InspectorGroup("Terrain")]
    [InspectorRange(1f, 1024f)]
    public int ChunkResolution { get; set; } = 64;

    [InspectorGroup("Terrain")]
    [InspectorRange(1f, 16f)]
    public int LodCount { get; set; } = 6;

    [InspectorGroup("Rendering")]
    [InspectorRange(0.1f, 16f)]
    public float MaximumPixelError { get; set; } = 1f;

    [InspectorGroup("Terrain")]
    [InspectorRange(0.001f, 100000f)]
    public float HeightScale { get; set; } = 1f;

    [InspectorGroup("Materials")]
    [InspectorAssetDrop("Material")]
    public AssetReference BaseMaterial { get; set; }

    [InspectorGroup("Materials")]
    [InspectorAssetDrop("Material")]
    public AssetReference Layer1Material { get; set; }

    [InspectorGroup("Materials")]
    [InspectorAssetDrop("Material")]
    public AssetReference Layer2Material { get; set; }

    [InspectorGroup("Materials")]
    [InspectorAssetDrop("Material")]
    public AssetReference Layer3Material { get; set; }

    [InspectorHidden]
    public List<AssetReference> AdditionalMaterials { get; set; } = [];

    [InspectorHidden]
    public bool AutoTextureByHeight { get; set; }

    [InspectorHidden]
    public float AutoTextureStartHeight { get; set; }

    [InspectorHidden]
    public float AutoTextureHeightInterval { get; set; } = 10f;

    [InspectorHidden]
    public float AutoTextureBlendDistance { get; set; } = 2f;

    [InspectorRange(0f, 1f)]
    public float MicroHeightBlend { get; set; }

    [InspectorRange(0f, 1f)]
    public float TriplanarBlend { get; set; }

    [InspectorRange(0f, 1f)]
    public float TilingVariation { get; set; }

    [InspectorRange(-100f, 100f)]
    public float DisplacementScale { get; set; } = 1f;

    public bool AutoTextureBySlope { get; set; }

    [InspectorRange(0f, 90f)]
    public float AutoTextureSlopeStart { get; set; } = 30f;

    [InspectorRange(0f, 90f)]
    public float AutoTextureSlopeEnd { get; set; } = 60f;

    public int AutoTextureSlopeLayer { get; set; } = 1;

    [SceneIgnore]
    [InspectorHidden]
    public TerrainData? Data { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public bool IsEditing { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public bool BrushPreview { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public float BrushRadius { get; set; } = 5f;

    [SceneIgnore]
    [InspectorHidden]
    public bool BrushSquare { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public float BrushRotation { get; set; }

    public AssetReference GetLayerMaterial(int index) => index switch
    {
        0 => BaseMaterial,
        1 => Layer1Material,
        2 => Layer2Material,
        3 => Layer3Material,
        _ when index >= 4 && index - 4 < AdditionalMaterials.Count => AdditionalMaterials[index - 4],
        _ => default,
    };

    public override void OnSceneGUI(SceneHandles handles)
    {
        if (!BrushPreview || !Raycast(handles.RayOrigin, handles.RayDirection, out Vector3 hit))
            return;
        handles.Color = Color.White;
        handles.DepthTest = true;
        if (!BrushSquare)
            handles.Circle(hit, Transform.Rotation.Rotate(Vector3.Up), BrushRadius);
        else
        {
            Quaternion rotation = Transform.Rotation * Quaternion.FromAxisAngle(Vector3.Up, BrushRotation * (MathF.PI / 180f));
            Vector3 x = rotation.Rotate(Vector3.UnitX) * BrushRadius;
            Vector3 z = rotation.Rotate(Vector3.UnitZ) * BrushRadius;
            handles.Line(hit - x - z, hit + x - z);
            handles.Line(hit + x - z, hit + x + z);
            handles.Line(hit + x + z, hit - x + z);
            handles.Line(hit - x + z, hit - x - z);
        }
    }

    public void LoadData(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Data = TerrainData.FromStream(stream);
        if (Data.WeightLayerCount < 4 + AdditionalMaterials.Count)
            Data.ResizeLayers(4 + AdditionalMaterials.Count);
        Width = Data.Width;
        Depth = Data.Depth;
    }

    public float SampleHeight(Vector3 worldPosition)
    {
        if (Data is not { } data)
            throw new InvalidOperationException("Terrain data is not loaded.");
        Vector3 local = Vector3.TransformPoint(worldPosition, Transform.WorldMatrix.Invert());
        float height = data.SampleHeight(local.X / SizeX, local.Z / SizeZ) * HeightScale;
        return Vector3.TransformPoint(new Vector3(local.X, height, local.Z), Transform.WorldMatrix).Y;
    }

    public bool Raycast(Vector3 origin, Vector3 direction, out Vector3 hit, float maxDistance = 100000f)
    {
        hit = default;
        if (Data is not { } data || SizeX <= 0f || SizeZ <= 0f || direction.LengthSquared < 1e-12f)
            return false;
        direction = direction.Normalized;
        Matrix4x4 inverse = Transform.WorldMatrix.Invert();
        Vector3 localOrigin = Vector3.TransformPoint(origin, inverse);
        Vector3 localDirection = Vector3.TransformDirection(direction, inverse);
        float enter = 0f;
        float exit = maxDistance;
        if (!ClipAxis(localOrigin.X, localDirection.X, SizeX, ref enter, ref exit)
            || !ClipAxis(localOrigin.Z, localDirection.Z, SizeZ, ref enter, ref exit))
            return false;
        float cellX = SizeX / (data.Width - 1);
        float cellZ = SizeZ / (data.Depth - 1);
        Vector3 entry = localOrigin + localDirection * enter;
        int x = Math.Clamp((int)(entry.X / cellX), 0, data.Width - 2);
        int z = Math.Clamp((int)(entry.Z / cellZ), 0, data.Depth - 2);
        int stepX = Math.Sign(localDirection.X);
        int stepZ = Math.Sign(localDirection.Z);
        float nextX = stepX == 0 ? float.PositiveInfinity : ((stepX > 0 ? x + 1 : x) * cellX - localOrigin.X) / localDirection.X;
        float nextZ = stepZ == 0 ? float.PositiveInfinity : ((stepZ > 0 ? z + 1 : z) * cellZ - localOrigin.Z) / localDirection.Z;
        float deltaX = stepX == 0 ? float.PositiveInfinity : MathF.Abs(cellX / localDirection.X);
        float deltaZ = stepZ == 0 ? float.PositiveInfinity : MathF.Abs(cellZ / localDirection.Z);
        while (x >= 0 && x < data.Width - 1 && z >= 0 && z < data.Depth - 1 && enter <= exit)
        {
            Vector3 a = new(x * cellX, data.GetHeight(x, z) * HeightScale, z * cellZ);
            Vector3 b = new((x + 1) * cellX, data.GetHeight(x + 1, z) * HeightScale, z * cellZ);
            Vector3 c = new(x * cellX, data.GetHeight(x, z + 1) * HeightScale, (z + 1) * cellZ);
            Vector3 d = new((x + 1) * cellX, data.GetHeight(x + 1, z + 1) * HeightScale, (z + 1) * cellZ);
            float end = MathF.Min(exit, MathF.Min(nextX, nextZ));
            if ((IntersectTriangle(localOrigin, localDirection, a, c, b, out float first) && first >= enter - 1e-4f && first <= end + 1e-4f)
                || (IntersectTriangle(localOrigin, localDirection, b, c, d, out first) && first >= enter - 1e-4f && first <= end + 1e-4f))
            {
                hit = origin + direction * first;
                return true;
            }
            if (nextX < nextZ)
            {
                enter = nextX;
                nextX += deltaX;
                x += stepX;
            }
            else if (float.IsPositiveInfinity(nextZ))
                break;
            else
            {
                enter = nextZ;
                nextZ += deltaZ;
                z += stepZ;
            }
        }
        return false;
    }

    private static bool ClipAxis(float origin, float direction, float maximum, ref float enter, ref float exit)
    {
        if (MathF.Abs(direction) < 1e-8f)
            return origin >= 0f && origin <= maximum;
        float a = -origin / direction;
        float b = (maximum - origin) / direction;
        enter = MathF.Max(enter, MathF.Min(a, b));
        exit = MathF.Min(exit, MathF.Max(a, b));
        return enter <= exit;
    }

    private static bool IntersectTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0f;
        Vector3 edge1 = b - a;
        Vector3 edge2 = c - a;
        Vector3 p = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, p);
        if (MathF.Abs(determinant) < 1e-8f)
            return false;
        float inverse = 1f / determinant;
        Vector3 offset = origin - a;
        float u = Vector3.Dot(offset, p) * inverse;
        if (u < 0f || u > 1f)
            return false;
        Vector3 q = Vector3.Cross(offset, edge1);
        float v = Vector3.Dot(direction, q) * inverse;
        if (v < 0f || u + v > 1f)
            return false;
        distance = Vector3.Dot(edge2, q) * inverse;
        return distance >= 0f;
    }
}
