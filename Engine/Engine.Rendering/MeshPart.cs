using System.Text.Json.Serialization;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public sealed class MeshPart
{
    [JsonConstructor]
    public MeshPart() { }

    static MeshPart()
    {
        SceneSerializer.RegisterSupportedType(typeof(MeshPart));
        SceneSerializer.RegisterSupportedType(typeof(MaterialProperties));
    }

    public string PartId { get; set; } = string.Empty;

    public EntityReference MeshTransform { get; set; }

    public AssetReference MaterialAsset { get; set; }

    public MaterialProperties Properties { get; set; } = new();

    internal Mesh? Mesh { get; set; }

    internal string MeshKey { get; set; } = string.Empty;

    public MeshPart Clone() => new()
    {
        PartId = PartId,
        MeshTransform = MeshTransform,
        MaterialAsset = MaterialAsset,
        Properties = Properties with { },
    };
}