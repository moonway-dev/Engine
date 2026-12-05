using Engine.Mathematics;
using Engine.Scene;
using Engine.RHI;

namespace Engine.Rendering;

[InspectorTooltip("Renders a mesh from the project assets with a PBR material.")]
[InspectorCategory("Rendering", Order = 30)]
public class MeshRenderer : Component, ISceneReferenceRemappable
{
    public override bool AllowMultiplePerObject => true;

    [InspectorGroup("Rendering")]
    [InspectorTooltip("Optional object whose transform positions this mesh. Leave empty to use this object's transform.")]
    public EntityReference MeshTransform { get; set; }
    [InspectorGroup("Rendering")]
    [InspectorTooltip("Full renders in cameras and casts shadows. Off disables rendering. Shadows Only hides the mesh from cameras but keeps shadows and reflections. Render Only renders without casting shadows.")]
    public MeshRenderingMode RenderingMode { get; set; } = MeshRenderingMode.Full;

    [InspectorGroup("Rendering")]
    [InspectorTooltip("Material asset used to shade the mesh.")]
    public AssetReference MaterialAsset { get; set; }
    private string _resourceKey = string.Empty;

    [InspectorGroup("Rendering")]
    [InspectorAssetDrop("Mesh")]
    [InspectorTooltip("Path to a project mesh asset. Leave empty to disable drawing until a mesh is assigned.")]
    public string ResourceKey
    {
        get => _resourceKey;
        set
        {
            if (_resourceKey == value)
                return;
            _resourceKey = value;
            Mesh = null;
        }
    }
    private string _partId = string.Empty;

    [InspectorHidden]
    public List<MeshPart> Parts { get; set; } = [];

    [InspectorGroup("Rendering")]
    [InspectorTooltip("Name of the model part to render when the file contains multiple meshes. Leave empty to use the whole model.")]
    public string PartId
    {
        get => _partId;
        set
        {
            if (_partId == value)
                return;
            _partId = value;
            Mesh = null;
        }
    }

    [InspectorGroup("Material")]
    [InspectorTooltip("Base color used when no albedo texture is assigned.")]
    [InspectorColor]
    public Vector3 AlbedoColor { get; set; } = new(0.8f, 0.8f, 0.8f);
    [InspectorGroup("Level of Detail")]
    [InspectorTooltip("Auto picks a level of detail from screen size, Forced renders a specific LOD.")]
    public MeshLodMode LodMode { get; set; } = MeshLodMode.Auto;
    [InspectorGroup("Level of Detail")]
    [InspectorTooltip("Level of detail rendered when LOD Mode is Forced.")]
    [InspectorRange(0, 8)]
    public int ForcedLodLevel { get; set; }
    [InspectorGroup("Level of Detail")]
    [InspectorTooltip("Multiplier applied to the automatic LOD selection distance. Above 1 switches to lower detail earlier.")]
    [InspectorRange(0.05f, 4f)]
    public float LodBias { get; set; } = 1f;
    [InspectorGroup("Level of Detail")]
    [InspectorTooltip("Distance beyond which the coarsest level is used. Zero uses the project setting.")]
    [InspectorRange(0f, 4000f)]
    public float LodMaxDistance { get; set; }
    [InspectorGroup("Material")]
    [InspectorTooltip("How metallic the surface is: 0 is dielectric (plastic, wood), 1 is full metal.")]
    [InspectorRange(0f, 1f)]
    public float Metallic { get; set; }
    [InspectorGroup("Material")]
    [InspectorTooltip("Surface roughness: 0 is a sharp mirror, 1 is fully diffuse.")]
    [InspectorRange(0.045f, 1f)]
    public float Roughness { get; set; } = 0.5f;
    [InspectorGroup("Material")]
    [InspectorTooltip("Strength of the self-emission. Above 0 the object glows regardless of lighting.")]
    [InspectorRange(0f, 10f)]
    public float EmissiveIntensity { get; set; }
    [InspectorGroup("Material")]
    [InspectorTooltip("UV tiling of all material textures.")]
    public Vector2 UvScale { get; set; } = new(1f, 1f);
    [InspectorGroup("Material")]
    [InspectorTooltip("Intensity of the normal map detail.")]
    [InspectorRange(0f, 4f)]
    public float NormalScale { get; set; } = 1f;
    [InspectorGroup("Material")]
    [InspectorTooltip("How strongly the ambient occlusion texture darkens indirect lighting.")]
    [InspectorRange(0f, 1f)]
    public float AoStrength { get; set; } = 1f;
    [InspectorGroup("Textures")]
    [InspectorTooltip("Base color texture (albedo).")]
    public AssetReference AlbedoTexture { get; set; }
    [InspectorGroup("Textures")]
    [InspectorTooltip("Metallic mask texture. Uses the channel selected by the material.")]
    public AssetReference MetallicTexture { get; set; }
    [InspectorGroup("Textures")]
    [InspectorTooltip("Roughness mask texture. Uses the channel selected by the material.")]
    public AssetReference RoughnessTexture { get; set; }
    [InspectorGroup("Textures")]
    [InspectorTooltip("Tangent-space normal map.")]
    public AssetReference NormalTexture { get; set; }
    [InspectorGroup("Textures")]
    [InspectorTooltip("Ambient occlusion texture baked for the mesh.")]
    public AssetReference AmbientOcclusionTexture { get; set; }

    internal Mesh? Mesh { get; set; }
    internal Material? Material { get; set; }

    public void RemapSceneReferences(SceneReferenceMap references)
    {
        foreach (MeshPart part in Parts)
        {
            if (!part.MeshTransform.IsEmpty)
                part.MeshTransform = references.Remap(part.MeshTransform);
        }
    }
}
