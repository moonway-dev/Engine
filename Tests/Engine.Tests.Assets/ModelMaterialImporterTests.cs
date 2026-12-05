using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public class ModelMaterialImporterTests
{
    [Fact]
    public void LoadModel_ReadsGlbMaterialAndEmbeddedTexture()
    {
        using ProjectDirectory project = new();
        string path = project.Write("model.glb", GltfFixtures.TexturedGlb());

        ModelData model = ModelImporter.LoadModel(path);

        Assert.True(model.HasEmbeddedTextures);
        Assert.Equal(0, model.Parts[0].MaterialIndex);
        Assert.Equal(2, model.Materials.Length);
        ModelMaterial material = model.Materials[model.Parts[0].MaterialIndex];
        Assert.Equal("Painted", material.Name);
        Assert.Equal(0.25f, material.BaseColor.X, 3);
        Assert.Equal(0.5f, material.BaseColor.Y, 3);
        Assert.Equal(0.75f, material.BaseColor.Z, 3);
        Assert.Equal(0.1f, material.EmissionColor.X, 3);
        ModelMaterialTexture texture = Assert.Single(material.Textures);
        Assert.Equal(ModelTextureSemantic.Albedo, texture.Semantic);
        Assert.Equal("png", texture.Source.FormatHint);
        Assert.Equal(GltfFixtures.PngBytes(), texture.Source.Data);
    }

    [Fact]
    public void LoadModel_ResolvesEmbeddedTextureFromTextGltf()
    {
        using ProjectDirectory project = new();
        string path = project.Write("model.gltf", GltfFixtures.TexturedGltf());

        ModelData model = ModelImporter.LoadModel(path);

        Assert.True(model.HasEmbeddedTextures);
        ModelMaterial material = model.Materials[model.Parts[0].MaterialIndex];
        Assert.Equal(GltfFixtures.PngBytes(), Assert.Single(material.Textures).Source.Data);
    }

    [Fact]
    public void Import_ExtractsTexturesAndWritesMaterialAssets()
    {
        using ProjectDirectory project = new();
        string path = project.Write("model.glb", GltfFixtures.TexturedGlb());
        ModelData model = ModelImporter.LoadModel(path);
        AssetCatalog catalog = new(project.Path);
        MaterialAssetStore store = new(catalog);

        IReadOnlyList<AssetReference> materials = ModelMaterialImporter.Import(path, model, project.Path, store);

        Assert.Equal(model.Materials.Length, materials.Count);
        AssetReference reference = materials[model.Parts[0].MaterialIndex];
        Assert.False(reference.IsEmpty);
        Assert.True(materials.Where(value => value.IsEmpty).Any());
        ResolvedMaterial resolved = store.Resolve(reference);
        Assert.Equal(0.25f, resolved.Properties.AlbedoColor.X, 3);
        Assert.Equal(1f, resolved.Properties.EmissiveIntensity, 3);
        Assert.False(resolved.Properties.AlbedoTexture.IsEmpty);
        string texturePath = catalog.ResolvePath(resolved.Properties.AlbedoTexture);
        Assert.True(File.Exists(texturePath));
        Assert.EndsWith(".png", texturePath);
        Assert.Equal(GltfFixtures.PngBytes(), File.ReadAllBytes(texturePath));
        string materialPath = catalog.ResolvePath(reference);
        Assert.True(File.Exists(materialPath));
        Assert.True(File.Exists(materialPath + ".meta"));
        Assert.StartsWith(Path.Combine(project.Path, ModelMaterialImporter.ImportFolderName), materialPath);
        Assert.Equal("model_Painted_albedo.png", Path.GetFileName(texturePath));
    }

    [Fact]
    public void Import_IsIdempotentForRepeatedLoads()
    {
        using ProjectDirectory project = new();
        string path = project.Write("model.glb", GltfFixtures.TexturedGlb());
        ModelData model = ModelImporter.LoadModel(path);
        AssetCatalog catalog = new(project.Path);
        MaterialAssetStore store = new(catalog);

        AssetReference first = ModelMaterialImporter.Import(path, model, project.Path, store)[model.Parts[0].MaterialIndex];
        AssetReference second = ModelMaterialImporter.Import(path, model, project.Path, store)[model.Parts[0].MaterialIndex];

        Assert.Equal(first, second);
        string folder = Path.Combine(project.Path, ModelMaterialImporter.ImportFolderName, "model");
        Assert.Single(Directory.GetFiles(folder, "*.mat"));
        Assert.Single(Directory.GetFiles(folder, "*.png"));
    }

    [Fact]
    public void Import_ResolvesExternalTextureByProjectFileName()
    {
        using ProjectDirectory project = new();
        string path = project.Write("Models/model.glb", GltfFixtures.ExternalTextureGlb());
        project.Write("Textures/skin_albedo.png", GltfFixtures.PngBytes());
        ModelData model = ModelImporter.LoadModel(path);
        AssetCatalog catalog = new(project.Path);
        MaterialAssetStore store = new(catalog);

        Assert.False(model.HasEmbeddedTextures);
        Assert.True(model.HasExternalTextures);
        IReadOnlyList<AssetReference> materials = ModelMaterialImporter.Import(path, model, project.Path, store);

        AssetReference reference = materials[model.Parts[0].MaterialIndex];
        Assert.False(reference.IsEmpty);
        ResolvedMaterial resolved = store.Resolve(reference);
        Assert.False(resolved.Properties.AlbedoTexture.IsEmpty);
        string texturePath = catalog.ResolvePath(resolved.Properties.AlbedoTexture);
        Assert.Equal(Path.GetFullPath(Path.Combine(project.Path, "Textures", "skin_albedo.png")), texturePath);
        Assert.Equal(GltfFixtures.PngBytes(), File.ReadAllBytes(texturePath));
        Assert.False(Directory.Exists(Path.Combine(project.Path, ModelMaterialImporter.ImportFolderName, "model", "skin_albedo.png")));
    }

    [Fact]
    public void Import_CopiesTexturesThatLiveOutsideTheProject()
    {
        using ProjectDirectory project = new();
        string outside = Path.Combine(project.Path, "..", "outside-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(outside, GltfFixtures.PngBytes());
        try
        {
            string path = project.Write("model.glb", GltfFixtures.ExternalTextureGlb());
            ModelData model = ModelImporter.LoadModel(path);
            model = model with
            {
                Materials =
                [
                    model.Materials[0] with
                    {
                        Textures = [new ModelMaterialTexture(ModelTextureSemantic.Albedo, new ModelTextureSource { Path = outside })],
                    },
                ],
            };
            AssetCatalog catalog = new(project.Path);
            MaterialAssetStore store = new(catalog);

            IReadOnlyList<AssetReference> materials = ModelMaterialImporter.Import(path, model, project.Path, store);

            ResolvedMaterial resolved = store.Resolve(materials[0]);
            string texturePath = catalog.ResolvePath(resolved.Properties.AlbedoTexture);
            Assert.Equal(GltfFixtures.PngBytes(), File.ReadAllBytes(texturePath));
            Assert.StartsWith(Path.Combine(project.Path, ModelMaterialImporter.ImportFolderName), texturePath);
        }
        finally
        {
            if (File.Exists(outside))
                File.Delete(outside);
        }
    }

    [Fact]
    public void Import_IgnoresModelsWithoutTextures()
    {
        using ProjectDirectory project = new();
        string path = project.Write("plain.gltf", GltfFixtures.TextGltf());
        ModelData model = ModelImporter.LoadModel(path);
        AssetCatalog catalog = new(project.Path);
        MaterialAssetStore store = new(catalog);

        Assert.False(model.HasEmbeddedTextures);
        Assert.Empty(ModelMaterialImporter.Import(path, model, project.Path, store));
        Assert.False(Directory.Exists(Path.Combine(project.Path, ModelMaterialImporter.ImportFolderName)));
    }

    [Fact]
    public void InstantiateModel_AssignsImportedMaterialToParts()
    {
        using ProjectDirectory project = new();
        string path = project.Write("model.glb", GltfFixtures.TexturedGlb());
        ModelData model = ModelImporter.LoadModel(path);
        AssetCatalog catalog = new(project.Path);
        MaterialAssetStore store = new(catalog);
        IReadOnlyList<AssetReference> materials = ModelMaterialImporter.Import(path, model, project.Path, store);
        Scene.Scene scene = new("Import");
        scene.ComponentRegistry.Register(static () => new MeshRenderer());
        Scene.GameObject root = scene.CreateObject("Model");

        Engine.Editor.EditorOverlay.InstantiateModel(scene, root, "model.glb", model, materials);

        MeshRenderer renderer = Assert.Single(root.GetComponentsInChildren<MeshRenderer>());
        Assert.Equal(materials[model.Parts[0].MaterialIndex], Assert.Single(renderer.Parts).MaterialAsset);
    }

    private sealed class ProjectDirectory : IDisposable
    {
        public ProjectDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EngineMaterialImportTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, byte[] content)
        {
            string target = System.IO.Path.Combine(Path, name);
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
