using System.Collections;
using System.Reflection;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class LiveMaterialUpdateTests
{
    [Fact]
    public void PreviewChangesRefreshExistingSceneMaterialsWithoutSceneMutation()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-live-material", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            MaterialAssetStore store = new(root);
            AssetReference asset = store.Create("test.mat", new MaterialAsset());
            DirectoryInfo? repository = new(AppContext.BaseDirectory);
            while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Engine.sln")))
                repository = repository.Parent;
            Assert.NotNull(repository);
            RendererModule renderer = new(new RhiModule(new NullRHIFactory()), Path.Combine(repository.FullName, "Samples", "Editor", "Shaders"))
            {
                MaterialResolver = reference => store.Resolve(reference),
                MaterialRevisionResolver = () => store.Generation
            };
            Engine.Scene.Scene scene = new("Preview");
            MeshRenderer component = scene.CreateObject("Object").AddComponent<MeshRenderer>();
            component.ResourceKey = "mesh";
            component.MaterialAsset = asset;
            renderer.AttachScene(scene);
            ResolvedMaterial initial = store.Resolve(asset);
            Material material = new() { Roughness = initial.Properties.Roughness };
            RenderItem item = new() { Mesh = null!, Material = material };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var items = (IDictionary)typeof(RendererModule).GetField("_sceneItems", flags)!.GetValue(renderer)!;
            var materials = (IDictionary)typeof(RendererModule).GetField("_sceneMaterials", flags)!.GetValue(renderer)!;
            var states = (IDictionary)typeof(RendererModule).GetField("_sceneMaterialStates", flags)!.GetValue(renderer)!;
            items[component] = new List<RenderItem?> { item };
            materials[component] = new List<Material?> { material };
            Type revisionsType = typeof(RendererModule).GetNestedType("TextureRevisions", BindingFlags.NonPublic)!;
            Type stateType = typeof(RendererModule).GetNestedType("SceneMaterialState", BindingFlags.NonPublic)!;
            object revisions = Activator.CreateInstance(revisionsType, [0L, 0L, 0L, 0L, 0L, 0L, 0L])!;
            states[(component, 0)] = Activator.CreateInstance(stateType, [initial.Properties, initial.Revision, revisions]);
            MethodInfo sync = typeof(RendererModule).GetMethod("SyncScene", flags)!;
            sync.Invoke(renderer, null);
            long sceneVersion = scene.ChangeVersion;
            MaterialAsset preview = store.Load(asset);
            preview.SetOverride("Roughness", 0.13f);
            store.SetPreview(asset, preview);
            sync.Invoke(renderer, null);
            Assert.Equal(sceneVersion, scene.ChangeVersion);
            Assert.Equal(0.13f, material.Roughness);
            store.SetPreview(asset, null);
            sync.Invoke(renderer, null);
            Assert.Equal(initial.Properties.Roughness, material.Roughness);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
    [Fact]
    public void PendingMeshesAreRetriedWithoutAnotherSceneChange()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Engine.sln")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), Path.Combine(repository.FullName, "Samples", "Editor", "Shaders"));
        Engine.Scene.Scene scene = new("Pending mesh");
        scene.CreateObject().AddComponent<MeshRenderer>().ResourceKey = "mesh";
        int requests = 0;
        bool failed = false;
        renderer.MeshRequestResolver = _ => { requests++; return null; };
        renderer.MeshImportFailedResolver = _ => failed;
        renderer.AttachScene(scene);
        MethodInfo sync = typeof(RendererModule).GetMethod("SyncScene", BindingFlags.Instance | BindingFlags.NonPublic)!;
        sync.Invoke(renderer, null);
        sync.Invoke(renderer, null);
        Assert.Equal(2, requests);
        failed = true;
        sync.Invoke(renderer, null);
        Assert.Equal(1, renderer.FailedMeshCount);
        sync.Invoke(renderer, null);
        Assert.Equal(3, requests);
    }

}
