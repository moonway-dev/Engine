using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Security.Cryptography;
using Engine.Animation;
using Engine.Scene;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Rendering;

namespace Engine.Assets;

public enum TextureSemantic
{
    Albedo,
    Metallic,
    Roughness,
    Normal,
    AmbientOcclusion,
    Emission,
}

public sealed class AssetDatabase : IDisposable
{
    private readonly IDevice _device;
    private readonly string _rootDirectory;
    private readonly Dictionary<string, Mesh> _meshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<MeshImportResult>> _meshImports = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedMeshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _importCancellation = new();
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private readonly Dictionary<(string Path, string Part), LodChainState> _lodChains = [];
    private readonly SemaphoreSlim _lodGate = new(1, 1);

    public int PendingMeshImports => _meshImports.Count;
    public double LastMeshUploadMilliseconds { get; private set; }
    public double LastMeshImportMilliseconds { get; private set; }
    public bool LastMeshCacheHit { get; private set; }
    private sealed record MeshImportResult(ModelData Model, double Milliseconds, bool CacheHit);
    private string ModelCacheDirectory => Path.Combine(_rootDirectory, "Cache", "Models");
    private readonly Dictionary<string, ModelData> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PhysicsMeshData> _collisionMeshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PhysicsMeshData?> _objectCollisionMeshes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Path, string Part), Mesh> _partMeshes = [];
    private readonly Dictionary<string, IReadOnlyList<AssetReference>> _modelMaterials = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<AssetReference>> _modelClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mesh> _skinnedMeshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Path, string Part), Mesh> _skinnedPartMeshes = [];
    private readonly Dictionary<string, Skeleton?> _modelSkeletons = new(StringComparer.OrdinalIgnoreCase);

    public MeshLodChainOptions LodOptions { get; set; } = new();
    public int LodUploadBudget { get; set; } = 2;

    public float LodUploadBudgetMs { get; set; } = 2f;
    public int PendingLodUploads => _lodChains.Values.Sum(state => state.Pending.Count);
    public int GeneratingLodChains => _lodChains.Values.Count(state => state.Generation is not null);
    public int UploadedLodLevels { get; private set; }

    public double LastLodUploadMilliseconds { get; private set; }
    public double LastLodGenerationMilliseconds { get; private set; }
    public bool LastLodCacheHit { get; private set; }
    public int LodChainCount => _lodChains.Count;

    private sealed class LodChainState
    {
        public required string Path { get; init; }
        public required string PartId { get; init; }
        public required MeshLodChainOptions Options { get; init; }
        public bool Skinned { get; init; }
        public Mesh? Mesh { get; set; }
        public Task<IReadOnlyList<MeshLodData>>? Generation { get; set; }
        public bool Failed { get; set; }
        public Queue<MeshLodData> Pending { get; } = new();
        public bool HasUploadedLevels { get; set; }
    }

    private void BeginLodChain(string path, string partId, ModelData model, Mesh mesh, bool skinned = false)
    {
        if (mesh.IndexCount / 3 <= Math.Max(LodOptions.MinTriangles, 4))
            return;
        (string Path, string Part) key = (path, partId);
        if (_lodChains.TryGetValue(key, out LodChainState? existing))
        {
            existing.Mesh = mesh;
            return;
        }
        LodChainState state = new()
        {
            Path = path,
            PartId = partId,
            Options = LodOptions,
            Skinned = skinned,
            Mesh = mesh,
        };
        _lodChains[key] = state;
        CancellationToken token = _importCancellation.Token;
        string sourcePath = path;
        state.Generation = Task.Run(async () =>
        {
            await _lodGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                bool cacheable = !PrimitiveMeshAssets.IsEngineKey(sourcePath);
                IReadOnlyList<MeshLodData>? chain = cacheable
                    ? MeshLodChainCache.TryLoad(sourcePath, partId, state.Options, ModelCacheDirectory, token, skinned)
                    : null;
                bool cacheHit = chain is not null;
                if (chain is null)
                {
                    (Vertex[] vertices, uint[] indices) = model.ExtractPart(partId);
                    SkinWeights? partSkin = skinned ? model.ExtractPartSkin(partId) : null;
                    chain = MeshLodChainGenerator.Generate(vertices, indices, state.Options, token, partSkin);
                    if (cacheable && chain.Count > 0)
                        MeshLodChainCache.Save(sourcePath, partId, state.Options, ModelCacheDirectory, chain, token, skinned);
                }
                double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                LastLodGenerationMilliseconds = milliseconds;
                LastLodCacheHit = cacheHit;
                System.Diagnostics.Trace.WriteLine($"LOD chain {sourcePath}#{partId}: {milliseconds:F1} ms; levels {chain.Count}; cache {cacheHit}");
                return chain;
            }
            finally
            {
                _lodGate.Release();
            }
        }, token);
    }

    public void PumpLodUploads()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_lodChains.Count == 0)
            return;
        int budget = Math.Max(1, LodUploadBudget);
        int uploaded = 0;
        long uploadStart = System.Diagnostics.Stopwatch.GetTimestamp();
        float uploadBudgetMs = float.IsFinite(LodUploadBudgetMs) && LodUploadBudgetMs > 0f ? LodUploadBudgetMs : 0f;
        foreach (LodChainState state in _lodChains.Values)
        {
            if (state.Generation is { } generation)
            {
                if (!generation.IsCompleted)
                    continue;
                state.Generation = null;
                try
                {
                    IReadOnlyList<MeshLodData> chain = generation.GetAwaiter().GetResult();
                    if (state.HasUploadedLevels && chain.Count > 0)
                    {
                        state.Failed = true;
                        Diagnostic?.Invoke($"LOD chain '{state.Path}#{state.PartId}': received a replacement chain after upload started.");
                        continue;
                    }
                    foreach (MeshLodData entry in chain)
                        state.Pending.Enqueue(entry);
                }
                catch (MeshLodMemoryBudgetException exception)
                {
                    state.Failed = true;
                    Diagnostic?.Invoke($"LOD chain '{state.Path}#{state.PartId}': {exception.Message} Source: {exception.EstimatedBytes / (1024.0 * 1024.0):F0} MiB estimated, {exception.MemoryBudget / (1024.0 * 1024.0):F0} MiB budget.");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    state.Failed = true;
                    Diagnostic?.Invoke($"LOD chain '{state.Path}#{state.PartId}': {exception.Message}");
                }
            }
            if (state.Mesh is null || state.Failed)
                continue;
            while (uploaded < budget && state.Pending.Count > 0)
            {
                if (uploaded > 0 && uploadBudgetMs > 0f
                    && System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds >= uploadBudgetMs)
                    break;
                MeshLodData entry = state.Pending.Dequeue();
                try
                {
                    state.Mesh.AddLod(entry.Vertices, entry.Indices, entry.Skin, entry.Error);
                    state.HasUploadedLevels = true;
                    uploaded++;
                    UploadedLodLevels++;
                    LastLodUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds;
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                {
                    state.Failed = true;
                    Diagnostic?.Invoke($"LOD upload '{state.Path}#{state.PartId}': {exception.Message}");
                    break;
                }
            }
            if (uploaded >= budget)
                break;
        }
    }
    private readonly Dictionary<(string Path, TextureSemantic Semantic), ITexture> _textures = [];
    private readonly Dictionary<string, TextureFileState> _textureFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _textureRefreshQueue = [];
    private int _textureRefreshBudget = 16;

    private readonly record struct FileStamp(bool Exists, long Length, DateTime LastWriteTimeUtc);

    private sealed class TextureFileState(FileStamp stamp, string hash)
    {
        public FileStamp Stamp { get; set; } = stamp;
        public string Hash { get; set; } = hash;
    }

    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    public int TextureRefreshBudget
    {
        get => _textureRefreshBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _textureRefreshBudget = value;
        }
    }
    private readonly Dictionary<string, long> _textureRevisions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ITexture> _retiredTextures = [];
    private DateTime _nextRefresh;
    private long _textureRevision;
    private bool _disposed;

    public AssetCatalog Catalog { get; }
    public MaterialAssetStore Materials { get; }
    public AnimationClipAssetStore Clips { get; }
    public AnimationLibraryAssetStore Libraries { get; }
    public event Action<string>? Diagnostic;

    public AssetDatabase(IDevice device, string rootDirectory)
    {
        _device = device;
        _rootDirectory = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(_rootDirectory))
            Directory.CreateDirectory(_rootDirectory);
        Catalog = new AssetCatalog(_rootDirectory);
        Materials = new MaterialAssetStore(Catalog);
        Materials.Diagnostic += message => Diagnostic?.Invoke(message);
        Clips = new AnimationClipAssetStore(Catalog);
        Clips.Diagnostic += message => Diagnostic?.Invoke(message);
        Libraries = new AnimationLibraryAssetStore(Catalog);
        Libraries.Diagnostic += message => Diagnostic?.Invoke(message);
    }

    public string ResolvePath(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        return Catalog.ResolvePath(new AssetReference(relativePath));
    }

    public void ReportDiagnostic(string message)
    {
        if (!string.IsNullOrEmpty(message))
            Diagnostic?.Invoke(message);
    }

    public Mesh LoadMesh(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string path = NormalizeMeshPath(relativePath);
        if (_meshes.TryGetValue(path, out Mesh? mesh))
            return mesh;
        if (!_models.TryGetValue(path, out ModelData? data))
        {
            data = ModelCache.Load(path, ModelCacheDirectory, out bool cacheHit);
            LastMeshCacheHit = cacheHit;
            _models[path] = data;
        }
        mesh = new Mesh(_device, data.Vertices, data.Indices, Path.GetFileNameWithoutExtension(path));
        _meshes[path] = mesh;
        BeginLodChain(path, string.Empty, data, mesh);
        return mesh;
    }

    public Mesh? RequestMesh(string relativePath) => RequestMesh(relativePath, string.Empty);

    public Mesh? RequestMesh(string relativePath, string partId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        string path = NormalizeMeshPath(relativePath);
        if (string.IsNullOrEmpty(partId) && _meshes.TryGetValue(path, out Mesh? cached))
            return cached;
        if (!string.IsNullOrEmpty(partId) && _partMeshes.TryGetValue((path, partId), out cached))
            return cached;
        ModelData? model = RequestModelAtPath(path, relativePath);
        if (model is null)
            return null;
        try
        {
            var data = model.ExtractPart(partId);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Mesh mesh = new(_device, data.Vertices, data.Indices, Path.GetFileNameWithoutExtension(path));
            LastMeshUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (string.IsNullOrEmpty(partId))
                _meshes.Add(path, mesh);
            else
                _partMeshes.Add((path, partId), mesh);
            BeginLodChain(path, partId, model, mesh);
            return mesh;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failedMeshes.Add(path);
            Diagnostic?.Invoke($"Mesh '{relativePath}': {exception.Message}");
            return null;
        }
    }

    public Mesh? RequestSkinnedMesh(string relativePath) => RequestSkinnedMesh(relativePath, string.Empty);

    public Mesh? RequestSkinnedMesh(string relativePath, string partId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        string path = NormalizeMeshPath(relativePath);
        partId = NormalizeSkinnedPartId(partId);
        if (string.IsNullOrEmpty(partId) && _skinnedMeshes.TryGetValue(path, out Mesh? cached))
            return cached;
        if (!string.IsNullOrEmpty(partId) && _skinnedPartMeshes.TryGetValue((path, partId), out cached))
            return cached;
        ModelData? model = RequestModelAtPath(path, relativePath);
        if (model is null)
            return null;
        try
        {
            var data = model.ExtractPart(partId, out int[] sourceIndices);
            SkinnedVertexSource[]? skinningSource = null;
            if (model.Skin is { } skin && skin.VertexCount > 0)
                skinningSource = Mesh.PackSkinningSource(data.Vertices, skin, sourceIndices);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Mesh mesh = new(_device, data.Vertices, data.Indices, skinningSource, Path.GetFileNameWithoutExtension(path));
            LastMeshUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (string.IsNullOrEmpty(partId))
                _skinnedMeshes.Add(path, mesh);
            else
                _skinnedPartMeshes.Add((path, partId), mesh);
            if (skinningSource is not null)
                BeginLodChain(path, partId, model, mesh, skinned: true);
            return mesh;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failedMeshes.Add(path);
            Diagnostic?.Invoke($"Skinned mesh '{relativePath}': {exception.Message}");
            return null;
        }
    }

    public Skeleton? GetModelSkeleton(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        string path = NormalizeMeshPath(relativePath);
        if (_modelSkeletons.TryGetValue(path, out Skeleton? cached))
            return cached;
        ModelData? model = RequestModelAtPath(path, relativePath);
        if (model is null)
            return null;
        _modelSkeletons[path] = model.Skeleton;
        return model.Skeleton;
    }

    public AnimationClip? GetModelClip(string relativePath, string clipName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        ModelData? model = RequestModelAtPath(NormalizeMeshPath(relativePath), relativePath);
        if (model is null || model.Clips.Length == 0)
            return null;
        if (string.IsNullOrEmpty(clipName))
            return model.Clips[0];
        foreach (AnimationClip clip in model.Clips)
        {
            if (string.Equals(clip.Name, clipName, StringComparison.OrdinalIgnoreCase))
                return clip;
        }
        return null;
    }

    public IReadOnlyList<AssetReference> GetModelClips(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return [];
        string path = NormalizeMeshPath(relativePath);
        if ((_modelClips.TryGetValue(path, out IReadOnlyList<AssetReference>? cached) && cached.Count > 0) || _failedMeshes.Contains(path))
            return cached ?? [];
        ModelData? model = RequestModelAtPath(path, relativePath);
        if (model is null)
            return [];
        if (_modelClips.TryGetValue(path, out cached))
            return cached;
        IReadOnlyList<AssetReference> imported = ModelAnimationImporter.Import(path, model, _rootDirectory, Clips, Diagnostic);
        _modelClips[path] = imported;
        return imported;
    }

    public AnimationClip? GetClip(string key, string clipName)
    {
        if (!string.IsNullOrWhiteSpace(clipName) && clipName.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)
            && Clips.Exists(clipName))
        {
            Skeleton? skeleton = string.IsNullOrWhiteSpace(key) ? null : GetModelSkeleton(key);
            return Clips.ResolveClip(clipName, skeleton);
        }
        return GetModelClip(key, clipName);
    }

    public AnimationLibraryData? GetAnimationLibrary(string libraryPath, string modelKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(libraryPath))
            return null;
        AnimationLibraryAsset? asset = Libraries.Resolve(libraryPath);
        if (asset is null)
            return null;
        Skeleton? skeleton = string.IsNullOrWhiteSpace(modelKey) ? null : GetModelSkeleton(modelKey);
        AnimationLibrary library = new() { Name = asset.Name };
        foreach (AnimationClipEntry entry in asset.Clips)
        {
            if (!Clips.Exists(entry.Clip))
            {
                Diagnostic?.Invoke($"Animation library '{libraryPath}': clip '{entry.Name}' points at missing asset '{entry.Clip}'.");
                continue;
            }
            AnimationClip? clip = Clips.ResolveClip(entry.Clip, skeleton);
            if (clip is null)
                continue;
            library.AddAnimation(entry.Name, AnimationLibrary.FromClipAnimation(clip, skeleton));
        }
        List<AnimationLibraryLayerData> layers = [];
        foreach (AnimationLibraryLayer layer in asset.Layers)
        {
            layers.Add(new AnimationLibraryLayerData
            {
                Name = layer.Name,
                Enabled = layer.Enabled,
                Weight = layer.Weight,
                BlendMode = layer.BlendMode,
                MaskJoints = layer.MaskJoints,
                Graph = layer.Graph,
            });
        }
        return new AnimationLibraryData { Library = library, Graph = asset.Graph, Layers = layers };
    }

    public ModelData? RequestModel(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        return RequestModelAtPath(NormalizeMeshPath(relativePath), relativePath);
    }

    public IReadOnlyList<AssetReference> GetModelMaterials(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath))
            return [];
        string path = NormalizeMeshPath(relativePath);
        if (_modelMaterials.TryGetValue(path, out IReadOnlyList<AssetReference>? cached))
            return cached;
        ModelData? model = RequestModelAtPath(path, relativePath);
        if (model is null)
            return [];
        IReadOnlyList<AssetReference> imported = ModelMaterialImporter.Import(path, model, _rootDirectory, Materials, Diagnostic);
        _modelMaterials[path] = imported;
        return imported;
    }

    private ModelData? RequestModelAtPath(string path, string relativePath)
    {
        if (_models.TryGetValue(path, out ModelData? model))
            return model;
        if (_failedMeshes.Contains(path))
            return null;
        if (!_meshImports.TryGetValue(path, out Task<MeshImportResult>? import))
        {
            CancellationToken token = _importCancellation.Token;
            import = Task.Run(async () =>
            {
                await _importGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    var data = ModelCache.Load(path, ModelCacheDirectory, out bool cacheHit, token);
                    double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    System.Diagnostics.Trace.WriteLine($"Model import {path}: {milliseconds:F1} ms; cache {cacheHit}");
                    return new MeshImportResult(data, milliseconds, cacheHit);
                }
                finally
                {
                    _importGate.Release();
                }
            }, token);
            _meshImports.Add(path, import);
            return null;
        }
        if (!import.IsCompleted)
            return null;
        _meshImports.Remove(path);
        try
        {
            MeshImportResult result = import.GetAwaiter().GetResult();
            ModelData data = result.Model;
            LastMeshImportMilliseconds = result.Milliseconds;
            LastMeshCacheHit = result.CacheHit;
            _models.Add(path, data);
            return data;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failedMeshes.Add(path);
            Diagnostic?.Invoke($"Mesh '{relativePath}': {exception.Message}");
            return null;
        }
    }

    public PhysicsMeshData? RequestPhysicsMesh(string key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(key))
            return null;
        string path = NormalizeMeshPath(key);
        if (_collisionMeshes.TryGetValue(path, out PhysicsMeshData? cached))
            return cached;
        ModelData? model = RequestModelAtPath(path, key);
        if (model is null)
            return null;
        Vector3[] positions = new Vector3[model.Vertices.Length];
        for (int i = 0; i < positions.Length; i++)
            positions[i] = model.Vertices[i].Position;
        PhysicsMeshData collision = new(positions, model.Indices);
        _collisionMeshes[path] = collision;
        return collision;
    }

    public PhysicsMeshData? RequestPhysicsMesh(GameObject gameObject)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.GetComponent<MeshRenderer>() is not { } renderer)
            return null;
        string key = renderer.ResourceKey;
        if (string.IsNullOrWhiteSpace(key))
            return null;

        string cacheKey = key;
        if (renderer.Parts.Count > 0)
        {
            System.Text.StringBuilder builder = new(cacheKey);
            foreach (MeshPart part in renderer.Parts)
                builder.Append('').Append(part.PartId);
            cacheKey = builder.ToString();
        }
        if (_objectCollisionMeshes.TryGetValue(cacheKey, out PhysicsMeshData? cached))
            return cached;

        string path = NormalizeMeshPath(key);
        ModelData? model = RequestModelAtPath(path, key);
        if (model is null)
            return null;

        Matrix4x4 ownerInverse = gameObject.Transform.WorldMatrix.Invert();
        List<Vector3> vertices = [];
        List<uint> indices = [];
        if (renderer.Parts.Count > 0)
        {
            foreach (MeshPart part in renderer.Parts)
            {
                if (string.IsNullOrEmpty(part.PartId))
                    continue;
                Matrix4x4 matrix = Matrix4x4.Identity;
                if (!part.MeshTransform.IsEmpty && part.MeshTransform.Resolve(gameObject.Scene) is { } target)
                    matrix = ownerInverse * target.Transform.WorldMatrix;
                var data = model.ExtractPart(part.PartId);
                Append(data.Vertices, data.Indices, matrix, vertices, indices);
            }
        }
        else
        {
            Matrix4x4 matrix = Matrix4x4.Identity;
            if (!renderer.MeshTransform.IsEmpty && renderer.MeshTransform.Resolve(gameObject.Scene) is { } target)
                matrix = ownerInverse * target.Transform.WorldMatrix;
            Append(model.Vertices, model.Indices, matrix, vertices, indices);
        }
        if (indices.Count < 3 || vertices.Count < 3)
            return null;
        PhysicsMeshData collision = new([.. vertices], [.. indices]);
        _objectCollisionMeshes[cacheKey] = collision;
        return collision;
    }

    private static void Append(
        ReadOnlySpan<Vertex> source,
        ReadOnlySpan<uint> sourceIndices,
        in Matrix4x4 matrix,
        List<Vector3> vertices,
        List<uint> indices)
    {
        uint offset = checked((uint)vertices.Count);
        foreach (Vertex vertex in source)
            vertices.Add(Vector3.TransformPoint(vertex.Position, matrix));
        foreach (uint index in sourceIndices)
            indices.Add(checked(index + offset));
    }

    public bool IsMeshImportFailed(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return !string.IsNullOrWhiteSpace(relativePath) && _failedMeshes.Contains(NormalizeMeshPath(relativePath));
    }

    public bool RetryMeshImport(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return !string.IsNullOrWhiteSpace(relativePath) && _failedMeshes.Remove(NormalizeMeshPath(relativePath));
    }

    public string ResolvePath(AssetReference reference) => ResolvePath(reference.Key);
    public Mesh LoadMesh(AssetReference reference) => LoadMesh(reference.Key);
    public ITexture LoadTexture(AssetReference reference) => LoadTexture(reference.Key);
    public ITexture LoadTexture(AssetReference reference, TextureSemantic semantic) => LoadTexture(reference.Key, semantic);
    public ITexture LoadTexture(string relativePath) => LoadTexture(relativePath, TextureSemantic.Albedo);

    public long GetTextureRevision(AssetReference reference)
    {
        Refresh();
        string path = Catalog.ResolvePathForLookup(reference);
        return _textureRevisions.GetValueOrDefault(path);
    }

    public long GetTextureRevision(string reference) => GetTextureRevision(new AssetReference(reference));

    public void Refresh() => Refresh(false);

    public bool HotReloadEnabled { get; set; } = true;

    public void Refresh(bool force)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!force && !HotReloadEnabled)
            return;
        DateTime now = DateTime.UtcNow;
        if (!force && now < _nextRefresh)
            return;
        Materials.Refresh();
        Clips.Refresh();
        Libraries.Refresh();
        int count = force ? _textureRefreshQueue.Count : Math.Min(TextureRefreshBudget, _textureRefreshQueue.Count);
        for (int i = 0; i < count; i++)
        {
            string path = _textureRefreshQueue.Dequeue();
            _textureRefreshQueue.Enqueue(path);
            TextureFileState state = _textureFiles[path];
            try
            {
                FileStamp stamp = GetFileStamp(path);
                if (!force && stamp == state.Stamp)
                    continue;
                state.Stamp = stamp;
                Catalog.Contain(path);
                string hash = HashTextureFile(path);
                if (hash == state.Hash)
                    continue;
                var keys = _textures.Keys.Where(key => key.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
                List<((string Path, TextureSemantic Semantic) Key, ITexture Texture)> replacements = [];
                try
                {
                    foreach (var key in keys)
                        replacements.Add((key, CreateTexture(path, key.Semantic)));
                    if (GetFileStamp(path) != stamp)
                    {
                        state.Stamp = default;
                        throw new IOException("Texture changed while refreshing.");
                    }
                }
                catch
                {
                    foreach (var replacement in replacements)
                        replacement.Texture.Dispose();
                    throw;
                }
                foreach (var replacement in replacements)
                {
                    _retiredTextures.Add(_textures[replacement.Key]);
                    _textures[replacement.Key] = replacement.Texture;
                }
                state.Hash = hash;
                _textureRevisions[path] = ++_textureRevision;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                Diagnostic?.Invoke($"Texture '{path}': {exception.Message}");
            }
        }
        _nextRefresh = DateTime.UtcNow + RefreshInterval;
    }

    public ITexture LoadTexture(string relativePath, TextureSemantic semantic)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Refresh();
        string path = NormalizeAssetPath(relativePath);
        (string Path, TextureSemantic Semantic) key = (path, semantic);
        if (_textures.TryGetValue(key, out ITexture? texture))
            return texture;
        FileStamp stamp = GetFileStamp(path);
        string hash = HashTextureFile(path);
        texture = CreateTexture(path, semantic);
        _textures[key] = texture;
        if (!_textureFiles.ContainsKey(path))
        {
            _textureFiles[path] = new TextureFileState(stamp, hash);
            _textureRefreshQueue.Enqueue(path);
        }
        _textureRevisions[path] = ++_textureRevision;
        return texture;
    }

    private ITexture CreateTexture(string path, TextureSemantic semantic)
    {
        ImageData image;
        try
        {
            image = ImageLoader.Load(path);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new InvalidDataException($"Cannot decode texture '{path}'.", exception);
        }
        ITexture texture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(image.Width, image.Height),
            Format = GetTextureFormat(semantic),
        });
        try
        {
            _device.UploadTextureData(texture, image.Pixels);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    public static TextureFormat GetTextureFormat(TextureSemantic semantic) => semantic switch
    {
        TextureSemantic.Albedo or TextureSemantic.Emission => TextureFormat.R8G8B8A8Srgb,
        TextureSemantic.Metallic or TextureSemantic.Roughness or TextureSemantic.Normal or TextureSemantic.AmbientOcclusion => TextureFormat.R8G8B8A8UNorm,
        _ => throw new ArgumentOutOfRangeException(nameof(semantic), semantic, null),
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _importCancellation.Cancel();
        try
        {
            Task.WhenAll(_meshImports.Values).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        _meshImports.Clear();
        try
        {
            Task[] lodGenerations = _lodChains.Values
                .Select(state => state.Generation)
                .Where(task => task is not null)
                .Select(task => (Task)task!)
                .ToArray();
            Task.WhenAll(lodGenerations).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        _lodChains.Clear();
        _importCancellation.Dispose();
        _importGate.Dispose();
        _lodGate.Dispose();
        foreach (Mesh mesh in _meshes.Values)
            mesh.Dispose();
        foreach (Mesh mesh in _partMeshes.Values)
            mesh.Dispose();
        _partMeshes.Clear();
        foreach (Mesh mesh in _skinnedMeshes.Values)
            mesh.Dispose();
        foreach (Mesh mesh in _skinnedPartMeshes.Values)
            mesh.Dispose();
        _skinnedMeshes.Clear();
        _skinnedPartMeshes.Clear();
        _modelSkeletons.Clear();
        _modelMaterials.Clear();
        _modelClips.Clear();
        _models.Clear();
        _collisionMeshes.Clear();
        _objectCollisionMeshes.Clear();
        foreach (ITexture texture in _textures.Values)
            texture.Dispose();
        foreach (ITexture texture in _retiredTextures)
            texture.Dispose();
        _retiredTextures.Clear();
        _meshes.Clear();
        _textures.Clear();
        _textureFiles.Clear();
        _textureRefreshQueue.Clear();
        _textureRevisions.Clear();
    }

    private static FileStamp GetFileStamp(string path)
    {
        (long Length, long LastWriteTicks)? stamp = Core.VirtualFileSystem.TryGetStamp(path);
        return stamp is { } value ? new FileStamp(true, value.Item1, new DateTime(value.Item2, DateTimeKind.Utc)) : default;
    }

    private static string HashTextureFile(string path)
    {
        using Stream stream = Core.VirtualFileSystem.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private string NormalizeMeshPath(string key)
    {
        string resolved = PrimitiveMeshAssets.ResolveAlias(_rootDirectory, key);
        return PrimitiveMeshAssets.IsEngineKey(resolved) ? resolved : NormalizeAssetPath(resolved);
    }

    private static string NormalizeSkinnedPartId(string partId)
    {
        if (string.IsNullOrEmpty(partId))
            return string.Empty;
        return partId.EndsWith(ModelPart.LocalSuffix, StringComparison.Ordinal)
            ? partId[..^ModelPart.LocalSuffix.Length]
            : partId;
    }

    private string NormalizeAssetPath(string relativePath)
    {
        return Catalog.ResolvePath(new AssetReference(relativePath));
    }
}
