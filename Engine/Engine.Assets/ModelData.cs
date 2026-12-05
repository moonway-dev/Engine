using Engine.Animation;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public sealed record ModelPart(string Id, string Name, int FirstIndex, int IndexCount)
{
    internal const string LocalSuffix = "@local";

    public int NodeIndex { get; init; } = -1;

    public int MaterialIndex { get; init; } = -1;

    public string LocalId => Id + LocalSuffix;
}

public sealed record ModelNode(string Name, int ParentIndex, Vector3 Position, Quaternion Rotation, Vector3 Scale);

public enum ModelTextureSemantic
{
    Albedo,
    Normal,
    Emission,
}

public sealed record ModelTextureSource
{
    public string? Path { get; init; }

    public byte[]? Data { get; init; }

    public string FormatHint { get; init; } = string.Empty;

    public string SuggestedExtension => FormatHint.ToLowerInvariant() switch
    {
        "png" => ".png",
        "jpg" or "jpeg" => ".jpg",
        "tga" => ".tga",
        "bmp" => ".bmp",
        "dds" => ".dds",
        _ => ".bin",
    };
}

public sealed record ModelMaterialTexture(ModelTextureSemantic Semantic, ModelTextureSource Source);

public sealed record ModelMaterial(
    string Name,
    Vector3 BaseColor,
    float Metallic,
    float Roughness,
    float Opacity,
    Vector3 EmissionColor,
    ModelMaterialTexture[] Textures)
{
    public bool HasEmbeddedTexture => Textures.Any(texture => texture.Source.Data is { Length: > 0 });

    public bool HasTexture => Textures.Length > 0;
}

public sealed record ModelData(Vertex[] Vertices, uint[] Indices, ModelPart[] Parts)
{
    public ModelNode[] Nodes { get; init; } = [];

    public ModelMaterial[] Materials { get; init; } = [];

    public Skeleton? Skeleton { get; init; }

    public SkinWeights? Skin { get; init; }

    public AnimationClip[] Clips { get; init; } = [];

    internal Vertex[]? LocalVertices { get; init; }

    public bool HasEmbeddedTextures => Materials.Any(material => material.HasEmbeddedTexture);

    public bool HasExternalTextures => Materials.Any(material =>
        material.Textures.Any(texture => !string.IsNullOrEmpty(texture.Source.Path)));

    public bool IsSkinned => Skeleton is { JointCount: > 0 } && Skin is not null;

    public (Vertex[] Vertices, uint[] Indices) ExtractPart(string? id) => ExtractPart(id, out _);

    public (Vertex[] Vertices, uint[] Indices) ExtractPart(string? id, out int[] sourceIndices)
    {
        if (string.IsNullOrEmpty(id))
        {
            sourceIndices = [];
            return (Vertices, Indices);
        }
        bool local = LocalVertices is not null && id.EndsWith(ModelPart.LocalSuffix, StringComparison.Ordinal);
        string partId = local ? id[..^ModelPart.LocalSuffix.Length] : id;
        ModelPart part = Parts.FirstOrDefault(value => value.Id == partId)
            ?? throw new InvalidDataException($"Model part '{id}' does not exist.");
        Vertex[] sourceVertices = local ? LocalVertices! : Vertices;
        if (part.FirstIndex == 0 && part.IndexCount == Indices.Length)
        {
            sourceIndices = [];
            return (sourceVertices, Indices);
        }
        Dictionary<uint, uint> remap = [];
        List<Vertex> vertices = [];
        List<int> mapping = [];
        uint[] indices = new uint[part.IndexCount];
        for (int i = 0; i < indices.Length; i++)
        {
            uint source = Indices[part.FirstIndex + i];
            if (!remap.TryGetValue(source, out uint destination))
            {
                destination = (uint)vertices.Count;
                remap.Add(source, destination);
                vertices.Add(sourceVertices[source]);
                mapping.Add((int)source);
            }
            indices[i] = destination;
        }
        sourceIndices = [.. mapping];
        return ([.. vertices], indices);
    }

    public SkinWeights? ExtractPartSkin(string? id)
    {
        if (Skin is null)
            return null;
        ExtractPart(id, out int[] sourceIndices);
        if (sourceIndices.Length == 0)
            return Skin;
        int influences = SkinWeights.InfluencesPerVertex;
        ushort[] joints = new ushort[sourceIndices.Length * influences];
        float[] weights = new float[joints.Length];
        ReadOnlySpan<ushort> sourceJoints = Skin.JointIndices;
        ReadOnlySpan<float> sourceWeights = Skin.Weights;
        for (int index = 0; index < sourceIndices.Length; index++)
        {
            int source = sourceIndices[index] * influences;
            int destination = index * influences;
            for (int influence = 0; influence < influences; influence++)
            {
                joints[destination + influence] = sourceJoints[source + influence];
                weights[destination + influence] = sourceWeights[source + influence];
            }
        }
        return new SkinWeights(joints, weights);
    }
}
