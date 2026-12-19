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
    public EntityReference MeshTransform
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            NotifyComponentChanged();
        }
    }
    [InspectorGroup("Rendering")]
    [InspectorTooltip("Full renders in cameras and casts shadows. Off disables rendering. Shadows Only hides the mesh from cameras but keeps shadows and reflections. Render Only renders without casting shadows.")]
    public MeshRenderingMode RenderingMode
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            NotifyComponentChanged();
        }
    } = MeshRenderingMode.Full;

    [InspectorGroup("Rendering")]
    [InspectorTooltip("Material asset used to shade the mesh.")]
    public AssetReference MaterialAsset
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            NotifyComponentChanged();
        }
    }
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
            if (Owner is not null)
                Scene.NotifyChanged(Owner, this, SceneChangeKind.ComponentChanged);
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
            if (Owner is not null)
                Scene.NotifyChanged(Owner, this, SceneChangeKind.ComponentChanged);
        }
    }

    [InspectorGroup("Material")]
    [InspectorTooltip("Base color used when no albedo texture is assigned.")]
    [InspectorColor]
    public Vector3 AlbedoColor { get; set; } = new(0.8f, 0.8f, 0.8f);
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
    [InspectorGroup("Textures")]
    [InspectorTooltip("Height map used to displace tessellated clusters. Mid grey leaves the surface unchanged.")]
    public AssetReference HeightTexture { get; set; }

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

[InspectorTooltip("Projects a texture onto nearby surfaces as a decal.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class Decal : Component
{
    [InspectorGroup("Decal")]
    [InspectorAssetDrop("Material")]
    [InspectorTooltip("Material used to render the decal.")]
    public AssetReference MaterialAsset { get; set; }

    [InspectorGroup("Decal")]
    [InspectorAssetDrop("Texture")]
    [InspectorTooltip("Texture projected onto surfaces.")]
    public AssetReference Texture { get; set; }

    [InspectorGroup("Decal")]
    [InspectorColor]
    public Color Color { get; set; } = Color.White;

    [InspectorGroup("Decal")]
    [InspectorTooltip("Projection volume dimensions in local space.")]
    public Vector3 Size { get; set; } = new(1f, 1f, 1f);

    [InspectorGroup("Decal")]
    [InspectorRange(0f, 1f)]
    public float Opacity { get; set; } = 1f;

    [InspectorGroup("Decal")]
    [InspectorLabel("Angle Fade")]
    [InspectorRange(0f, 180f)]
    public float AngleFade { get; set; } = 90f;
}
