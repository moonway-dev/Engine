using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assimp;
using Engine.Assets;
using Engine.Editor;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public class AssimpModelLoaderTests
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "triangle.fbx");

    [Fact]
    public void LoadModel_ImportsTrianglePositionsNormalsUvsAndNodeTransform()
    {
        ModelData model = AssimpModelLoader.LoadModel(FixturePath);

        Assert.Equal(3, model.Vertices.Length);
        Assert.Equal(3, model.Indices.Length);
        Assert.All(model.Indices, index => Assert.InRange(index, 0u, (uint)model.Vertices.Length - 1));
        Assert.All(model.Vertices, vertex => Assert.Equal(1f, vertex.Normal.Length, 4));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(1f, 1f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0f, 1f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0f, 0f));
        Assert.All(model.Vertices, vertex => Assert.InRange(vertex.Position.X, 9.999f, 11.001f));
        Assert.Single(model.Parts);
        Assert.Equal("TriangleNode", model.Parts[0].Name);
        Assert.Equal(0, model.Parts[0].FirstIndex);
        Assert.Equal(3, model.Parts[0].IndexCount);
        var extracted = model.ExtractPart(model.Parts[0].Id);
        Assert.Equal(3, extracted.Vertices.Length);
        Assert.Equal(3, extracted.Indices.Length);
    }

    [Fact]
    public void LoadModel_CancelledImportStopsBeforeNativeImport()
    {
        Assert.Throws<OperationCanceledException>(() => AssimpModelLoader.LoadModel(FixturePath, new CancellationToken(true)));
    }

    [Fact]
    public void WarmFbxImportInstantiatesNestedNodesWithLocalGeometry()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "hierarchy.fbx");
        string directory = Path.Combine(Path.GetTempPath(), "EngineFbxCacheTests", Guid.NewGuid().ToString("N"));
        try
        {
            ModelData cold = ModelCache.Load(source, directory, out _);
            ModelData model = ModelCache.Load(source, directory, out bool cacheHit);
            Assert.True(cacheHit);
            Assert.Equal(cold.Nodes, model.Nodes);
            Assert.Equal(cold.Parts, model.Parts);

            Scene.Scene scene = new("Import");
            GameObject root = scene.CreateObject("Model");
            root.Transform.LocalPosition = new Vector3(100f, 0f, 0f);
            EditorOverlay.InstantiateModel(scene, root, "hierarchy.fbx", model);

            GameObject group = Assert.Single(root.Children);
            GameObject child = Assert.Single(group.Children);
            GameObject grandchild = Assert.Single(child.Children);
            Assert.Equal("Group", group.Name);
            Assert.Equal("Child", child.Name);
            Assert.Equal("Grandchild", grandchild.Name);
            Assert.Equal(new Vector3(10f, 0f, 0f), group.Transform.LocalPosition);
            Assert.Equal(new Vector3(2f, 3f, 1f), group.Transform.LocalScale);
            Assert.Equal(new Vector3(1f, 2f, 0f), child.Transform.LocalPosition);
            Assert.Equal(new Vector3(3f, 0f, 1f), grandchild.Transform.LocalPosition);
            Assert.InRange(Vector3.Distance(new Vector3(104f, 8f, 1f), grandchild.Transform.Position), 0f, 0.001f);
            Assert.Null(group.GetComponent<MeshRenderer>());
            Assert.Null(child.GetComponent<MeshRenderer>());

            MeshRenderer renderer = grandchild.GetComponent<MeshRenderer>()!;
            ModelPart part = Assert.Single(model.Parts);
            Assert.Equal(part.LocalId, Assert.Single(renderer.Parts).PartId);
            var (localVertices, localIndices) = model.ExtractPart(renderer.Parts[0].PartId);
            var (bakedVertices, bakedIndices) = model.ExtractPart(part.Id);
            Assert.Contains(localVertices, vertex => vertex.Position == Vector3.Zero);
            Assert.All(bakedVertices, vertex => Assert.InRange(vertex.Position.X, 0.999f, 4.001f));
            Assert.Equal(bakedIndices, localIndices);
            for (int i = 0; i < localVertices.Length; i++)
            {
                Vector3 world = Vector3.TransformPoint(localVertices[i].Position, grandchild.Transform.WorldMatrix);
                Vector3 expected = bakedVertices[i].Position + root.Transform.Position;
                Assert.InRange(Vector3.Distance(expected, world), 0f, 0.001f);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void MeshPayloadPartsShareTheLogicalOwnerAndKeepTheirTransformAfterRoundTrip()
    {
        ModelData model = AssimpModelLoader.LoadModel(FixturePath);
        ModelPart part = Assert.Single(model.Parts) with { NodeIndex = 2 };
        model = model with
        {
            Nodes =
            [
                new("Door", -1, new Vector3(2f, 0f, 0f), Engine.Mathematics.Quaternion.Identity, Vector3.One),
                new("mesh_Door_$AssimpFbx$_GeometricTranslation", 0, new Vector3(0f, 3f, 0f), Engine.Mathematics.Quaternion.Identity, Vector3.One),
                new("mesh_Door", 1, new Vector3(0f, 0f, 4f), Engine.Mathematics.Quaternion.Identity, Vector3.One),
            ],
            Parts = [part, part with { Id = "Door#1" }],
        };
        Scene.Scene scene = new("Import");
        scene.ComponentRegistry.Register(static () => new MeshRenderer());
        GameObject root = scene.CreateObject("Model");
        EditorOverlay.InstantiateModel(scene, root, "door.fbx", model);

        Scene.Scene restored = SceneManager.FromJson(scene.ToJson(), scene.ComponentRegistry);
        GameObject door = restored.FindByName("Door")!;
        GameObject geometry = restored.FindByName("mesh_Door")!;
        MeshRenderer renderer = Assert.Single(door.Components.OfType<MeshRenderer>());
        Assert.Equal(model.Parts.Select(part => part.LocalId), renderer.Parts.Select(part => part.PartId));
        Assert.All(renderer.Parts, part => Assert.Same(geometry, part.MeshTransform.Resolve(restored)));
        Assert.Equal(new Vector3(2f, 3f, 4f), geometry.Transform.Position);
        Assert.Empty(geometry.Components);
    }

    [Fact]
    public void ModelCache_ColdAndWarmLoadsUseFbxImporter()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineFbxCacheTests", Guid.NewGuid().ToString("N"));
        try
        {
            ModelData cold = ModelCache.Load(FixturePath, directory, out bool first);
            ModelData warm = ModelCache.Load(FixturePath, directory, out bool second);

            Assert.False(first);
            Assert.True(second);
            Assert.Equal(cold.Indices, warm.Indices);
            Assert.Equal(cold.Parts, warm.Parts);
            Assert.Equal(cold.Vertices.Select(vertex => vertex.Position), warm.Vertices.Select(vertex => vertex.Position));
            Assert.Equal(cold.Vertices.Select(vertex => vertex.UV), warm.Vertices.Select(vertex => vertex.UV));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LoadModel_ImportsGltfPreservingEngineUvOrigin()
    {
        using TempDirectory directory = new();
        string path = directory.Write("triangle.gltf", GltfFixtures.TextGltf());

        ModelData model = AssimpModelLoader.LoadModel(path);

        Assert.Equal(3, model.Vertices.Length);
        Assert.Equal(3, model.Indices.Length);
        Assert.Single(model.Parts);
        Assert.Equal("Triangle", model.Parts[0].Name);
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0f, 0f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(1f, 0f));
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0.25f, 0.75f));
        Assert.DoesNotContain(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0.25f, 0.25f));
        Assert.All(model.Vertices, vertex => Assert.Equal(1f, vertex.Normal.Length, 3));
        Assert.All(model.Vertices, vertex => Assert.InRange(vertex.Position.Y, -0.001f, 1.001f));
    }

    [Fact]
    public void LoadModel_ImportsGlbBinaryContainer()
    {
        using TempDirectory directory = new();
        string path = directory.Write("triangle.glb", GltfFixtures.BinaryGltf());

        ModelData model = AssimpModelLoader.LoadModel(path);

        Assert.Equal(3, model.Vertices.Length);
        Assert.Equal(3, model.Indices.Length);
        Assert.Single(model.Parts);
        Assert.Contains(model.Vertices, vertex => vertex.UV == new Engine.Mathematics.Vector2(0.25f, 0.75f));
        Assert.All(model.Vertices, vertex => Assert.Equal(1f, vertex.Normal.Length, 3));
    }

    [Fact]
    public void ModelImporter_DispatchesEveryAdvertisedExtension()
    {
        Assert.True(ModelImporter.IsSupportedExtension(".obj"));
        Assert.True(ModelImporter.IsSupportedExtension(".OBJ"));
        Assert.False(ModelImporter.IsSupportedExtension(".xyz"));

        using TempDirectory directory = new();
        Assert.Throws<NotSupportedException>(() => ModelImporter.LoadModel(directory.Write("model.xyz", "nope")));

        using AssimpContext context = new();
        List<string> unsupported = [];
        foreach (string extension in AssimpModelLoader.SupportedExtensions)
        {
            Assert.True(ModelImporter.IsSupportedExtension(extension), extension);
            if (!context.IsImportFormatSupported(extension.TrimStart('.')))
                unsupported.Add(extension);
        }
        Assert.Empty(unsupported);
    }

    [Fact]
    public void LoadModel_ImportsEveryAssimpExportFormatRoundTrip()
    {
        using TempDirectory directory = new();
        string objPath = directory.Write("triangle.obj", GltfFixtures.TriangleObj());
        using AssimpContext context = new();
        Assimp.Scene source = context.ImportFile(objPath);
        Assert.Equal(1, source.MeshCount);
        List<string> verified = [];
        List<string> failures = [];
        foreach (ExportFormatDescription format in context.GetSupportedExportFormats())
        {
            string formatId = format.FormatId.ToLowerInvariant();
            if (formatId is not ("collada" or "stl" or "stlb" or "ply" or "plyb" or "gltf2" or "glb2" or "fbx" or "fbxa" or "x3d" or "3mf" or "3ds"))
                continue;
            string extension = "." + (format.FileExtension ?? string.Empty).ToLowerInvariant();
            if (!AssimpModelLoader.SupportedExtensions.Contains(extension))
                continue;
            string target = Path.Combine(directory.Path, $"{formatId}{extension}");
            if (!context.ExportFile(source, target, format.FormatId) || !File.Exists(target))
                continue;
            ModelData model;
            try
            {
                model = ModelImporter.LoadModel(target);
            }
            catch (Exception exception) when (exception is AssimpException or InvalidDataException or NotSupportedException)
            {
                failures.Add($"{formatId}: {exception.GetType().Name} {exception.Message}");
                continue;
            }
            Assert.Equal(0, model.Indices.Length % 3);
            Assert.True(model.Indices.Length >= 3, formatId);
            Assert.True(model.Vertices.Length >= 3, formatId);
            Assert.NotEmpty(model.Parts);
            Assert.All(model.Indices, index => Assert.InRange(index, 0u, (uint)model.Vertices.Length - 1));
            Assert.All(model.Vertices, vertex => Assert.Equal(1f, vertex.Normal.Length, 3));
            verified.Add(formatId);
        }
        Assert.NotEmpty(verified);
        Assert.Empty(failures);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EngineModelTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, byte[] content)
        {
            string target = System.IO.Path.Combine(Path, name);
            File.WriteAllBytes(target, content);
            return target;
        }

        public string Write(string name, string content) => Write(name, Encoding.UTF8.GetBytes(content));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }
}

