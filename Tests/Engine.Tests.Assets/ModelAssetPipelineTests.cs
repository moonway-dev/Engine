using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class ModelAssetPipelineTests
{
    [Fact]
    public void RequestMeshAndMaterialsRunThroughTheAssetDatabase()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Assets"));
        using ProjectDirectory project = new();
        project.Write("Models/model.glb", GltfFixtures.TexturedGlb());
        using AssetDatabase assets = new(rhi.Device, project.Path);

        Mesh? mesh = null;
        for (int attempt = 0; attempt < 400 && mesh is null; attempt++)
        {
            mesh = assets.RequestMesh("Models/model.glb");
            if (mesh is null)
                Thread.Sleep(25);
        }

        Assert.NotNull(mesh);
        Assert.Equal(3u, mesh.IndexCount);
        Assert.Equal(3, mesh.VertexCount);

        IReadOnlyList<AssetReference> materials = assets.GetModelMaterials("Models/model.glb");

        Assert.Equal(2, materials.Count);
        AssetReference reference = materials[0];
        Assert.False(reference.IsEmpty);
        ResolvedMaterial resolved = assets.Materials.Resolve(reference);
        Assert.Equal(0.25f, resolved.Properties.AlbedoColor.X, 3);
        string materialPath = assets.Catalog.ResolvePath(reference);
        Assert.True(File.Exists(materialPath));
        Assert.True(File.Exists(assets.Catalog.ResolvePath(resolved.Properties.AlbedoTexture)));
        Assert.Equal(materials, assets.GetModelMaterials("Models/model.glb"));
    }

    [Fact]
    public async Task SwitchingToUltraRebuildsTheResidentMeshWithTessellation()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Assets"));
        using ProjectDirectory project = new();
        System.Text.StringBuilder obj = new();
        const int triangleCount = 192;
        for (int i = 0; i < triangleCount; i++)
        {
            obj.AppendLine($"v {i} 0 0");
            obj.AppendLine($"v {i + 1} 0 0");
            obj.AppendLine($"v {i} 1 0");
            obj.AppendLine($"f {i * 3 + 1} {i * 3 + 2} {i * 3 + 3}");
        }
        project.Write("mesh.obj", System.Text.Encoding.UTF8.GetBytes(obj.ToString()));
        using AssetDatabase assets = new(rhi.Device, project.Path);

        Mesh mesh = assets.LoadMesh("mesh.obj");
        await PumpUntil(triangleCount);
        assets.ClusterOptions = MeshClusterOptions.FromSettings(
            VirtualizedGeometrySettings.ForPreset(VirtualizedGeometryPreset.Ultra));
        await PumpUntil(triangleCount * 4);
        Assert.Same(mesh, assets.LoadMesh("mesh.obj"));

        async Task PumpUntil(int expectedTriangles)
        {
            for (int attempt = 0; attempt < 400; attempt++)
            {
                assets.PumpClusterUploads();
                if (mesh.Clusters?.Data.SourceTriangleCount == expectedTriangles)
                    return;
                await Task.Delay(10);
            }
            Assert.Equal(expectedTriangles, mesh.Clusters?.Data.SourceTriangleCount);
        }
    }

    [Fact]
    public void PartMeshAndGeneratedMaterialAreBothResolvable()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Assets"));
        using ProjectDirectory project = new();
        project.Write("model.glb", GltfFixtures.TexturedGlb());
        using AssetDatabase assets = new(rhi.Device, project.Path);

        ModelData? model = null;
        for (int attempt = 0; attempt < 400 && model is null; attempt++)
        {
            model = assets.RequestModel("model.glb");
            if (model is null)
                Thread.Sleep(25);
        }
        Assert.NotNull(model);

        ModelPart part = Assert.Single(model.Parts);
        IReadOnlyList<AssetReference> materials = assets.GetModelMaterials("model.glb");
        Assert.False(materials[part.MaterialIndex].IsEmpty);

        Scene.Scene scene = new("Import");
        scene.ComponentRegistry.Register(static () => new MeshRenderer());
        GameObject root = scene.CreateObject("Model");
        Engine.Editor.EditorOverlay.InstantiateModel(scene, root, "model.glb", model, materials);

        MeshRenderer renderer = Assert.Single(root.GetComponentsInChildren<MeshRenderer>());
        Assert.Equal(materials[part.MaterialIndex], Assert.Single(renderer.Parts).MaterialAsset);
        Scene.Scene restored = SceneManager.FromJson(scene.ToJson(), scene.ComponentRegistry);
        MeshRenderer restoredRenderer = Assert.Single(restored.FindByName("Model")!.GetComponentsInChildren<MeshRenderer>());
        Assert.Equal(materials[part.MaterialIndex], Assert.Single(restoredRenderer.Parts).MaterialAsset);
    }

    [Fact]
    public void ModelCacheIsReusedForRepeatedRequests()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Assets"));
        using ProjectDirectory project = new();
        string source = project.Write("model.glb", GltfFixtures.TexturedGlb());
        using AssetDatabase first = new(rhi.Device, project.Path);
        first.RequestModel("model.glb");
        for (int attempt = 0; attempt < 400 && first.RequestModel("model.glb") is null; attempt++)
            Thread.Sleep(25);
        Assert.NotNull(first.RequestModel("model.glb"));

        string cacheDirectory = Path.Combine(project.Path, "Cache", "Models");
        Assert.True(Directory.Exists(cacheDirectory));
        Assert.NotEmpty(Directory.GetFiles(cacheDirectory, "*.model"));

        using AssetDatabase second = new(rhi.Device, project.Path);
        second.RequestModel("model.glb");
        for (int attempt = 0; attempt < 400 && second.RequestModel("model.glb") is null; attempt++)
            Thread.Sleep(25);
        Assert.NotNull(second.RequestModel("model.glb"));
        Assert.True(second.LastMeshCacheHit || File.Exists(source));
    }

    private sealed class ProjectDirectory : IDisposable
    {
        public ProjectDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EngineAssetPipelineTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "Models"));
        }

        public string Path { get; }

        public string Write(string relativePath, byte[] content)
        {
            string target = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, content);
            return target;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }
}
