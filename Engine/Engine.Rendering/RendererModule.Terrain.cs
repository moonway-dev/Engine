using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;
using Engine.RHI;
using StbImageSharp;
using System.Text;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private sealed class TerrainChunk(Mesh mesh, Material material, ITexture[] textures, RenderItem item, long revision, int lod)
    {
        public Mesh Mesh = mesh;
        public Material Material = material;
        public ITexture[] Textures = textures;
        public RenderItem Item = item;
        public long Revision = revision;
        public int Lod = lod;
    }

    private sealed class TerrainState
    {
        public TerrainData? Data;
        public AssetReference Asset;
        public int Resolution;
        public int Width;
        public int Depth;
        public float SizeX;
        public float SizeZ;
        public float HeightScale;
        public string MaterialSignature = string.Empty;
        public TerrainLayerSource[] Layers = [];
        public bool LoadAttempted;
        public readonly Dictionary<(int X, int Z), TerrainChunk> Chunks = [];
    }

    private readonly Dictionary<Terrain, TerrainState> _terrainStates = [];
    private readonly Dictionary<string, ((long Length, long LastWriteTicks)? Stamp, TerrainImage Image)> _terrainImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _terrainImageFailures = new(StringComparer.OrdinalIgnoreCase);
    public Func<AssetReference, string>? TerrainPathResolver { get; set; }

    private void SyncTerrains()
    {
        if (_attachedScene is null || _device is null)
            return;
        HashSet<Terrain> active = [];
        int rebuildBudget = 8;
        foreach (Terrain terrain in _attachedScene.AllComponents.OfType<Terrain>())
        {
            if (!terrain.Owner.IsActiveInHierarchy)
                continue;
            active.Add(terrain);
            if (!_terrainStates.TryGetValue(terrain, out TerrainState? state))
                _terrainStates.Add(terrain, state = new TerrainState { Asset = terrain.HeightDataAsset });
            if (state.Asset != terrain.HeightDataAsset)
            {
                RemoveTerrainChunks(state);
                terrain.Data = null;
                state.Data = null;
                state.Asset = terrain.HeightDataAsset;
                state.LoadAttempted = false;
            }
            if (terrain.Data is null && !terrain.HeightDataAsset.IsEmpty && !state.LoadAttempted)
            {
                state.LoadAttempted = true;
                try
                {
                    string path = TerrainPathResolver?.Invoke(terrain.HeightDataAsset) ?? terrain.HeightDataAsset.Key;
                    using Stream stream = VirtualFileSystem.OpenRead(path);
                    terrain.LoadData(stream);
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
                {
                    _log?.Warning($"Terrain '{terrain.HeightDataAsset}' could not be loaded: {exception.Message}");
                }
            }
            TerrainData? data = terrain.Data;
            if (!terrain.Enabled)
            {
                RemoveTerrainChunks(state);
                continue;
            }
            if (data is null)
                continue;
            TerrainLayerSource[] layers = ResolveTerrainLayers(terrain, out string materialSignature);
            int resolution = Math.Clamp(terrain.ChunkResolution, 2, 1024);
            if (!ReferenceEquals(data, state.Data) || state.Width != data.Width || state.Depth != data.Depth
                || state.Resolution != resolution || state.SizeX != terrain.SizeX
                || state.SizeZ != terrain.SizeZ || state.HeightScale != terrain.HeightScale
                || state.MaterialSignature != materialSignature)
            {
                RemoveTerrainChunks(state);
                state.Data = data;
                state.Resolution = resolution;
                state.Width = data.Width;
                state.Depth = data.Depth;
                state.SizeX = terrain.SizeX;
                state.SizeZ = terrain.SizeZ;
                state.HeightScale = terrain.HeightScale;
                state.MaterialSignature = materialSignature;
                state.Layers = layers;
            }
            int countX = (data.Width - 2) / resolution + 1;
            int countZ = (data.Depth - 2) / resolution + 1;
            Vector3 viewPosition = _editorMode ? EditorCamera.Position : Camera.Position;
            float distance = (viewPosition - terrain.Transform.Position).Length;
            float lodDistance = MathF.Max(terrain.SizeX, terrain.SizeZ) * 2f;
            int lod = distance > lodDistance && lodDistance > 0f
                ? Math.Clamp((int)MathF.Log2(distance / lodDistance) + 1, 0, Math.Clamp(terrain.LodCount - 1, 0, 10)) : 0;
            for (int z = 0; z < countZ; z++)
            for (int x = 0; x < countX; x++)
            {
                long revision = data.GetChunkRevision(x, z, resolution);
                if (state.Chunks.TryGetValue((x, z), out TerrainChunk? chunk) && chunk.Revision == revision && chunk.Lod == lod)
                    continue;
                if (rebuildBudget == 0)
                {
                    LoadingMeshCount++;
                    continue;
                }
                rebuildBudget--;
                TerrainGeometry.BuildChunk(terrain, x, z, lod, out Vertex[] vertices, out uint[] indices);
                Mesh mesh = new(_device, vertices, indices, $"Terrain {terrain.Id} {x},{z}");
                Material? material = null;
                ITexture[]? textures = null;
                try
                {
                    material = CreateMaterial();
                    textures = CreateTerrainTextures(terrain, data, x, z, resolution, state.Layers);
                    material.AlbedoColor = Vector3.One;
                    material.Metallic = 1f;
                    material.Roughness = 1f;
                    material.EmissiveIntensity = 1f;
                    material.LegacyEmission = false;
                    material.AlbedoTexture = textures[0];
                    material.MetallicTexture = textures[1];
                    material.RoughnessTexture = textures[2];
                    material.NormalTexture = textures[3];
                    material.AmbientOcclusionTexture = textures[4];
                    material.EmissionTexture = textures[5];
                    foreach (var set in new[] { material.Set, material.RtSet })
                        if (set is not null)
                        {
                            for (int slot = 0; slot < 5; slot++) set.WriteTexture((uint)(slot + 1), textures[slot]);
                            set.WriteTexture(7, textures[5]);
                        }
                    foreach (var set in new[] { material.RtPrepassSet, material.RtGiPrepassSet })
                        if (set is not null)
                        {
                            set.WriteTexture(3, textures[2]);
                            set.WriteTexture(4, textures[3]);
                        }
                    if (chunk is not null)
                        RemoveTerrainChunk(state, (x, z), chunk);
                    RenderItem item = AddMesh(mesh, material, terrain.Transform.Position);
                    item.BoundTransform = terrain.Transform;
                    state.Chunks[(x, z)] = new TerrainChunk(mesh, material, textures, item, revision, lod);
                }
                catch
                {
                    if (material is not null)
                    {
                        _materials.Remove(material);
                        material.Dispose();
                    }
                    if (textures is not null)
                        foreach (ITexture texture in textures) texture.Dispose();
                    mesh.Dispose();
                    throw;
                }
            }
        }
        foreach (Terrain terrain in _terrainStates.Keys.Where(item => !active.Contains(item)).ToArray())
        {
            RemoveTerrainChunks(_terrainStates[terrain]);
            _terrainStates.Remove(terrain);
        }
    }

    private ITexture[] CreateTerrainTextures(Terrain terrain, TerrainData data, int chunkX, int chunkZ, int resolution, TerrainLayerSource[] layers)
    {
        byte[][] pixels = TerrainSurfaceBaker.Bake(terrain, data, chunkX, chunkZ, resolution, layers);
        List<ITexture> textures = [];
        try
        {
            for (int slot = 0; slot < pixels.Length; slot++)
            {
                ITexture texture = _device!.CreateTexture(new TextureDescription
                {
                    Extent = new Size2D(TerrainSurfaceBaker.Size, TerrainSurfaceBaker.Size),
                    Format = slot is 0 or 5 ? TextureFormat.R8G8B8A8Srgb : TextureFormat.R8G8B8A8UNorm,
                    Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
                });
                textures.Add(texture);
                _device.UploadTextureData(texture, pixels[slot]);
            }
            return textures.ToArray();
        }
        catch
        {
            foreach (ITexture texture in textures) texture.Dispose();
            throw;
        }
    }

    private TerrainLayerSource[] ResolveTerrainLayers(Terrain terrain, out string signature)
    {
        AssetReference[] references = [terrain.BaseMaterial, terrain.Layer1Material, terrain.Layer2Material, terrain.Layer3Material];
        TerrainLayerSource[] layers = new TerrainLayerSource[references.Length];
        StringBuilder builder = new();
        for (int i = 0; i < references.Length; i++)
        {
            AssetReference reference = references[i];
            builder.Append(reference.Key).Append('|');
            ResolvedMaterial? resolved = reference.IsEmpty ? null : MaterialResolver?.Invoke(reference);
            MaterialProperties? properties = resolved?.Properties;
            builder.Append(resolved?.Revision ?? 0).Append('|');
            if (properties is null)
            {
                layers[i] = new TerrainLayerSource(null, null, null, null, null, null, null);
                continue;
            }
            layers[i] = new TerrainLayerSource(properties,
                ResolveTerrainImage(properties.AlbedoTexture, builder),
                ResolveTerrainImage(properties.MetallicTexture, builder),
                ResolveTerrainImage(properties.RoughnessTexture, builder),
                ResolveTerrainImage(properties.NormalTexture, builder),
                ResolveTerrainImage(properties.AmbientOcclusionTexture, builder),
                ResolveTerrainImage(properties.EmissionTexture, builder));
        }
        signature = builder.ToString();
        return layers;
    }

    private TerrainImage? ResolveTerrainImage(AssetReference reference, StringBuilder signature)
    {
        if (reference.IsEmpty)
        {
            signature.Append("empty|");
            return null;
        }
        try
        {
            string path = TerrainPathResolver?.Invoke(reference) ?? reference.Key;
            var stamp = VirtualFileSystem.TryGetStamp(path);
            signature.Append(path).Append(':').Append(stamp?.Length).Append(':').Append(stamp?.LastWriteTicks).Append('|');
            if (_terrainImages.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                return cached.Image;
            ImageResult image = ImageResult.FromMemory(VirtualFileSystem.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
            TerrainImage result = new(image.Data, image.Width, image.Height);
            _terrainImages[path] = (stamp, result);
            _terrainImageFailures.Remove(reference.Key);
            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            signature.Append(reference.Key).Append("|missing|");
            if (_terrainImageFailures.Add(reference.Key))
                _log?.Warning($"Terrain texture '{reference}' could not be loaded: {exception.Message}");
            return null;
        }
    }

    private void RemoveTerrainChunk(TerrainState state, (int X, int Z) key, TerrainChunk chunk)
    {
        EnsureMaterialIdle();
        _items.Remove(chunk.Item);
        _materials.Remove(chunk.Material);
        chunk.Material.Dispose();
        foreach (ITexture texture in chunk.Textures) texture.Dispose();
        chunk.Mesh.Dispose();
        state.Chunks.Remove(key);
    }

    private void RemoveTerrainChunks(TerrainState state)
    {
        foreach (var pair in state.Chunks.ToArray())
            RemoveTerrainChunk(state, pair.Key, pair.Value);
    }

    private void ClearTerrainMeshes()
    {
        if (_terrainStates.Count != 0)
        {
            _rhi?.WaitIdle();
            _materialIdle = true;
        }
        foreach (TerrainState state in _terrainStates.Values)
            RemoveTerrainChunks(state);
        _terrainStates.Clear();
        _terrainImages.Clear();
        _terrainImageFailures.Clear();
    }
}
