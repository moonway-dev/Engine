using Engine.Assets;
using Engine.Scene;
using Engine.Rendering;
using Engine.Physics;
using Engine.Audio;

namespace Engine.Editor;

internal sealed class EditorSceneAssetSource(AssetDatabase? assets, Scene.Scene current, RendererModule? renderer = null, AudioModule? audio = null) : ISceneAssetSource, IDisposable
{
    private readonly SceneAssetPreparation _preparation = new(assets, renderer);
    public int TotalAssets => _preparation.Total;
    public int ResolvedAssets => _preparation.Resolved;
    public int PendingAssets => _preparation.Pending;
    public string Stage => _preparation.Stage;
    public float PreparationProgress => _preparation.Progress;

    public void BeginSceneAssets(Scene.Scene scene)
    {
        _preparation.Dispose();
        GameObject[] objects = Objects(scene).ToArray();
        _preparation.AddObjects(objects);
        foreach (GameObject item in objects)
        {
            if (assets is not null && item.GetComponent<MeshCollider>() is { Enabled: true }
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

    private IEnumerable<GameObject> Objects(Scene.Scene scene)
    {
        foreach (GameObject item in scene.EnumerateHierarchy()) yield return item;
        if (assets is null) yield break;
        var references = current.EnumerateHierarchy()
            .SelectMany(item => item.Components.OfType<NetworkManager>())
            .Select(manager => manager.SelectedPlayerPrefab > 0 && manager.SelectedPlayerPrefab <= manager.PlayerPrefabVariants.Length
                ? manager.PlayerPrefabVariants[manager.SelectedPlayerPrefab - 1] : manager.PlayerPrefab)
            .Where(reference => !reference.IsEmpty).Distinct();
        foreach (AssetReference reference in references)
        {
            Scene.Scene template;
            try
            {
                PrefabAsset prefab = PrefabAsset.Load(assets.Catalog.ResolvePath(reference), reference.Key);
                template = new Scene.Scene(prefab.AssetKey);
                prefab.Instantiate(template);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                continue;
            }
            foreach (GameObject item in template.EnumerateHierarchy()) yield return item;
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
