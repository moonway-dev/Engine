using System.Diagnostics;
using Engine.Animation;
using Engine.Core;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Assets;

public sealed class SceneAssetPreparation(AssetDatabase? assets, RendererModule? renderer = null, ILogger? log = null) : IDisposable
{
    private sealed record Request(string Stage, Func<bool> Poll, Func<float>? Progress);
    private readonly List<Request> _requests = [];
    private readonly List<IDisposable> _resources = [];
    private readonly HashSet<object> _keys = [];
    private int _cursor;
    public int Total { get; private set; }
    public int Resolved { get; private set; }
    public int Pending => Total - Resolved;
    public string Stage { get; private set; } = "loading assets";
    public float Progress => Total == 0 ? 1f : (Resolved + _requests.Sum(request =>
        Math.Clamp(request.Progress?.Invoke() ?? 0f, 0f, 1f))) / Total;

    public void Add(string stage, object key, Func<bool> poll, Func<float>? progress = null)
    {
        if (!_keys.Add(key))
            return;
        _requests.Add(new(stage, poll, progress));
        Total++;
    }

    public void AddObjects(IEnumerable<GameObject> objects)
    {
        foreach (GameObject item in objects)
        foreach (Component component in item.Components)
        {
            switch (component)
            {
                case Terrain terrain:
                    AddTerrain(terrain);
                    break;
                case MeshRenderer mesh:
                    AddMesh(mesh);
                    break;
                case AnimationMixer mixer when assets is not null:
                    if (!string.IsNullOrEmpty(mixer.Model))
                        Add("preparing animations", ("animation", mixer.Model), () =>
                        {
                            assets.GetModelSkeleton(mixer.Model);
                            assets.GetModelClips(mixer.Model);
                            return true;
                        });
                    if (!string.IsNullOrEmpty(mixer.LibraryAsset))
                        Add("preparing animations", ("library", mixer.LibraryAsset, mixer.Model), () =>
                        {
                            if (assets.GetAnimationLibrary(mixer.LibraryAsset, mixer.Model) is null)
                                log?.Warning($"Animation library '{mixer.LibraryAsset}' could not be prepared.");
                            return true;
                        });
                    break;
                case ParticleSystem particles:
                    AddMaterial(particles.Renderer.Material, new());
                    AddMaterial(particles.Renderer.TrailMaterial, new());
                    AddModel(particles.Renderer.Mesh.Key, string.Empty, false);
                    foreach (ParticleMeshEntry entry in particles.Renderer.Meshes)
                        AddModel(entry.Mesh.Key, string.Empty, false);
                    break;
                case SpriteRenderer sprite:
                    AddTexture(sprite.Texture, TextureSemantic.Albedo);
                    break;
                case DecalTrail trail:
                    AddMaterial(trail.MaterialAsset, new());
                    break;
                case Decal decal:
                    AddMaterial(decal.MaterialAsset, new());
                    AddTexture(decal.Texture, TextureSemantic.Albedo);
                    break;
            }
        }
    }

    private void AddTerrain(Terrain terrain)
    {
        RendererModule.TerrainPreparation? preparation = null;
        bool loaded = terrain.Data is not null;
        Add("preparing terrain", terrain, () =>
        {
            if (!loaded)
            {
                if (terrain.StreamingDistance > 0)
                    return true;
                if (terrain.HeightDataAsset.IsEmpty || assets is null)
                    return true;
                using Stream stream = VirtualFileSystem.OpenRead(assets.Catalog.ResolvePath(terrain.HeightDataAsset));
                terrain.LoadData(stream);
                loaded = true;
                return false;
            }
            if (renderer is null || !terrain.IsActiveInHierarchy)
                return true;
            if (preparation is null)
            {
                if (assets is not null && !TerrainTexturesReady(terrain))
                    return false;
                preparation = renderer.PrepareTerrain(terrain);
                _resources.Add(preparation);
            }
            preparation.Pump();
            Stage = $"preparing terrain ({preparation.Resolved}/{preparation.Total} chunks)";
            return preparation.IsComplete;
        }, () => preparation is null || preparation.Total == 0 ? 0f : (float)preparation.Resolved / preparation.Total);
        foreach (AssetReference reference in new[] { terrain.BaseMaterial, terrain.Layer1Material, terrain.Layer2Material, terrain.Layer3Material }.Concat(terrain.AdditionalMaterials))
            AddMaterial(reference, new());
    }