internal static class GltfFixtures
{
    private static readonly float[] Positions =
    [
        0f, 0f, 0f,
        1f, 0f, 0f,
        0f, 1f, 0f,
    ];

    private static readonly float[] Uvs =
    [
        0f, 0f,
        1f, 0f,
        0.25f, 0.75f,
    ];

    private static readonly ushort[] Indices = [0, 1, 2];

    public static byte[] TextGltf() => Encoding.UTF8.GetBytes(BuildJson("data:application/octet-stream;base64," + Convert.ToBase64String(Buffer())));

    public static byte[] BinaryGltf()
    {
        byte[] buffer = Buffer();
        byte[] json = Encoding.UTF8.GetBytes(BuildJson(null));
        return AssembleGlb(json, buffer);
    }

    public static byte[] TexturedGltf()
    {
        byte[] buffer = TexturedBuffer();
        return Encoding.UTF8.GetBytes(BuildTexturedJson("data:application/octet-stream;base64," + Convert.ToBase64String(buffer), buffer.Length));
    }

    public static byte[] TexturedGlb()
    {
        byte[] buffer = TexturedBuffer();
        byte[] json = Encoding.UTF8.GetBytes(BuildTexturedJson(null, buffer.Length));
        return AssembleGlb(json, buffer);
    }

