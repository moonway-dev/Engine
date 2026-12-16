using AnimationMixer = Engine.Animation.AnimationMixer;
using AudioModule = Engine.Audio.AudioModule;
using AudioSource = Engine.Audio.AudioSource;
using Engine.Assets;
using Engine.Core;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Player;

internal sealed class SceneAssetSource(AssetDatabase assets, AudioModule? audio, ILogger? log) : ISceneAssetSource
{
    private readonly List<Func<bool>> _requests = [];
    private int _satisfied;
    public AssetReference[] TransitionPlayerPrefabs { get; set; } = [];

    public int TotalAssets { get; private set; }

    public int ResolvedAssets => _satisfied;

    public int PendingAssets => Math.Max(0, TotalAssets - ResolvedAssets);

    public void BeginSceneAssets(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _requests.Clear();
        _satisfied = 0;
        foreach (GameObject gameObject in EnumeratePreloadObjects(scene))
        {
            foreach (Component component in gameObject.Components)
            {
                switch (component)
                {
                    case Terrain terrain when terrain.Data is null && !terrain.HeightDataAsset.IsEmpty:
                        AddRequest(() =>
                        {
                            using Stream stream = VirtualFileSystem.OpenRead(assets.Catalog.ResolvePath(terrain.HeightDataAsset));
                            terrain.LoadData(stream);
                            return true;
                        });
                        break;
                    case SkinnedMeshRenderer skinned:
                        AddMesh(skinned, skinned: true);
                        break;
                    case MeshRenderer mesh:
                        AddMesh(mesh, skinned: false);
                        break;
                }
                switch (component)
                {
                    case MeshCollider { Enabled: true }:
                        if (gameObject.GetComponent<MeshRenderer>() is { ResourceKey.Length: > 0 } colliderMesh)
                            AddRequest(() => assets.RequestPhysicsMesh(gameObject) is not null || assets.IsMeshImportFailed(colliderMesh.ResourceKey));
                        break;
                    case AudioSource { Enabled: true, Preload: true } source when !string.IsNullOrEmpty(source.Clip):
                        AddAudio(source.Clip);
                        break;
                    case AnimationMixer { Enabled: true } mixer:
                        AddAnimation(mixer);
                        break;
                }
            }
        }
        TotalAssets = _requests.Count;
    }

    private IEnumerable<GameObject> EnumeratePreloadObjects(SceneModel scene)
    {
        foreach (var gameObject in scene.EnumerateHierarchy())
            yield return gameObject;

        var references = scene.EnumerateHierarchy()
            .SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>())
            .SelectMany(manager => new[] { manager.PlayerPrefab }.Concat(manager.PlayerPrefabVariants))
            .Concat(TransitionPlayerPrefabs).Where(reference => !reference.IsEmpty).Distinct();
        TransitionPlayerPrefabs = [];
        foreach (var reference in references)
        {
            SceneModel? template = null;
            try
            {
                var prefab = PrefabAsset.Load(assets.Catalog.ResolvePath(reference), reference.Key);
                template = new SceneModel(prefab.AssetKey);
                prefab.Instantiate(template);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                log?.Warning($"Player prefab preload failed: {exception.Message}");
            }
            if (template is not null)
                foreach (var gameObject in template.EnumerateHierarchy())
                    yield return gameObject;
        }
    }

    public void PumpSceneAssets()
    {
        for (int index = _requests.Count - 1; index >= 0; index--)
        {
            if (!Evaluate(_requests[index]))
                continue;
            _requests.RemoveAt(index);
            _satisfied++;
        }
        assets.PumpClusterUploads();
    }

    private bool Evaluate(Func<bool> request)
    {
        try
        {
            return request();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            log?.Warning($"Scene asset request failed: {exception.Message}");
            return true;
        }
    }

    private void AddRequest(Func<bool> request) => _requests.Add(request);

    private void AddMesh(MeshRenderer component, bool skinned)
    {
        if (string.IsNullOrEmpty(component.ResourceKey))
            return;
        if (component.Parts.Count == 0)
        {
            string partId = component.PartId;
            AddRequest(() => ResolveMesh(component.ResourceKey, partId, skinned) is not null || assets.IsMeshImportFailed(component.ResourceKey));
            AddMaterial(component.MaterialAsset, MaterialProperties.FromComponent(component));
            return;
        }
        foreach (MeshPart part in component.Parts)
        {
            string partId = part.PartId;
            AddRequest(() => ResolveMesh(component.ResourceKey, partId, skinned) is not null || assets.IsMeshImportFailed(component.ResourceKey));
            AddMaterial(part.MaterialAsset, part.Properties);
        }
    }

    private Mesh? ResolveMesh(string key, string partId, bool skinned)
    {
        if (skinned)
            return string.IsNullOrEmpty(partId) ? assets.RequestSkinnedMesh(key) : assets.RequestSkinnedMesh(key, partId);
        return string.IsNullOrEmpty(partId) ? assets.RequestMesh(key) : assets.RequestMesh(key, partId);
    }

    private void AddMaterial(AssetReference reference, MaterialProperties properties)
    {
        MaterialProperties resolved = properties;
        if (!reference.IsEmpty)
        {
            try
            {
                resolved = assets.Materials.Resolve(reference).Properties;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                log?.Warning($"Material '{reference}' could not be loaded: {exception.Message}");
            }
        }
        AddTexture(resolved.AlbedoTexture, TextureSemantic.Albedo);
        AddTexture(resolved.MetallicTexture, TextureSemantic.Metallic);
        AddTexture(resolved.RoughnessTexture, TextureSemantic.Roughness);
        AddTexture(resolved.NormalTexture, TextureSemantic.Normal);
        AddTexture(resolved.AmbientOcclusionTexture, TextureSemantic.AmbientOcclusion);
        AddTexture(resolved.EmissionTexture, TextureSemantic.Emission);
        AddTexture(resolved.HeightTexture, TextureSemantic.Height);
    }

    private void AddTexture(AssetReference reference, TextureSemantic semantic)
    {
        if (reference.IsEmpty || reference.Key.Length == 0)
            return;
        try
        {
            assets.LoadTexture(reference.Key, semantic);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            log?.Warning($"Texture '{reference}' could not be loaded: {exception.Message}");
        }
    }

    private void AddAudio(string clip)
    {
        if (audio is null)
            return;
        audio.Preload(clip);
        AddRequest(() => audio.IsClipPreloadComplete(clip));
    }

    private void AddAnimation(AnimationMixer mixer)
    {
        if (!string.IsNullOrEmpty(mixer.Model))
        {
            assets.GetModelSkeleton(mixer.Model);
            assets.GetModelClips(mixer.Model);
        }
        if (string.IsNullOrEmpty(mixer.LibraryAsset))
            return;
        string library = mixer.LibraryAsset;
        string model = mixer.Model;
        AddRequest(() => assets.GetAnimationLibrary(library, model) is not null);
    }
}
