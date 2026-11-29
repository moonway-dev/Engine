using Assimp;
using Engine.Mathematics;
using Engine.Rendering;
using AssimpScene = Assimp.Scene;
using AssimpMesh = Assimp.Mesh;
using AssimpMatrix4x4 = Assimp.Matrix4x4;
using EngineVector2 = Engine.Mathematics.Vector2;
using EngineVector3 = Engine.Mathematics.Vector3;

namespace Engine.Assets;

public static class FbxModelLoader
{
    public static ModelData LoadModel(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using AssimpContext context = new();
        using Stream sourceStream = Engine.Core.VirtualFileSystem.OpenRead(path);
        AssimpScene scene = context.ImportFileFromStream(
            sourceStream,
            PostProcessSteps.Triangulate | PostProcessSteps.SortByPrimitiveType,
            Path.GetExtension(path).TrimStart('.'));
        if (scene is null || scene.MeshCount == 0 || scene.RootNode is null)
            throw new InvalidDataException($"FBX file '{path}' contains no meshes.");

        List<Vertex> vertices = [];
        List<Vertex> localVertices = [];
        List<uint> indices = [];
        List<ModelPart> parts = [];
        List<ModelPart> mirroredParts = [];
        List<ModelNode> nodes = [];
        Node root = scene.RootNode;
        if (!root.HasMeshes && root.Transform == AssimpMatrix4x4.Identity)
        {
            foreach (Node child in root.Children)
                ImportNode(child, -1, AssimpMatrix4x4.Identity);
        }
        else
        {
            ImportNode(root, -1, AssimpMatrix4x4.Identity);
        }
        if (vertices.Count == 0 || indices.Count == 0)
            throw new InvalidDataException($"FBX file '{path}' contains no triangle geometry.");

        Vertex[] result = [.. vertices];
        Vertex[] localResult = [.. localVertices];
        uint[] resultIndices = [.. indices];
        GenerateMissingNormals(localResult, resultIndices, cancellationToken);
        MeshTangents.Generate(localResult, resultIndices, cancellationToken);
        foreach (ModelPart part in mirroredParts)
        {
            for (int i = part.FirstIndex; i < part.FirstIndex + part.IndexCount; i += 3)
                (resultIndices[i + 1], resultIndices[i + 2]) = (resultIndices[i + 2], resultIndices[i + 1]);
        }
        GenerateMissingNormals(result, resultIndices, cancellationToken);
        MeshTangents.Generate(result, resultIndices, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new ModelData(result, resultIndices, [.. parts]) { Nodes = [.. nodes], LocalVertices = localResult };

        void ImportNode(Node node, int parentIndex, AssimpMatrix4x4 parentTransform)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssimpMatrix4x4 localTransform = node.Transform;
            AssimpMatrix4x4 transform = localTransform * parentTransform;
            System.Numerics.Matrix4x4 matrix = new(
                localTransform.A1, localTransform.B1, localTransform.C1, localTransform.D1,
                localTransform.A2, localTransform.B2, localTransform.C2, localTransform.D2,
                localTransform.A3, localTransform.B3, localTransform.C3, localTransform.D3,
                localTransform.A4, localTransform.B4, localTransform.C4, localTransform.D4);
            System.Numerics.Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position);
            int nodeIndex = nodes.Count;
            nodes.Add(new ModelNode(
                string.IsNullOrWhiteSpace(node.Name) ? $"Node_{nodeIndex}" : node.Name,
                parentIndex,
                new EngineVector3(position.X, position.Y, position.Z),
                new Engine.Mathematics.Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W),
                new EngineVector3(scale.X, scale.Y, scale.Z)));
            foreach (int meshIndex in node.MeshIndices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (meshIndex < 0 || meshIndex >= scene.MeshCount)
                    continue;
                AssimpMesh mesh = scene.Meshes[meshIndex];
                if (mesh.VertexCount == 0 || mesh.FaceCount == 0)
                    continue;
                int firstIndex = indices.Count;
                uint vertexBase = checked((uint)vertices.Count);
                bool hasNormals = mesh.HasNormals;
                bool hasUv = mesh.TextureCoordinateChannelCount > 0;
                bool mirrored = transform.Determinant() < 0f;
                AssimpMatrix4x4 normalTransform = transform;
                normalTransform.Inverse();
                normalTransform.Transpose();
                for (int vertexIndex = 0; vertexIndex < mesh.VertexCount; vertexIndex++)
                {
                    if ((vertexIndex & 4095) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    Assimp.Vector3D meshPosition = mesh.Vertices[vertexIndex];
                    Assimp.Vector3D normal = hasNormals ? mesh.Normals[vertexIndex] : default;
                    Assimp.Vector3D uv = hasUv ? mesh.TextureCoordinateChannels[0][vertexIndex] : default;
                    Vertex vertex = new()
                    {
                        Position = ToEngine(meshPosition),
                        Normal = ToEngine(normal).Normalized,
                        UV = hasUv ? new EngineVector2(uv.X, 1f - uv.Y) : EngineVector2.Zero,
                    };
                    localVertices.Add(vertex);
                    vertex.Position = TransformPosition(transform, meshPosition);
                    vertex.Normal = TransformDirection(normalTransform, normal).Normalized;
                    vertices.Add(vertex);
                }
                foreach (Face face in mesh.Faces)
                {
                    if (face.IndexCount != 3)
                        continue;
                    indices.Add(checked(vertexBase + (uint)face.Indices[0]));
                    indices.Add(checked(vertexBase + (uint)face.Indices[1]));
                    indices.Add(checked(vertexBase + (uint)face.Indices[2]));
                }
                int indexCount = indices.Count - firstIndex;
                if (indexCount == 0)
                    continue;
                string name = string.IsNullOrWhiteSpace(node.Name)
                    ? string.IsNullOrWhiteSpace(mesh.Name) ? $"Mesh_{meshIndex}" : mesh.Name
                    : node.Name;
                string id = UniqueId($"{name}#{meshIndex}", parts);
                ModelPart part = new(id, name, firstIndex, indexCount) { NodeIndex = nodeIndex };
                parts.Add(part);
                if (mirrored)
                    mirroredParts.Add(part);
            }
            foreach (Node child in node.Children)
                ImportNode(child, nodeIndex, transform);
        }
    }

    private static EngineVector3 ToEngine(Assimp.Vector3D value) => new(value.X, value.Y, value.Z);

    private static EngineVector3 TransformPosition(AssimpMatrix4x4 matrix, Assimp.Vector3D value) => new(
        matrix.A1 * value.X + matrix.A2 * value.Y + matrix.A3 * value.Z + matrix.A4,
        matrix.B1 * value.X + matrix.B2 * value.Y + matrix.B3 * value.Z + matrix.B4,
        matrix.C1 * value.X + matrix.C2 * value.Y + matrix.C3 * value.Z + matrix.C4);

    private static EngineVector3 TransformDirection(AssimpMatrix4x4 matrix, Assimp.Vector3D value) => new(
        matrix.A1 * value.X + matrix.A2 * value.Y + matrix.A3 * value.Z,
        matrix.B1 * value.X + matrix.B2 * value.Y + matrix.B3 * value.Z,
        matrix.C1 * value.X + matrix.C2 * value.Y + matrix.C3 * value.Z);

    private static string UniqueId(string name, List<ModelPart> parts)
    {
        string id = name;
        int suffix = 1;
        while (parts.Any(part => string.Equals(part.Id, id, StringComparison.Ordinal)))
            id = $"{name}_{suffix++}";
        return id;
    }

    private static void GenerateMissingNormals(Vertex[] vertices, uint[] indices, CancellationToken cancellationToken)
    {
        bool needsNormals = vertices.Any(vertex => vertex.Normal.LengthSquared <= 1e-20f);
        if (!needsNormals)
            return;
        EngineVector3[] accumulated = new EngineVector3[vertices.Length];
        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 16383) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int a = checked((int)indices[i]);
            int b = checked((int)indices[i + 1]);
            int c = checked((int)indices[i + 2]);
            EngineVector3 normal = EngineVector3.Cross(vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position);
            accumulated[a] += normal;
            accumulated[b] += normal;
            accumulated[c] += normal;
        }
        for (int i = 0; i < vertices.Length; i++)
        {
            if (vertices[i].Normal.LengthSquared <= 1e-20f)
                vertices[i].Normal = accumulated[i].Normalized;
        }
    }
}