    private bool TerrainTexturesReady(Terrain terrain)
    {
        bool ready = true;
        foreach (AssetReference reference in new[] { terrain.BaseMaterial, terrain.Layer1Material, terrain.Layer2Material, terrain.Layer3Material }.Concat(terrain.AdditionalMaterials))
        {
            if (reference.IsEmpty)
                continue;
            MaterialProperties material = assets!.Materials.Resolve(reference).Properties;
            foreach (var (texture, semantic) in new[]
            {
                (material.AlbedoTexture, TextureSemantic.Albedo), (material.NormalTexture, TextureSemantic.Normal),
                (material.MetallicTexture, TextureSemantic.Metallic), (material.RoughnessTexture, TextureSemantic.Roughness),
                (material.AmbientOcclusionTexture, TextureSemantic.AmbientOcclusion), (material.EmissionTexture, TextureSemantic.Emission),
            })
            {
                if (texture.IsEmpty)
                    continue;
                assets.RequestTexture(texture, semantic);
                ready &= assets.IsTextureReady(texture, semantic);
            }
        }
        return ready;
    }

    private void AddMesh(MeshRenderer mesh)
    {
        if (mesh.Parts.Count == 0)
        {
            AddModel(mesh.ResourceKey, mesh.PartId, mesh is SkinnedMeshRenderer);
            AddMaterial(mesh.MaterialAsset, MaterialProperties.FromComponent(mesh));
            return;
        }
        foreach (MeshPart part in mesh.Parts)
        {
            AddModel(mesh.ResourceKey, part.PartId, mesh is SkinnedMeshRenderer);
            AddMaterial(part.MaterialAsset, part.Properties);
        }
    }

    private void AddModel(string key, string part, bool skinned)
    {
        if (assets is null || string.IsNullOrEmpty(key))
            return;
        Add("preparing meshes", ("mesh", key, part, skinned), () =>
            (skinned ? assets.RequestSkinnedMesh(key, part) : assets.RequestMesh(key, part)) is not null
                || assets.IsMeshImportFailed(key));
    }

    private void AddMaterial(AssetReference reference, MaterialProperties properties)
    {
        if (assets is null || reference.IsEmpty && properties == new MaterialProperties())
            return;
        object key = ("material", reference, reference.IsEmpty ? properties : null);
        if (!_keys.Add(key))
            return;
        MaterialProperties? resolved = null;
        bool failed = false;
        MaterialProperties? Resolve()
        {
            if (failed || resolved is not null)
                return resolved;
            try
            {
                return resolved = reference.IsEmpty ? properties : assets.Materials.Resolve(reference).Properties;
            }
            catch
            {
                failed = true;
                throw;
            }
        }
        Add("preparing materials", (key, "parameters"), () => { Resolve(); return true; });
        foreach (TextureSemantic semantic in new[] { TextureSemantic.Albedo, TextureSemantic.Metallic, TextureSemantic.Roughness,
            TextureSemantic.Normal, TextureSemantic.AmbientOcclusion, TextureSemantic.Emission, TextureSemantic.Height })
            Add("preparing textures", (key, semantic), () =>
            {
                if (Resolve() is not { } material)
                    return true;
                AssetReference texture = semantic switch
                {
                    TextureSemantic.Albedo => material.AlbedoTexture,
                    TextureSemantic.Metallic => material.MetallicTexture,
                    TextureSemantic.Roughness => material.RoughnessTexture,
                    TextureSemantic.Normal => material.NormalTexture,
                    TextureSemantic.AmbientOcclusion => material.AmbientOcclusionTexture,
                    TextureSemantic.Emission => material.EmissionTexture,
                    _ => material.HeightTexture,
                };
                if (texture.IsEmpty)
                    return true;
                assets.RequestTexture(texture, semantic);
                return assets.IsTextureReady(texture, semantic);
            });
    }

    private void AddTexture(AssetReference reference, TextureSemantic semantic)
    {
        if (assets is null || reference.IsEmpty)
            return;
        Add("preparing textures", ("texture", reference, semantic), () =>
        {
            assets.RequestTexture(reference, semantic);
            return assets.IsTextureReady(reference, semantic);
        });
    }

    public void Pump()
    {
        long started = Stopwatch.GetTimestamp();
        int count = _requests.Count;
        string? stage = null;
        for (int index = 0; index < count && _requests.Count > 0; index++)
        {
            _cursor %= _requests.Count;
            Request request = _requests[_cursor];
            if (stage is not null && request.Stage != stage)
                break;
            stage = request.Stage;
            Stage = stage;
            bool ready;
            try { ready = request.Poll(); }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                log?.Warning($"Scene resource {request.Stage} failed: {exception.Message}");
                ready = true;
            }
            if (ready)
            {
                _requests.RemoveAt(_cursor);
                Resolved++;
            }
            else
                _cursor++;
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 4)
                break;
        }
        assets?.PumpTextureStreaming();
        assets?.PumpClusterUploads();
    }

    public void Dispose()
    {
        foreach (IDisposable resource in _resources) resource.Dispose();
        _resources.Clear();
        _requests.Clear();
        _keys.Clear();
        Total = Resolved = _cursor = 0;
    }
}
