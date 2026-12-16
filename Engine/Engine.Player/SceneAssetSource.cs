using AudioModule = Engine.Audio.AudioModule;
using AudioSource = Engine.Audio.AudioSource;
using Engine.Assets;
using Engine.Core;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Player;

internal sealed class SceneAssetSource(AssetDatabase assets, AudioModule? audio, ILogger? log, RendererModule? renderer = null) : ISceneAssetSource, IDisposable
{
    private readonly SceneAssetPreparation _preparation = new(assets, renderer, log);
    public AssetReference[] TransitionPlayerPrefabs { get; set; } = [];
    public int TotalAssets => _preparation.Total;
    public int ResolvedAssets => _preparation.Resolved;
    public int PendingAssets => _preparation.Pending;
    public string Stage => _preparation.Stage;
    public float PreparationProgress => _preparation.Progress;

    public void BeginSceneAssets(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _preparation.Dispose();
        GameObject[] objects = EnumeratePreloadObjects(scene).ToArray();
        _preparation.AddObjects(objects);
        foreach (GameObject item in objects)
        {
            if (item.GetComponent<MeshCollider>() is { Enabled: true }
                && item.GetComponent<MeshRenderer>() is { ResourceKey.Length: > 0 } mesh)
                _preparation.Add("preparing colliders", ("collider", mesh.ResourceKey, mesh.PartId),
                    () => assets.RequestPhysicsMesh(item) is not null || assets.IsMeshImportFailed(mesh.ResourceKey));
            if (audio is null)
                continue;
            foreach (AudioSource source in item.Components.OfType<AudioSource>())
            {
                if (!source.Enabled || !source.Preload && !source.PlayOnAwake || string.IsNullOrEmpty(source.Clip))
                    continue;
                string clip = source.Clip;
                _preparation.Add("preparing audio", ("audio", clip), () => audio.PrepareClip(clip));
            }
        }
    }

    private IEnumerable<GameObject> EnumeratePreloadObjects(SceneModel scene)
    {
        foreach (GameObject gameObject in scene.EnumerateHierarchy())
            yield return gameObject;
        var references = scene.EnumerateHierarchy()
            .SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>())
            .SelectMany(manager => new[] { manager.PlayerPrefab }.Concat(manager.PlayerPrefabVariants))
            .Concat(TransitionPlayerPrefabs).Where(reference => !reference.IsEmpty).Distinct();
        TransitionPlayerPrefabs = [];
        foreach (AssetReference reference in references)
        {
            SceneModel? template = null;
            try
            {
                PrefabAsset prefab = PrefabAsset.Load(assets.Catalog.ResolvePath(reference), reference.Key);
                template = new SceneModel(prefab.AssetKey);
                prefab.Instantiate(template);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                log?.Warning($"Player prefab preload failed: {exception.Message}");
            }
            if (template is not null)
                foreach (GameObject gameObject in template.EnumerateHierarchy())
                    yield return gameObject;
        }
    }

    public void PumpSceneAssets() => _preparation.Pump();
    public void EndSceneAssets(bool completed)
    {
        if (!completed)
            Dispose();
    }
    public void Dispose() => _preparation.Dispose();
}
