using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;
using Engine.RHI;
using StbImageSharp;
using System.Text;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private sealed class TerrainMesh(Mesh mesh, long revision, int lod)
    {
        public Mesh Mesh = mesh;
        public long Revision = revision;
        public int Lod = lod;
        public TerrainDetailGeometry? Detail;
    }

    private sealed class TerrainChunk(Material material, RenderItem item, int frameCount)
    {
        public Material Material = material;
        public ITexture[] Textures = [];
        public RenderItem Item = item;
        public long PaintRevision = -1;
        public bool Preview;
        public bool Gpu;
        public long RequestNumber;
        public readonly TerrainMesh?[] Meshes = new TerrainMesh?[frameCount];
    }

    private sealed class TerrainState
    {
        public TerrainData? Data;
        public AssetReference Asset;
        public int Resolution;
        public int TextureResolution;
        public int Width;
        public int Depth;
        public float SizeX;
        public float SizeZ;
        public float HeightScale;
        public string MaterialSignature = string.Empty;
        public TerrainLayerSource[] Layers = [];
        public TerrainMaterialResources? Gpu;
        public bool LoadAttempted;
        public bool WasEditing;
        public Task<TerrainData>? Loading;
        public AssetReference LoadingAsset;
        public readonly Dictionary<(int X, int Z), TerrainChunk> Chunks = [];
    }

    private sealed record TerrainBake(Terrain Terrain, TerrainState State, TerrainChunk Chunk, TerrainData Data,
        int X, int Z, long Revision, string Signature, TerrainSurfaceKey Key, Task<byte[][]> Task);

    private sealed record TerrainSurfaceKey(int Width, int Depth, float SizeX, float SizeZ,
        int StartX, int StartZ, int Columns, int Rows, int Resolution, string Signature, string Weights, bool Preview);

    private readonly Dictionary<Terrain, TerrainState> _terrainStates = [];
    private readonly Dictionary<string, ((long Length, long LastWriteTicks)? Stamp, TerrainImage Image)> _terrainImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _terrainImageFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, List<IDisposable>> _retiredTerrainResources = [];
    private readonly List<TerrainBake> _terrainBakes = [];
    private readonly Dictionary<TerrainSurfaceKey, byte[][]> _terrainSurfaceCache = [];
    private readonly Queue<TerrainSurfaceKey> _terrainSurfaceOrder = [];
    private long _terrainBakeNumber;
    private long _terrainRevision;
    internal static int TerrainBakeConcurrency => Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
    internal int TerrainGeometryUpdateCount { get; private set; }
    internal int TerrainTextureBakeCount { get; private set; }
    internal long TerrainRevision => _terrainRevision;
    public Func<AssetReference, string>? TerrainPathResolver { get; set; }

    private void SyncTerrains()
    {
        _terrainRevision++;
        BeginTerrainFoliageFrame();
        if (_attachedScene is null || _device is null)
            return;
        ReleaseTerrainResources(_activeFrameSlot);
        _terrainMaterialItems.Clear();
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
            if (!UpdateTerrainResidency(terrain, state))
            {
                RemoveTerrainFoliage(terrain);
                continue;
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
            if (!terrain.Enabled || data is null)
            {
                RemoveTerrainChunks(state);
                RemoveTerrainFoliage(terrain);
                continue;
            }
            SyncTerrainFoliage(terrain, data);
            if (data.WeightLayerCount < 4 + terrain.AdditionalMaterials.Count)
                data.ResizeLayers(4 + terrain.AdditionalMaterials.Count);
            TerrainLayerSource[] layers = ResolveTerrainLayers(terrain, out string materialSignature);
            int resolution = Math.Clamp(terrain.ChunkResolution, 2, 1024);
            if (!ReferenceEquals(data, state.Data) || state.Width != data.Width || state.Depth != data.Depth
                || state.Resolution != resolution || state.TextureResolution != TerrainSurfaceBaker.NormalizeResolution(terrain.TextureResolution) || state.SizeX != terrain.SizeX
                || state.SizeZ != terrain.SizeZ || state.HeightScale != terrain.HeightScale)
            {
                RemoveTerrainChunks(state);
                state.Data = data;
                state.Resolution = resolution;
                state.TextureResolution = TerrainSurfaceBaker.NormalizeResolution(terrain.TextureResolution);
                state.Width = data.Width;
                state.Depth = data.Depth;
                state.SizeX = terrain.SizeX;
                state.SizeZ = terrain.SizeZ;
                state.HeightScale = terrain.HeightScale;
            }
            if (state.WasEditing && !terrain.IsEditing)
                foreach (TerrainChunk chunk in state.Chunks.Values)
                    if (chunk.Preview) chunk.PaintRevision = -1;
            state.WasEditing = terrain.IsEditing;
            if (state.MaterialSignature != materialSignature)
            {
                if (state.Gpu is not null)
                {
                    RetireTerrainResource(state.Gpu);
                    state.Gpu = null;
                }
                foreach (TerrainChunk chunk in state.Chunks.Values)
                    chunk.PaintRevision = -1;
            }
            state.MaterialSignature = materialSignature;
            state.Layers = layers;
            bool useGpu = CanUseTerrainMaterials(terrain, data);
            if (state.Gpu is not null && (!useGpu || state.Gpu.Weights.LayerCount != data.WeightLayerCount
                || state.Gpu.Weights.RequiresReplacement))
            {
                RetireTerrainResource(state.Gpu);
                state.Gpu = null;
            }
            if (useGpu)
            {
                state.Gpu ??= CreateTerrainMaterialResources(terrain, state);
                state.Gpu.Weights.Update();
            }
            foreach (TerrainChunk existingChunk in state.Chunks.Values)
            {
                if (existingChunk.Gpu == useGpu)
                    continue;
                if (useGpu)
                    SetTerrainLayeredMaterial(existingChunk);
                else
                {
                    existingChunk.Item.TerrainMaterials = null;
                    existingChunk.Gpu = false;
                    existingChunk.PaintRevision = -1;
                }
            }
            int countX = (data.Width - 2) / resolution + 1;
            int countZ = (data.Depth - 2) / resolution + 1;
            int lod = 0;
            for (int z = 0; z < countZ; z++)
            for (int x = 0; x < countX; x++)
            {
                long revision = data.GetHeightChunkRevision(x, z, resolution);
                state.Chunks.TryGetValue((x, z), out TerrainChunk? chunk);
                int meshSlot = _device.Features.SupportsAccelerationStructures ? 0 : _activeFrameSlot;
                TerrainMesh? current = chunk?.Meshes[meshSlot];
                if (current is not null)
                {
                    chunk!.Item.Mesh = current.Mesh;
                    chunk.Item.TerrainDetail = current.Detail;
                    chunk.Item.TerrainMaximumPixelError = terrain.MaximumPixelError;
                }
                bool needsRayTracingMesh = current is not null && _lastRtMasterEnabled
                    && _device.Features.SupportsAccelerationStructures && current.Mesh.RayTracingVertices is null;
                if (current is not null && !needsRayTracingMesh && current.Revision == revision && current.Lod == lod
                    && (!useGpu || current.Detail is not null && current.Detail.Levels.Length == TerrainDetailLevelCount(terrain, x, z)))
                {
                    chunk!.Item.Mesh = current.Mesh;
                    continue;
                }
                if (rebuildBudget <= 0 && (chunk is null || current is not null))
                {
                    LoadingMeshCount++;
                    continue;
                }
                rebuildBudget--;
                TerrainGeometry.BuildChunk(terrain, x, z, lod, out Vertex[] vertices, out uint[] indices);
                if (current is not null && current.Lod == lod && !_device.Features.SupportsAccelerationStructures)
                {
                    current.Mesh.UpdateVertices(vertices);
                    current.Revision = revision;
                }
                else
                {
                    Mesh mesh = new(_device, vertices, indices, $"Terrain {terrain.Id} {x},{z}", rayTracing: _lastRtMasterEnabled);
                    if (chunk is null)
                    {
                        Material material = CreateMaterial();
                        RenderItem item = AddMesh(mesh, material, terrain.Transform.Position);
                        item.BoundTransform = terrain.Transform;
                        chunk = new TerrainChunk(material, item, Math.Max(_frameSets.Length, 1));
                        if (useGpu)
                        {
                            material.AlbedoColor = Vector3.One;
                            chunk.Gpu = true;
                        }
                        state.Chunks.Add((x, z), chunk);
                    }
                    if (current is not null)
                    {
                        if (current.Detail is not null) RetireTerrainResource(current.Detail);
                        RetireTerrainResource(current.Mesh);
                    }
                    current = new TerrainMesh(mesh, revision, lod);
                    chunk.Meshes[meshSlot] = current;
                }
                if (useGpu)
                {
                    if (current.Detail is not null)
                        RetireTerrainResource(current.Detail);
                    current.Detail = TerrainGeometry.BuildDetail(_device, terrain, x, z, current.Mesh, vertices);
                }
                chunk!.Item.Mesh = current.Mesh;
                chunk.Item.TerrainDetail = current.Detail;
                chunk.Item.TerrainMaximumPixelError = terrain.MaximumPixelError;
                TerrainGeometryUpdateCount++;
            }
            if (state.Gpu is not null)
                foreach (TerrainChunk gpuChunk in state.Chunks.Values)
                {
                    gpuChunk.Item.TerrainMaterials = state.Gpu;
                    _terrainMaterialItems[gpuChunk.Item] = state.Gpu;
                }
        }
        foreach (Terrain terrain in _terrainStates.Keys.Where(item => !active.Contains(item)).ToArray())
        {
            RemoveTerrainChunks(_terrainStates[terrain]);
            RemoveTerrainFoliage(terrain);
            _terrainStates.Remove(terrain);
        }
        CompleteTerrainBake();
        StartTerrainBake();
    }

    private static int TerrainDetailLevelCount(Terrain terrain, int x, int z)
    {
        int span = Math.Clamp(terrain.ChunkResolution, 2, 1024);
        int size = Math.Max(Math.Min(span, terrain.Data!.Width - 1 - x * span), Math.Min(span, terrain.Data.Depth - 1 - z * span));
        return Math.Min(Math.Clamp(terrain.LodCount, 1, 11), 1 + (int)MathF.Ceiling(MathF.Log2(size)));
    }

    private static long GetTerrainSurfaceRevision(Terrain terrain, TerrainData data, int x, int z, int resolution) =>
        terrain.AutoTextureByHeight ? data.GetChunkRevision(x, z, resolution) : data.GetPaintChunkRevision(x, z, resolution);

    private void StartTerrainBake()
    {
        var pending = _terrainBakes.Select(bake => bake.Chunk).ToHashSet();
        var requests = _terrainStates.SelectMany(pair => pair.Value.Chunks.Select(chunk =>
            (Terrain: pair.Key, State: pair.Value, Chunk: chunk.Value, X: chunk.Key.X, Z: chunk.Key.Z)))
            .Where(request => request.State.Data is { } data && !pending.Contains(request.Chunk)
                && request.State.Gpu is null
                && request.Chunk.PaintRevision != GetTerrainSurfaceRevision(request.Terrain, data, request.X, request.Z, request.State.Resolution))
            .OrderByDescending(request => request.State.Data!.GetPaintChunkRevision(request.X, request.Z, request.State.Resolution))
            .ThenBy(request => request.Chunk.RequestNumber);
        int applied = 0;
        foreach (var request in requests)
        {
            if (_terrainBakes.Count + _preparedTerrains.Values.Sum(preparation => preparation.PendingBakeCount)
                >= TerrainBakeConcurrency || applied >= 4)
                break;
            TerrainData source = request.State.Data!;
            long revision = GetTerrainSurfaceRevision(request.Terrain, source, request.X, request.Z, request.State.Resolution);
            TerrainSurfaceSnapshot snapshot = TerrainSurfaceBaker.Capture(request.Terrain, source, request.X, request.Z, request.State.Resolution);
            if (TryApplyUniformTerrainSurface(request.Chunk, revision, snapshot, request.State.Layers))
            {
                applied++;
                continue;
            }
            TerrainSurfaceKey key = CreateTerrainSurfaceKey(snapshot, request.State.MaterialSignature);
            request.Chunk.RequestNumber = ++_terrainBakeNumber;
            TerrainLayerSource[] layers = request.State.Layers;
            if (_terrainSurfaceCache.TryGetValue(key, out byte[][]? pixels))
            {
                ApplyTerrainSurface(request.Chunk, revision, pixels, key.Preview);
                applied++;
                continue;
            }
            Task<byte[][]> task = _terrainBakes.FirstOrDefault(bake => bake.Key == key)?.Task
                ?? Task.Run(() => TerrainSurfaceBaker.Bake(snapshot, layers));
            _terrainBakes.Add(new(request.Terrain, request.State, request.Chunk, source, request.X, request.Z,
                revision, request.State.MaterialSignature, key, task));
            TerrainTextureBakeCount++;
        }
    }

    private bool TryApplyUniformTerrainSurface(TerrainChunk chunk, long revision, TerrainSurfaceSnapshot snapshot, TerrainLayerSource[] layers)
    {
        int layer = FindUniformTerrainLayer(snapshot.Weights);
        if (layer < 0 || layer >= layers.Length || TextureResolver is null || layers[layer].Properties is not { } properties
            || layers[layer].AlbedoWidth <= 0 || layers[layer].AlbedoHeight <= 0
            || ResolveTexture(properties.AlbedoTexture, MaterialTextureSlot.Albedo) is null)
            return false;
        ApplyUniformTerrainSurface(chunk, revision, snapshot, properties);
        return true;
    }

    internal static int FindUniformTerrainLayer(float[,,] weights)
    {
        int layers = weights.GetLength(2);
        int selected = -1;
        for (int layer = 0; layer < layers; layer++)
            if (weights[0, 0, layer] == 1f)
            {
                selected = layer;
                break;
            }
        if (selected < 0)
            return -1;
        for (int z = 0; z < weights.GetLength(0); z++)
            for (int x = 0; x < weights.GetLength(1); x++)
                for (int layer = 0; layer < layers; layer++)
                    if (weights[z, x, layer] != (layer == selected ? 1f : 0f))
                        return -1;
        return selected;
    }

    private void ApplyUniformTerrainSurface(TerrainChunk chunk, long revision, TerrainSurfaceSnapshot snapshot,
        MaterialProperties properties)
    {
        Material material = CreateMaterial();
        try
        {
            material.AlbedoColor = properties.AlbedoColor;
            material.Metallic = properties.Metallic;
            material.Roughness = properties.Roughness;
            material.EmissiveIntensity = properties.EmissiveIntensity;
            material.EmissionColor = properties.EmissionColor;
            material.LegacyEmission = properties.LegacyEmission;
            material.NormalScale = properties.NormalScale;
            material.AoStrength = properties.AoStrength;
            material.MetallicChannel = properties.MetallicChannel;
            material.RoughnessChannel = properties.RoughnessChannel;
            material.AmbientOcclusionChannel = properties.AmbientOcclusionChannel;
            float startX = snapshot.StartX * snapshot.SizeX / (snapshot.Width - 1);
            float startZ = snapshot.StartZ * snapshot.SizeZ / (snapshot.Depth - 1);
            float extentX = (snapshot.Weights.GetLength(1) - 1) * snapshot.SizeX / (snapshot.Width - 1);
            float extentZ = (snapshot.Weights.GetLength(0) - 1) * snapshot.SizeZ / (snapshot.Depth - 1);
            float tileX = properties.UvScale.X;
            float tileZ = properties.UvScale.Y;
            material.UvScale = new Vector2(extentX * (128f / 127f) * tileX, extentZ * (128f / 127f) * tileZ);
            material.UvOffset = new Vector2(properties.UvOffset.X + (startX - extentX * (0.5f / 127f)) * tileX,
                properties.UvOffset.Y + (startZ - extentZ * (0.5f / 127f)) * tileZ);
            ApplyMaterialTextures(MaterialTextureReferences.From(properties), material);
        }
        catch
        {
            _materials.Remove(material);
            material.Dispose();
            throw;
        }
        _materials.Remove(chunk.Material);
        RetireTerrainResource(chunk.Material);
        foreach (ITexture texture in chunk.Textures)
            RetireTerrainResource(texture);
        chunk.Material = material;
        chunk.Textures = [];
        chunk.Item.Material = material;
        chunk.PaintRevision = revision;
        chunk.Preview = snapshot.Preview;
    }

    private void CompleteTerrainBake()
    {
        foreach (TerrainBake bake in _terrainBakes.Where(bake => bake.Task.IsCompleted).ToArray())
        {
            _terrainBakes.Remove(bake);
            if (!bake.Task.IsCompletedSuccessfully)
            {
                _log?.Warning($"Terrain surface could not be baked: {bake.Task.Exception?.GetBaseException().Message}");
                continue;
            }
            if (!_terrainStates.TryGetValue(bake.Terrain, out TerrainState? state) || state != bake.State
                || state.Gpu is not null
                || !ReferenceEquals(state.Data, bake.Data) || state.MaterialSignature != bake.Signature
                || bake.Key.Preview != bake.Terrain.IsEditing
                || !state.Chunks.TryGetValue((bake.X, bake.Z), out TerrainChunk? chunk) || chunk != bake.Chunk)
                continue;
            CacheTerrainSurface(bake.Key, bake.Task.Result);
            ApplyTerrainSurface(chunk, bake.Revision, bake.Task.Result, bake.Key.Preview);
        }
    }

    private static TerrainSurfaceKey CreateTerrainSurfaceKey(TerrainSurfaceSnapshot snapshot, string signature) =>
        new(snapshot.Width, snapshot.Depth, snapshot.SizeX, snapshot.SizeZ,
            snapshot.StartX, snapshot.StartZ, snapshot.Weights.GetLength(1), snapshot.Weights.GetLength(0),
            snapshot.Resolution, signature, Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(ref snapshot.Weights[0, 0, 0], snapshot.Weights.Length)))), snapshot.Preview);

    private void CacheTerrainSurface(TerrainSurfaceKey key, byte[][] pixels)
    {
        if (!_terrainSurfaceCache.TryAdd(key, pixels))
            return;
        _terrainSurfaceOrder.Enqueue(key);
        while (_terrainSurfaceOrder.Count > 16)
            _terrainSurfaceCache.Remove(_terrainSurfaceOrder.Dequeue());
    }

    private void ApplyTerrainSurface(TerrainChunk chunk, long revision, byte[][] pixels, bool preview = false)
    {
        ITexture[] textures = CreateTerrainTextures(pixels, preview);
        Material? material = null;
        try
        {
            material = CreateMaterial();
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
        }
        catch
        {
            if (material is not null)
            {
                _materials.Remove(material);
                material.Dispose();
            }
            foreach (ITexture texture in textures) texture.Dispose();
            throw;
        }
        _materials.Remove(chunk.Material);
        RetireTerrainResource(chunk.Material);
        foreach (ITexture texture in chunk.Textures) RetireTerrainResource(texture);
        chunk.Material = material;
        chunk.Textures = textures;
        chunk.Item.Material = material;
        chunk.PaintRevision = revision;
        chunk.Preview = preview;
    }

    private static int TextureSize(byte[] pixels) => pixels.Length == TerrainSurfaceBaker.PreviewSize * TerrainSurfaceBaker.PreviewSize * 4
        ? TerrainSurfaceBaker.PreviewSize
        : (int)Math.Sqrt(pixels.Length / 4);

    private ITexture[] CreateTerrainTextures(byte[][] pixels, bool preview)
    {
        List<ITexture> textures = [];
        try
        {
            for (int slot = 0; slot < pixels.Length; slot++)
            {
                int textureSize = TextureSize(pixels[slot]);
                ITexture texture = _device!.CreateTexture(new TextureDescription
                {
                    Extent = new Size2D(textureSize, textureSize),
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
        AssetReference[] references = Enumerable.Range(0, terrain.Data?.WeightLayerCount ?? 4).Select(terrain.GetLayerMaterial).ToArray();
        TerrainLayerSource[] layers = new TerrainLayerSource[references.Length];
        StringBuilder builder = new();
        builder.Append(terrain.AutoTextureByHeight).Append('|').Append(terrain.AutoTextureStartHeight).Append('|')
            .Append(terrain.AutoTextureHeightInterval).Append('|').Append(terrain.AutoTextureBlendDistance).Append('|')
            .Append(terrain.MicroHeightBlend).Append('|').Append(terrain.TriplanarBlend).Append('|').Append(terrain.TilingVariation).Append('|')
            .Append(terrain.AutoTextureBySlope).Append('|').Append(terrain.AutoTextureSlopeStart).Append('|')
            .Append(terrain.AutoTextureSlopeEnd).Append('|').Append(terrain.AutoTextureSlopeLayer).Append('|');
        for (int i = 0; i < references.Length; i++)
        {
            AssetReference reference = references[i];
            builder.Append(reference.Key).Append('|');
            ResolvedMaterial? resolved = reference.IsEmpty ? null : MaterialResolver?.Invoke(reference);
            MaterialProperties? properties = resolved?.Properties;
            builder.Append(resolved?.Revision ?? 0).Append('|').Append(properties).Append('|');
            if (properties is null)
            {
                layers[i] = new TerrainLayerSource(null, null, null, null, null, null, null);
                continue;
            }
            if (terrain.Data is { } terrainData && CanUseTerrainMaterials(terrain, terrainData))
            {
                foreach (AssetReference texture in new[] { properties.AlbedoTexture, properties.MetallicTexture,
                    properties.RoughnessTexture, properties.NormalTexture, properties.AmbientOcclusionTexture, properties.EmissionTexture, properties.HeightTexture })
                {
                    if (texture.IsEmpty)
                        continue;
                    if (TextureRevisionResolver is not null)
                    {
                        builder.Append(texture.Key).Append(':').Append(TextureRevisionResolver(texture, MaterialTextureSlot.Albedo)).Append('|');
                        continue;
                    }
                    string path = TerrainPathResolver?.Invoke(texture) ?? texture.Key;
                    var stamp = VirtualFileSystem.TryGetStamp(path);
                    builder.Append(path).Append(':').Append(stamp?.Length).Append(':').Append(stamp?.LastWriteTicks).Append('|');
                }
                layers[i] = new TerrainLayerSource(properties, null, null, null, null, null, null);
                continue;
            }
            TerrainImage? albedo = ResolveTerrainImage(properties.AlbedoTexture, builder);
            layers[i] = new TerrainLayerSource(properties,
                albedo,
                ResolveTerrainImage(properties.MetallicTexture, builder),
                ResolveTerrainImage(properties.RoughnessTexture, builder),
                ResolveTerrainImage(properties.NormalTexture, builder),
                ResolveTerrainImage(properties.AmbientOcclusionTexture, builder),
                ResolveTerrainImage(properties.EmissionTexture, builder),
                albedo?.Width ?? 0, albedo?.Height ?? 0);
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

    private void RetireTerrainResource(IDisposable resource)
    {
        int frames = Math.Max(1, _rhi is null ? _frameSets.Length : (int)_rhi.FramesInFlight);
        int current = _rhi is null ? _activeFrameSlot : (int)_rhi.CurrentFrameSlot;
        int slot = (current + frames - 1) % frames;
        if (!_retiredTerrainResources.TryGetValue(slot, out List<IDisposable>? retired))
            _retiredTerrainResources.Add(slot, retired = []);
        retired.Add(resource);
    }

    private void ReleaseTerrainResources(int slot)
    {
        if (!_retiredTerrainResources.Remove(slot, out List<IDisposable>? retired))
            return;
        foreach (IDisposable resource in retired) resource.Dispose();
    }

    private void RemoveTerrainChunks(TerrainState state)
    {
        if (state.Gpu is not null)
        {
            RetireTerrainResource(state.Gpu);
            state.Gpu = null;
        }
        foreach (TerrainChunk chunk in state.Chunks.Values)
        {
            _items.Remove(chunk.Item);
            _materials.Remove(chunk.Material);
            RetireTerrainResource(chunk.Material);
            foreach (ITexture texture in chunk.Textures) RetireTerrainResource(texture);
            foreach (TerrainMesh? mesh in chunk.Meshes)
                if (mesh is not null)
                {
                    if (mesh.Detail is not null) RetireTerrainResource(mesh.Detail);
                    RetireTerrainResource(mesh.Mesh);
                }
        }
        state.Chunks.Clear();
    }

    private void ClearTerrainMeshes()
    {
        if (_terrainStates.Count != 0 || _retiredTerrainResources.Count != 0)
            _rhi?.WaitIdle();
        foreach (TerrainState state in _terrainStates.Values)
            RemoveTerrainChunks(state);
        ClearTerrainFoliage();
        foreach (int slot in _retiredTerrainResources.Keys.ToArray())
            ReleaseTerrainResources(slot);
        _terrainStates.Clear();
        _terrainMaterialItems.Clear();
        _terrainImages.Clear();
        _terrainImageFailures.Clear();
    }
}
