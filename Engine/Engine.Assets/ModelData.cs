using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public sealed record ModelPart(string Id, string Name, int FirstIndex, int IndexCount)
{
    internal const string LocalSuffix = "@local";

    public int NodeIndex { get; init; } = -1;
    public string LocalId => Id + LocalSuffix;
}

public sealed record ModelNode(string Name, int ParentIndex, Vector3 Position, Quaternion Rotation, Vector3 Scale);

public sealed record ModelData(Vertex[] Vertices, uint[] Indices, ModelPart[] Parts)
{
    public ModelNode[] Nodes { get; init; } = [];
    internal Vertex[]? LocalVertices { get; init; }

    public (Vertex[] Vertices, uint[] Indices) ExtractPart(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return (Vertices, Indices);
        bool local = LocalVertices is not null && id.EndsWith(ModelPart.LocalSuffix, StringComparison.Ordinal);
        string partId = local ? id[..^ModelPart.LocalSuffix.Length] : id;
        ModelPart part = Parts.FirstOrDefault(value => value.Id == partId)
            ?? throw new InvalidDataException($"Model part '{id}' does not exist.");
        Vertex[] sourceVertices = local ? LocalVertices! : Vertices;
        if (part.FirstIndex == 0 && part.IndexCount == Indices.Length)
            return (sourceVertices, Indices);
        Dictionary<uint, uint> remap = [];
        List<Vertex> vertices = [];
        uint[] indices = new uint[part.IndexCount];
        for (int i = 0; i < indices.Length; i++)
        {
            uint source = Indices[part.FirstIndex + i];
            if (!remap.TryGetValue(source, out uint destination))
            {
                destination = (uint)vertices.Count;
                remap.Add(source, destination);
                vertices.Add(sourceVertices[source]);
            }
            indices[i] = destination;
        }
        return ([.. vertices], indices);
    }
}
