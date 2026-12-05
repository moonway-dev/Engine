using System.Runtime.InteropServices;
using Engine.Animation;
using System.Security.Cryptography;
using System.Text;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public static class ModelCache
{
    private const int Version = 9;
    private const int Magic = 0x454D444C;

    public static ModelData Load(string source, string directory, out bool cacheHit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (PrimitiveMeshAssets.IsEngineKey(source))
        {
            cacheHit = false;
            return ModelImporter.LoadModel(source, cancellationToken);
        }
        (long Length, long LastWriteTicks)? info = Core.VirtualFileSystem.TryGetStamp(source);
        if (info is null)
            throw new FileNotFoundException("Model source not found.", source);
        long length = info.Value.Length;
        long stamp = info.Value.LastWriteTicks;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(source))));
        string path = Path.Combine(directory, key + ".model");
        byte[]? sourceHash = null;
        try
        {
            using FileStream stream = File.OpenRead(path);
            using BinaryReader reader = new(stream, Encoding.UTF8, true);
            if (reader.ReadInt32() == Magic && reader.ReadInt32() == Version
                && reader.ReadInt32() == Marshal.SizeOf<Vertex>())
            {
                long cachedLength = reader.ReadInt64();
                long cachedStamp = reader.ReadInt64();
                byte[] cachedHash = reader.ReadBytes(32);
                if (cachedHash.Length != 32)
                    throw new EndOfStreamException();
                if (cachedLength != length || cachedStamp != stamp)
                {
                    sourceHash = HashSource(source, cancellationToken);
                    if (!sourceHash.AsSpan().SequenceEqual(cachedHash))
                        throw new InvalidDataException("Model source changed.");
                }
                int vertexCount = reader.ReadInt32();
                int indexCount = reader.ReadInt32();
                int partCount = reader.ReadInt32();
                int nodeCount = reader.ReadInt32();
                int materialCount = reader.ReadInt32();
                long vertexBytes = (long)vertexCount * Marshal.SizeOf<Vertex>();
                long bytes = vertexBytes * (nodeCount == 0 ? 1 : 2) + (long)indexCount * sizeof(uint);
                if (vertexCount < 0 || indexCount < 0 || indexCount % 3 != 0 || partCount is < 0 or > 65536
                    || nodeCount is < 0 or > 65536 || materialCount is < 0 or > 4096 || bytes > stream.Length - stream.Position)
                    throw new InvalidDataException("Invalid model cache dimensions.");
                ModelNode[] nodes = new ModelNode[nodeCount];
                for (int i = 0; i < nodes.Length; i++)
                {
                    string name = ReadName(reader);
                    int parent = reader.ReadInt32();
                    if (parent < -1 || parent >= i)
                        throw new InvalidDataException("Invalid model cache parent.");
                    Vector3 position = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    Quaternion rotation = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    Vector3 scale = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    nodes[i] = new ModelNode(name, parent, position, rotation, scale);
                }
                ModelPart[] parts = new ModelPart[partCount];
                for (int i = 0; i < parts.Length; i++)
                {
                    string id = ReadName(reader);
                    string name = ReadName(reader);
                    int first = reader.ReadInt32();
                    int count = reader.ReadInt32();
                    int node = reader.ReadInt32();
                    int material = reader.ReadInt32();
                    if (first < 0 || count < 0 || first % 3 != 0 || count % 3 != 0 || (long)first + count > indexCount
                        || (nodeCount == 0 ? node != -1 : node < 0 || node >= nodeCount)
                        || material < -1 || material >= materialCount)
                        throw new InvalidDataException("Invalid model cache part.");
                    parts[i] = new ModelPart(id, name, first, count) { NodeIndex = node, MaterialIndex = material };
                }
                if (bytes > stream.Length - stream.Position)
                    throw new InvalidDataException("Invalid model cache length.");
                cancellationToken.ThrowIfCancellationRequested();
                Vertex[] vertices = new Vertex[vertexCount];
                Vertex[]? localVertices = nodeCount == 0 ? null : new Vertex[vertexCount];
                uint[] indices = new uint[indexCount];
                ReadBlocks(stream, MemoryMarshal.AsBytes(vertices.AsSpan()), cancellationToken);
                if (localVertices is not null)
                    ReadBlocks(stream, MemoryMarshal.AsBytes(localVertices.AsSpan()), cancellationToken);
                ReadBlocks(stream, MemoryMarshal.AsBytes(indices.AsSpan()), cancellationToken);
                for (int i = 0; i < indices.Length; i++)
                {
                    if ((i & 65535) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (indices[i] >= vertexCount)
                        throw new InvalidDataException("Invalid model cache index.");
                }
                ModelMaterial[] materials = ReadMaterials(reader, materialCount);
                (Skeleton? skeleton, SkinWeights? skin, AnimationClip[] clips) = ModelCacheAnimation.Read(reader);
                if (stream.Length != stream.Position)
                    throw new InvalidDataException("Invalid model cache length.");
                cacheHit = true;
                return new ModelData(vertices, indices, parts)
                {
                    Nodes = nodes,
                    LocalVertices = localVertices,
                    Materials = materials,
                    Skeleton = skeleton,
                    Skin = skin,
                    Clips = clips,
                };
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
        }
        sourceHash ??= HashSource(source, cancellationToken);
        ModelData model = ModelImporter.LoadModel(source, cancellationToken);
        info = Core.VirtualFileSystem.TryGetStamp(source);
        if (info is not null && info.Value.Length == length && info.Value.LastWriteTicks == stamp)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (BinaryWriter writer = new(stream, Encoding.UTF8, true))
                {
                    writer.Write(Magic);
                    writer.Write(Version);
                    writer.Write(Marshal.SizeOf<Vertex>());
                    writer.Write(length);
                    writer.Write(stamp);
                    writer.Write(sourceHash);
                    writer.Write(model.Vertices.Length);
                    writer.Write(model.Indices.Length);
                    writer.Write(model.Parts.Length);
                    writer.Write(model.Nodes.Length);
                    writer.Write(model.Materials.Length);
                    foreach (ModelNode node in model.Nodes)
                    {
                        WriteName(writer, node.Name);
                        writer.Write(node.ParentIndex);
                        writer.Write(node.Position.X);
                        writer.Write(node.Position.Y);
                        writer.Write(node.Position.Z);
                        writer.Write(node.Rotation.X);
                        writer.Write(node.Rotation.Y);
                        writer.Write(node.Rotation.Z);
                        writer.Write(node.Rotation.W);
                        writer.Write(node.Scale.X);
                        writer.Write(node.Scale.Y);
                        writer.Write(node.Scale.Z);
                    }
                    foreach (ModelPart part in model.Parts)
                    {
                        WriteName(writer, part.Id);
                        WriteName(writer, part.Name);
                        writer.Write(part.FirstIndex);
                        writer.Write(part.IndexCount);
                        writer.Write(part.NodeIndex);
                        writer.Write(part.MaterialIndex);
                    }
                    WriteBlocks(stream, MemoryMarshal.AsBytes(model.Vertices.AsSpan()), cancellationToken);
                    if (model.LocalVertices is { } localVertices)
                        WriteBlocks(stream, MemoryMarshal.AsBytes(localVertices.AsSpan()), cancellationToken);
                    WriteBlocks(stream, MemoryMarshal.AsBytes(model.Indices.AsSpan()), cancellationToken);
                    WriteMaterials(writer, model.Materials);
                    ModelCacheAnimation.Write(writer, model);
                    stream.Flush(true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        cacheHit = false;
        return model;
    }

    private static ModelMaterial[] ReadMaterials(BinaryReader reader, int count)
    {
        ModelMaterial[] materials = new ModelMaterial[count];
        for (int i = 0; i < materials.Length; i++)
        {
            string name = ReadName(reader);
            Vector3 baseColor = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            float metallic = reader.ReadSingle();
            float roughness = reader.ReadSingle();
            float opacity = reader.ReadSingle();
            Vector3 emission = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            int textureCount = reader.ReadInt32();
            if (textureCount is < 0 or > 32)
                throw new InvalidDataException("Invalid model cache material.");
            ModelMaterialTexture[] textures = new ModelMaterialTexture[textureCount];
            for (int t = 0; t < textures.Length; t++)
            {
                int semantic = reader.ReadInt32();
                if (!Enum.IsDefined(typeof(ModelTextureSemantic), semantic))
                    throw new InvalidDataException("Invalid model cache texture semantic.");
                byte kind = reader.ReadByte();
                if (kind == 0)
                {
                    textures[t] = new ModelMaterialTexture((ModelTextureSemantic)semantic, new ModelTextureSource { Path = ReadName(reader) });
                    continue;
                }
                if (kind != 1)
                    throw new InvalidDataException("Invalid model cache texture kind.");
                string hint = ReadName(reader);
                int length = reader.ReadInt32();
                if (length <= 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("Invalid model cache texture payload.");
                byte[] data = reader.ReadBytes(length);
                if (data.Length != length)
                    throw new EndOfStreamException();
                textures[t] = new ModelMaterialTexture((ModelTextureSemantic)semantic, new ModelTextureSource { Data = data, FormatHint = hint });
            }
            materials[i] = new ModelMaterial(name, baseColor, metallic, roughness, opacity, emission, textures);
        }
        return materials;
    }

    private static void WriteMaterials(BinaryWriter writer, ModelMaterial[] materials)
    {
        foreach (ModelMaterial material in materials)
        {
            WriteName(writer, material.Name);
            writer.Write(material.BaseColor.X);
            writer.Write(material.BaseColor.Y);
            writer.Write(material.BaseColor.Z);
            writer.Write(material.Metallic);
            writer.Write(material.Roughness);
            writer.Write(material.Opacity);
            writer.Write(material.EmissionColor.X);
            writer.Write(material.EmissionColor.Y);
            writer.Write(material.EmissionColor.Z);
            writer.Write(material.Textures.Length);
            foreach (ModelMaterialTexture texture in material.Textures)
            {
                writer.Write((int)texture.Semantic);
                if (texture.Source.Data is { Length: > 0 } data)
                {
                    writer.Write((byte)1);
                    WriteName(writer, texture.Source.FormatHint);
                    writer.Write(data.Length);
                    writer.Write(data);
                }
                else
                {
                    writer.Write((byte)0);
                    WriteName(writer, texture.Source.Path ?? string.Empty);
                }
            }
        }
    }

    private static byte[] HashSource(string path, CancellationToken token)
    {
        using Stream stream = Core.VirtualFileSystem.OpenRead(path);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        int count;
        while ((count = stream.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        return hash.GetHashAndReset();
    }

    private static string ReadName(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length < 0 || length > 65536 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid model cache name.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteName(BinaryWriter writer, string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void ReadBlocks(Stream stream, Span<byte> bytes, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(bytes.Length, 1024 * 1024);
            stream.ReadExactly(bytes[..count]);
            bytes = bytes[count..];
        }
    }

    private static void WriteBlocks(Stream stream, ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(bytes.Length, 1024 * 1024);
            stream.Write(bytes[..count]);
            bytes = bytes[count..];
        }
    }
}