    public static byte[] PngBytes() => Convert.FromBase64String(PngBase64);

    public static byte[] ExternalTextureGlb()
    {
        byte[] buffer = Buffer();
        byte[] json = Encoding.UTF8.GetBytes(BuildExternalTextureJson(buffer.Length));
        return AssembleGlb(json, buffer);
    }

    private static string BuildExternalTextureJson(int bufferLength)
    {
        JsonNode document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EngineTests" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray { new JsonObject { ["name"] = "Scene", ["nodes"] = new JsonArray { 0 } } },
            ["nodes"] = new JsonArray { new JsonObject { ["name"] = "Triangle", ["mesh"] = 0 } },
            ["meshes"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "TriangleMesh",
                    ["primitives"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["attributes"] = new JsonObject { ["POSITION"] = 0, ["TEXCOORD_0"] = 1 },
                            ["indices"] = 2,
                            ["material"] = 0,
                        },
                    },
                },
            },
            ["materials"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Painted",
                    ["emissiveFactor"] = new JsonArray { 0.1f, 0.2f, 0.3f },
                    ["pbrMetallicRoughness"] = new JsonObject
                    {
                        ["baseColorFactor"] = new JsonArray { 0.25f, 0.5f, 0.75f, 1f },
                        ["baseColorTexture"] = new JsonObject { ["index"] = 0 },
                    },
                },
            },
            ["images"] = new JsonArray { new JsonObject { ["uri"] = "skin_albedo.png" } },
            ["textures"] = new JsonArray { new JsonObject { ["source"] = 0 } },
            ["buffers"] = new JsonArray { new JsonObject { ["byteLength"] = bufferLength } },
            ["bufferViews"] = new JsonArray
            {
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = 36, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 36, ["byteLength"] = 24, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 60, ["byteLength"] = 6, ["target"] = 34963 },
            },
            ["accessors"] = new JsonArray
            {
                new JsonObject
                {
                    ["bufferView"] = 0,
                    ["componentType"] = 5126,
                    ["count"] = 3,
                    ["type"] = "VEC3",
                    ["min"] = new JsonArray { 0f, 0f, 0f },
                    ["max"] = new JsonArray { 1f, 1f, 0f },
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC2" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR" },
            },
        };
        return document.ToJsonString();
    }


    public static byte[] RiggedGlb()
    {
        (byte[] buffer, int inverseBind, int times, int translations) = RiggedData();
        byte[] json = Encoding.UTF8.GetBytes(BuildRiggedJson(buffer.Length, inverseBind, times, translations));
        return AssembleGlb(json, buffer);
    }

    public static byte[] RiggedTubeGlb(int segments = 16, int rings = 8)
    {
        int columns = segments * (rings + 1);
        List<byte> buffer = [];
        for (int x = 0; x < segments; x++)
        for (int y = 0; y <= rings; y++)
        {
            float angle = x * MathF.Tau / segments;
            float height = 2f * y / rings;
            foreach (float value in new[] { MathF.Cos(angle), height, MathF.Sin(angle) })
                buffer.AddRange(BitConverter.GetBytes(value));
        }
        for (int x = 0; x < segments; x++)
        for (int y = 0; y <= rings; y++)
        {
            buffer.AddRange(BitConverter.GetBytes((ushort)1));
            buffer.AddRange(BitConverter.GetBytes((ushort)2));
            buffer.AddRange(BitConverter.GetBytes((ushort)0));
            buffer.AddRange(BitConverter.GetBytes((ushort)0));
        }
        for (int x = 0; x < segments; x++)
        for (int y = 0; y <= rings; y++)
        {
            float lower = Math.Clamp(1f - 2f * y / rings, 0f, 1f);
            buffer.AddRange(BitConverter.GetBytes(lower));
            buffer.AddRange(BitConverter.GetBytes(1f - lower));
            buffer.AddRange(BitConverter.GetBytes(0f));
            buffer.AddRange(BitConverter.GetBytes(0f));
        }
        int indexCount = segments * rings * 6;
        for (int x = 0; x < segments; x++)
        for (int y = 0; y < rings; y++)
        {
            ushort a = (ushort)(x * (rings + 1) + y);
            ushort b = (ushort)(((x + 1) % segments) * (rings + 1) + y);
            ushort c = (ushort)(((x + 1) % segments) * (rings + 1) + y + 1);
            ushort d = (ushort)(x * (rings + 1) + y + 1);
            foreach (ushort value in new[] { a, b, c, a, c, d })
                buffer.AddRange(BitConverter.GetBytes(value));
        }
        Align(buffer, 4);
        int inverseBind = buffer.Count;
        float[] matrices =
        [
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f,
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, -1f, 0f, 1f,
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, -2f, 0f, 1f,
        ];
        foreach (float value in matrices)
            buffer.AddRange(BitConverter.GetBytes(value));
        byte[] json = Encoding.UTF8.GetBytes(BuildRiggedTubeJson(buffer.Count, inverseBind, columns, indexCount));
        return AssembleGlb(json, [.. buffer]);
    }

    private static string BuildRiggedTubeJson(int bufferLength, int inverseBindOffset, int vertexCount, int indexCount)
    {
        int positionBytes = vertexCount * 12;
        int jointBytes = vertexCount * 8;
        int weightBytes = vertexCount * 16;
        int indexBytes = indexCount * 2;
        JsonNode document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EngineTests" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray { new JsonObject { ["name"] = "Scene", ["nodes"] = new JsonArray { 0, 3 } } },
            ["nodes"] = new JsonArray
            {
                new JsonObject { ["name"] = "Root", ["children"] = new JsonArray { 1 } },
                new JsonObject { ["name"] = "Bone1", ["translation"] = new JsonArray { 0f, 1f, 0f }, ["children"] = new JsonArray { 2 } },
                new JsonObject { ["name"] = "Bone2", ["translation"] = new JsonArray { 0f, 1f, 0f } },
                new JsonObject { ["name"] = "Body", ["mesh"] = 0, ["skin"] = 0 },
            },
            ["skins"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Armature",
                    ["joints"] = new JsonArray { 0, 1, 2 },
                    ["skeleton"] = 0,
                    ["inverseBindMatrices"] = 4,
                },
            },
            ["meshes"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "TubeMesh",
                    ["primitives"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["attributes"] = new JsonObject { ["POSITION"] = 0, ["JOINTS_0"] = 1, ["WEIGHTS_0"] = 2 },
                            ["indices"] = 3,
                        },
                    },
                },
            },
            ["buffers"] = new JsonArray { new JsonObject { ["byteLength"] = bufferLength } },
            ["bufferViews"] = new JsonArray
            {
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = positionBytes, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = positionBytes, ["byteLength"] = jointBytes, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = positionBytes + jointBytes, ["byteLength"] = weightBytes, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = positionBytes + jointBytes + weightBytes, ["byteLength"] = indexBytes, ["target"] = 34963 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = inverseBindOffset, ["byteLength"] = 192 },
            },
            ["accessors"] = new JsonArray
            {
                new JsonObject
                {
                    ["bufferView"] = 0,
                    ["componentType"] = 5126,
                    ["count"] = vertexCount,
                    ["type"] = "VEC3",
                    ["min"] = new JsonArray { -1f, 0f, -1f },
                    ["max"] = new JsonArray { 1f, 2f, 1f },
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5123, ["count"] = vertexCount, ["type"] = "VEC4" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5126, ["count"] = vertexCount, ["type"] = "VEC4" },
                new JsonObject { ["bufferView"] = 3, ["componentType"] = 5123, ["count"] = indexCount, ["type"] = "SCALAR" },
                new JsonObject { ["bufferView"] = 4, ["componentType"] = 5126, ["count"] = 3, ["type"] = "MAT4" },
            },
        };
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static (byte[] Buffer, int InverseBind, int Times, int Translations) RiggedData()
    {
        List<byte> buffer = [];
        foreach (float value in Positions)
            buffer.AddRange(BitConverter.GetBytes(value));
        ushort[] joints =
        [
            1, 0, 0, 0,
            2, 0, 0, 0,
            1, 2, 0, 0,
        ];
        foreach (ushort value in joints)
            buffer.AddRange(BitConverter.GetBytes(value));
        float[] weights =
        [
            1f, 0f, 0f, 0f,
            1f, 0f, 0f, 0f,
            0.5f, 0.5f, 0f, 0f,
        ];
        foreach (float value in weights)
            buffer.AddRange(BitConverter.GetBytes(value));
        foreach (ushort value in Indices)
            buffer.AddRange(BitConverter.GetBytes(value));
        Align(buffer, 4);
        int inverseBind = buffer.Count;
        float[] matrices =
        [
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f,
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, -1f, 0f, 1f,
            1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, -2f, 0f, 1f,
        ];
        foreach (float value in matrices)
            buffer.AddRange(BitConverter.GetBytes(value));
        int times = buffer.Count;
        foreach (float value in new[] { 0f, 1f })
            buffer.AddRange(BitConverter.GetBytes(value));
        int translations = buffer.Count;
        foreach (float value in new[] { 0f, 1f, 0f, 0f, 3f, 0f })
            buffer.AddRange(BitConverter.GetBytes(value));
        Align(buffer, 4);
        return ([.. buffer], inverseBind, times, translations);
    }

    private static void Align(List<byte> buffer, int alignment)
    {
        while (buffer.Count % alignment != 0)
            buffer.Add(0);
    }

    private static string BuildRiggedJson(int bufferLength, int inverseBindOffset, int timesOffset, int translationsOffset)
    {
        JsonObject buffer = new() { ["byteLength"] = bufferLength };
        JsonNode document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EngineTests" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray { new JsonObject { ["name"] = "Scene", ["nodes"] = new JsonArray { 0, 3 } } },
            ["nodes"] = new JsonArray
            {
                new JsonObject { ["name"] = "Root", ["children"] = new JsonArray { 1 } },
                new JsonObject { ["name"] = "Bone1", ["translation"] = new JsonArray { 0f, 1f, 0f }, ["children"] = new JsonArray { 2 } },
                new JsonObject { ["name"] = "Bone2", ["translation"] = new JsonArray { 0f, 1f, 0f } },
                new JsonObject { ["name"] = "Body", ["mesh"] = 0, ["skin"] = 0 },
            },
            ["skins"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Armature",
                    ["joints"] = new JsonArray { 0, 1, 2 },
                    ["skeleton"] = 0,
                    ["inverseBindMatrices"] = 4,
                },
            },
            ["meshes"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "BodyMesh",
                    ["primitives"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["attributes"] = new JsonObject { ["POSITION"] = 0, ["JOINTS_0"] = 1, ["WEIGHTS_0"] = 2 },
                            ["indices"] = 3,
                        },
                    },
                },
            },
            ["animations"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Move",
                    ["samplers"] = new JsonArray
                    {
                        new JsonObject { ["input"] = 5, ["output"] = 6, ["interpolation"] = "LINEAR" },
                    },
                    ["channels"] = new JsonArray
                    {
                        new JsonObject { ["sampler"] = 0, ["target"] = new JsonObject { ["node"] = 1, ["path"] = "translation" } },
                    },
                },
            },
            ["buffers"] = new JsonArray { buffer },
            ["bufferViews"] = new JsonArray
            {
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = 36, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 36, ["byteLength"] = 24, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 60, ["byteLength"] = 48, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 108, ["byteLength"] = 6, ["target"] = 34963 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = inverseBindOffset, ["byteLength"] = 192 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = timesOffset, ["byteLength"] = 8 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = translationsOffset, ["byteLength"] = 24 },
            },
            ["accessors"] = new JsonArray
            {
                new JsonObject
                {
                    ["bufferView"] = 0,
                    ["componentType"] = 5126,
                    ["count"] = 3,
                    ["type"] = "VEC3",
                    ["min"] = new JsonArray { 0f, 0f, 0f },
                    ["max"] = new JsonArray { 1f, 1f, 0f },
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5123, ["count"] = 3, ["type"] = "VEC4" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC4" },
                new JsonObject { ["bufferView"] = 3, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR" },
                new JsonObject { ["bufferView"] = 4, ["componentType"] = 5126, ["count"] = 3, ["type"] = "MAT4" },
                new JsonObject
                {
                    ["bufferView"] = 5,
                    ["componentType"] = 5126,
                    ["count"] = 2,
                    ["type"] = "SCALAR",
                    ["min"] = new JsonArray { 0f },
                    ["max"] = new JsonArray { 1f },
                },
                new JsonObject { ["bufferView"] = 6, ["componentType"] = 5126, ["count"] = 2, ["type"] = "VEC3" },
            },
        };
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static byte[] AssembleGlb(byte[] json, byte[] buffer)
    {
        byte[] jsonPadded = Pad(json, 0x20);
        byte[] binPadded = Pad(buffer, 0x00);
        int total = 12 + 8 + jsonPadded.Length + 8 + binPadded.Length;
        byte[] result = new byte[total];
        Span<byte> span = result;
        BinaryPrimitives.WriteUInt32LittleEndian(span, 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)total);
        span = span[12..];
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)jsonPadded.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 0x4E4F534A);
        jsonPadded.CopyTo(span[8..]);
        span = span[(8 + jsonPadded.Length)..];
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)binPadded.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 0x004E4942);
        binPadded.CopyTo(span[8..]);
        return result;
    }

    public static string TriangleObj() =>
        "# triangle\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0.25 0.75\nvn 0 0 1\nf 1/1/1 2/2/1 3/3/1\n";

    private const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==";

    private static byte[] TexturedBuffer()
    {
        byte[] geometry = Buffer();
        byte[] png = PngBytes();
        byte[] buffer = new byte[68 + png.Length];
        geometry.CopyTo(buffer, 0);
        png.CopyTo(buffer, 68);
        return buffer;
    }

    private static string BuildTexturedJson(string? uri, int bufferLength)
    {
        JsonObject buffer = new() { ["byteLength"] = bufferLength };
        if (uri is not null)
            buffer["uri"] = uri;
        int pngOffset = 68;
        JsonNode document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EngineTests" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray { new JsonObject { ["name"] = "Scene", ["nodes"] = new JsonArray { 0 } } },
            ["nodes"] = new JsonArray { new JsonObject { ["name"] = "Triangle", ["mesh"] = 0 } },
            ["meshes"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "TriangleMesh",
                    ["primitives"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["attributes"] = new JsonObject { ["POSITION"] = 0, ["TEXCOORD_0"] = 1 },
                            ["indices"] = 2,
                            ["material"] = 0,
                        },
                    },
                },
            },
            ["materials"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Painted",
                    ["emissiveFactor"] = new JsonArray { 0.1f, 0.2f, 0.3f },
                    ["pbrMetallicRoughness"] = new JsonObject
                    {
                        ["baseColorFactor"] = new JsonArray { 0.25f, 0.5f, 0.75f, 1f },
                        ["baseColorTexture"] = new JsonObject { ["index"] = 0 },
                    },
                },
            },
            ["images"] = new JsonArray { new JsonObject { ["bufferView"] = 3, ["mimeType"] = "image/png" } },
            ["textures"] = new JsonArray { new JsonObject { ["source"] = 0 } },
            ["buffers"] = new JsonArray { buffer },
            ["bufferViews"] = new JsonArray
            {
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = 36, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 36, ["byteLength"] = 24, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 60, ["byteLength"] = 6, ["target"] = 34963 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = pngOffset, ["byteLength"] = PngBytes().Length },
            },
            ["accessors"] = new JsonArray
            {
                new JsonObject
                {
                    ["bufferView"] = 0,
                    ["componentType"] = 5126,
                    ["count"] = 3,
                    ["type"] = "VEC3",
                    ["min"] = new JsonArray { 0f, 0f, 0f },
                    ["max"] = new JsonArray { 1f, 1f, 0f },
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC2" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR" },
            },
        };
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static byte[] Buffer()
    {
        int vertexBytes = Positions.Length * sizeof(float);
        int uvBytes = Uvs.Length * sizeof(float);
        int indexBytes = Indices.Length * sizeof(ushort);
        byte[] buffer = new byte[vertexBytes + uvBytes + indexBytes];
        Span<byte> span = buffer;
        for (int i = 0; i < Positions.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(span[(i * 4)..], Positions[i]);
        for (int i = 0; i < Uvs.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(span[(vertexBytes + (i * 4))..], Uvs[i]);
        for (int i = 0; i < Indices.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(span[(vertexBytes + uvBytes + (i * 2))..], Indices[i]);
        return buffer;
    }

    private static byte[] Pad(byte[] data, byte filler)
    {
        int remainder = data.Length % 4;
        if (remainder == 0)
            return data;
        byte[] padded = new byte[data.Length + (4 - remainder)];
        data.CopyTo(padded, 0);
        for (int i = data.Length; i < padded.Length; i++)
            padded[i] = filler;
        return padded;
    }

    private static string BuildJson(string? uri)
    {
        int vertexBytes = Positions.Length * sizeof(float);
        int uvBytes = Uvs.Length * sizeof(float);
        JsonObject buffer = new() { ["byteLength"] = Buffer().Length };
        if (uri is not null)
            buffer["uri"] = uri;
        JsonNode document = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EngineTests" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray { new JsonObject { ["name"] = "Scene", ["nodes"] = new JsonArray { 0 } } },
            ["nodes"] = new JsonArray { new JsonObject { ["name"] = "Triangle", ["mesh"] = 0 } },
            ["meshes"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "TriangleMesh",
                    ["primitives"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["attributes"] = new JsonObject { ["POSITION"] = 0, ["TEXCOORD_0"] = 1 },
                            ["indices"] = 2,
                            ["material"] = 0,
                        },
                    },
                },
            },
            ["materials"] = new JsonArray { new JsonObject { ["name"] = "TriangleMaterial" } },
            ["buffers"] = new JsonArray { buffer },
            ["bufferViews"] = new JsonArray
            {
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = vertexBytes, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = vertexBytes, ["byteLength"] = uvBytes, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = vertexBytes + uvBytes, ["byteLength"] = Indices.Length * sizeof(ushort), ["target"] = 34963 },
            },
            ["accessors"] = new JsonArray
            {
                new JsonObject
                {
                    ["bufferView"] = 0,
                    ["componentType"] = 5126,
                    ["count"] = 3,
                    ["type"] = "VEC3",
                    ["min"] = new JsonArray { 0f, 0f, 0f },
                    ["max"] = new JsonArray { 1f, 1f, 0f },
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC2" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR" },
            },
        };
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }
}
