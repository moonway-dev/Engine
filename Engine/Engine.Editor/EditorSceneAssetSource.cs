using Engine.Assets;
using Engine.Scene;
using Engine.Rendering;
using Engine.Physics;
using Engine.Core;

namespace Engine.Editor;

internal sealed class EditorSceneAssetSource(AssetDatabase? assets, Scene.Scene current) : ISceneAssetSource
{
    private readonly List<Func<bool>> _requests = [];
    private int _resolved;
    public int TotalAssets { get; private set; }
    public int ResolvedAssets => _resolved;
    public int PendingAssets => TotalAssets - _resolved;

    public void BeginSceneAssets(Scene.Scene scene)
    {
        _requests.Clear();
        _resolved = 0;
        if (assets is null)
        {
            TotalAssets = 0;
            return;
        }
        foreach (GameObject item in Objects(scene))
        {
            foreach (Terrain terrain in item.Components.OfType<Terrain>())
            {
                if (terrain.Data is not null || terrain.HeightDataAsset.IsEmpty)
                    continue;
                _requests.Add(() =>
                {
                    using Stream stream = VirtualFileSystem.OpenRead(assets.Catalog.ResolvePath(terrain.HeightDataAsset));
                    terrain.LoadData(stream);
                    return true;
                });
            }
            foreach (MeshRenderer renderer in item.Components.OfType<MeshRenderer>())
            {
                if (string.IsNullOrEmpty(renderer.ResourceKey)) continue;
                string key = renderer.ResourceKey;
                bool skinned = renderer is SkinnedMeshRenderer;
                IEnumerable<string> parts = renderer.Parts.Count == 0
                    ? [renderer.PartId] : renderer.Parts.Select(part => part.PartId);
                foreach (string part in parts)
                    _requests.Add(() => (skinned ? assets.RequestSkinnedMesh(key, part) : assets.RequestMesh(key, part)) is not null
                        || assets.IsMeshImportFailed(key));
            }
            if (item.GetComponent<MeshCollider>() is { Enabled: true }
                && item.GetComponent<MeshRenderer>() is { ResourceKey.Length: > 0 } mesh)
                _requests.Add(() => assets.RequestPhysicsMesh(item) is not null || assets.IsMeshImportFailed(mesh.ResourceKey));
        }
        TotalAssets = _requests.Count;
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

    public void PumpSceneAssets()
    {
        for (int i = _requests.Count - 1; i >= 0; i--)
        {
            bool ready;
            try { ready = _requests[i](); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { ready = true; }
            if (!ready) continue;
            _requests.RemoveAt(i);
            _resolved++;
        }
        assets?.PumpClusterUploads();
    }
}
