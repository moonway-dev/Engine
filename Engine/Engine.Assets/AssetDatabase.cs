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
    Height,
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
    private readonly Dictionary<(string Path, string Part, bool Skinned), ClusterState> _clusterBuilds = [];
    private readonly Dictionary<Mesh, ClusterState> _clusterStatesByMesh = [];
    private readonly Dictionary<Mesh, SimplifiedMesh> _clusterProxies = [];
    private readonly Dictionary<Mesh, Mesh> _proxyMeshes = [];
    private readonly SemaphoreSlim _clusterGate = new(1, 1);

    public MeshClusterOptions ClusterOptions { get; set; } = MeshClusterOptions.FromSettings(VirtualizedGeometrySettings.Default);
    public int ClusterUploadBudget { get; set; } = 2;
    public float ClusterUploadBudgetMs { get; set; } = 2f;
    public int GeneratingClusterBuilds => _clusterBuilds.Values.Count(state => state.Build is not null);
    public int PendingClusterUploads => _clusterBuilds.Values.Count(state => state.Result is not null && !state.Uploaded && !state.Failed);
    public int UploadedClusterSets { get; private set; }
    public int EvictedClusterSets { get; private set; }
    public long StreamingPoolBytes { get; private set; } = 512L * 1024 * 1024;
    private readonly List<(Mesh Mesh, long Stamp)> _clusterResidency = [];
    private long _clusterResidencyClock;
    private const long HotFrames = 120;

    public void ApplyVirtualizedGeometrySettings(VirtualizedGeometrySettings settings)
    {
        ClusterOptions = MeshClusterOptions.FromSettings(settings);
        ClusterUploadBudgetMs = settings.UploadBudgetMs;
        SetStreamingPool((long)settings.StreamingPoolSizeMiB * 1024 * 1024);
    }

    public void SetStreamingPool(long bytes)
    {
        StreamingPoolBytes = Math.Max(0L, bytes);
    }

    private void TrackClusterResidency(Mesh mesh)
    {
        mesh.ClusterStamp = ++_clusterResidencyClock;
        _clusterResidency.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
        _clusterResidency.Add((mesh, mesh.ClusterStamp));
    }

    public int EvictClustersToFitPool()
    {
        if (_clusterResidency.Count < 2)
            return 0;
        int evicted = 0;
        long residentBytes = ResidentClusterBytes;
        long softLimit = _clusterResidencyClock - HotFrames;
        while (residentBytes > StreamingPoolBytes && _clusterResidency.Count > 1)
        {
            int oldest = -1;
            for (int index = 0; index < _clusterResidency.Count; index++)
            {
                if (_clusterResidency[index].Stamp > softLimit)
                    continue;
                if (oldest < 0 || _clusterResidency[index].Stamp < _clusterResidency[oldest].Stamp)
                    oldest = index;
            }
            if (oldest < 0)
            {
                if (residentBytes <= StreamingPoolBytes * 2)
                    break;
                for (int index = 1; index < _clusterResidency.Count; index++)
                {
                    if (oldest < 0 || _clusterResidency[index].Stamp < _clusterResidency[oldest].Stamp)
                        oldest = index;
                }
                oldest = Math.Max(0, oldest);
            }
            Mesh victim = _clusterResidency[oldest].Mesh;
            _clusterResidency.RemoveAt(oldest);
            if (victim.Clusters is null)
                continue;
            residentBytes -= victim.Clusters.ResidentBytes;
            victim.SetClusters(null);
            victim.ClusterStamp = 0;
            EvictedClusterSets++;
            evicted++;
        }
        return evicted;
    }

    public bool TryRestoreClusters(Mesh mesh)
    {
        if (mesh is null || mesh.Clusters is not null)
            return false;
        if (!_clusterStatesByMesh.TryGetValue(mesh, out ClusterState? state) || state.Result is not { Clusters.IsEmpty: false } result)
            return false;
        mesh.SetClusters(MeshClusters.Create(_device, result.Clusters));
        TrackClusterResidency(mesh);
        UploadedClusterSets++;
        return mesh.Clusters is not null;
    }
    public int ClusterSetCount => _clusterBuilds.Values.Count(state => state.Mesh is { } mesh
        && (mesh.HasVirtualizedGeometry || CanBuildClusters(mesh, state.Options)));
    public double LastClusterBuildMilliseconds { get; private set; }
    public double LastClusterUploadMilliseconds { get; private set; }
    public bool LastClusterCacheHit { get; private set; }
    public int ClusterCacheHits { get; private set; }
    public int ClusterCacheMisses { get; private set; }

    public long ResidentClusterBytes
    {
        get
        {
            long bytes = 0;
            foreach (Mesh mesh in _meshes.Values)
                bytes += mesh.Clusters?.ResidentBytes ?? 0;
            foreach (Mesh mesh in _partMeshes.Values)
                bytes += mesh.Clusters?.ResidentBytes ?? 0;
            foreach (Mesh mesh in _skinnedMeshes.Values)
                bytes += mesh.Clusters?.ResidentBytes ?? 0;
            foreach (Mesh mesh in _skinnedPartMeshes.Values)
                bytes += mesh.Clusters?.ResidentBytes ?? 0;
            return bytes;
        }
    }

    private sealed class ClusterState
    {
        public required string Path { get; init; }
        public required string PartId { get; init; }
        public required MeshClusterOptions Options { get; set; }
        public required ModelData Model { get; init; }
        public bool Skinned { get; init; }
        public Mesh? Mesh { get; set; }
        public Task<MeshClusterBuildResult>? Build { get; set; }
        public MeshClusterBuildResult? Result { get; set; }
        public bool Uploaded { get; set; }
        public bool Failed { get; set; }
    }

    public SimplifiedMesh? GetClusterProxy(Mesh mesh) =>
        mesh is not null && _clusterProxies.TryGetValue(mesh, out SimplifiedMesh? proxy) ? proxy : null;

    public Mesh? GetClusterProxyMesh(Mesh mesh)
    {
        if (mesh is null || mesh.IsSkinned)
            return null;
        if (_proxyMeshes.TryGetValue(mesh, out Mesh? cached))
            return cached;
        if (!_clusterProxies.TryGetValue(mesh, out SimplifiedMesh? proxy) || proxy.Indices.Length < 3)
            return null;
        try
        {
            Mesh proxyMesh = new(_device, proxy.Vertices, proxy.Indices, mesh.DebugName + " (proxy)");
            _proxyMeshes[mesh] = proxyMesh;
            return proxyMesh;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Diagnostic?.Invoke($"Cluster proxy '{mesh.DebugName}': {exception.Message}");
            return null;
        }
    }

    private void BeginClusterBuild(string path, string partId, ModelData model, Mesh mesh, bool skinned = false)
    {
        if (mesh.IndexCount < 3)
            return;
        (string Path, string Part, bool Skinned) key = (path, partId, skinned);
        if (_clusterBuilds.TryGetValue(key, out ClusterState? existing))
        {
            if (existing.Mesh is { } previous)
                _clusterStatesByMesh.Remove(previous);
            existing.Mesh = mesh;
            _clusterStatesByMesh[mesh] = existing;
            return;
        }
        ClusterState state = new()
        {
            Path = path,
            PartId = partId,
            Options = ClusterOptions,
            Model = model,
            Skinned = skinned,
            Mesh = mesh,
        };
        _clusterBuilds[key] = state;
        _clusterStatesByMesh[mesh] = state;
        if (CanBuildClusters(mesh, state.Options))
            StartClusterBuild(state);
    }

    private static bool CanBuildClusters(Mesh mesh, MeshClusterOptions options) =>
        options.DicingSubdivisions > 1
        || mesh.IndexCount / 3 > Math.Max(options.MinimumTrianglesPerGroup, options.TrianglesPerCluster);

    private void StartClusterBuild(ClusterState state)
    {
        CancellationToken token = _importCancellation.Token;
        string sourcePath = state.Path;
        string partId = state.PartId;
        ModelData model = state.Model;
        bool skinned = state.Skinned;
        MeshClusterOptions options = state.Options;
        state.Build = Task.Run(() =>
        {
            _clusterGate.Wait(token);
            try
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                bool cacheable = !PrimitiveMeshAssets.IsEngineKey(sourcePath);
                MeshClusterBuildResult? result = cacheable
                    ? MeshClusterCache.TryLoad(sourcePath, partId, options, ModelCacheDirectory, token, skinned)
                    : null;
                bool cacheHit = result is not null;
                if (result is null)
                {
                    (Vertex[] vertices, uint[] indices) = model.ExtractPart(partId);
                    SkinWeights? partSkin = skinned ? model.ExtractPartSkin(partId) : null;
                    result = MeshClusterBuilder.Build(vertices, indices, options, token, partSkin);
                    if (cacheable && !result.Clusters.IsEmpty)
                        MeshClusterCache.Save(sourcePath, partId, options, ModelCacheDirectory, result, token, skinned);
                }
                double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                LastClusterBuildMilliseconds = milliseconds;
                LastClusterCacheHit = cacheHit;
                if (cacheHit)
                    ClusterCacheHits++;
                else
                    ClusterCacheMisses++;
                System.Diagnostics.Trace.WriteLine(
                    $"Cluster DAG {sourcePath}#{partId}: {milliseconds:F1} ms; clusters {result.Clusters.ClusterCount}; levels {result.Clusters.Levels}; cache {cacheHit}");
                return result;
            }
            finally
            {
                _clusterGate.Release();
            }
        }, token);
    }

    public void PumpClusterUploads()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_clusterBuilds.Count == 0)
            return;
        int budget = Math.Max(1, ClusterUploadBudget);
        int uploaded = 0;
        bool deviceIdle = false;
        long uploadStart = System.Diagnostics.Stopwatch.GetTimestamp();
        float uploadBudgetMs = float.IsFinite(ClusterUploadBudgetMs) && ClusterUploadBudgetMs > 0f ? ClusterUploadBudgetMs : 0f;
        foreach (ClusterState state in _clusterBuilds.Values)
        {
            if (state.Options != ClusterOptions && (state.Build is null || state.Build.IsCompleted))
            {
                if (state.Build is { IsFaulted: true } previous)
                    _ = previous.Exception;
                state.Options = ClusterOptions;
                state.Result = null;
                state.Uploaded = false;
                state.Failed = false;
                if (state.Mesh is { } source)
                {
                    if (CanBuildClusters(source, state.Options))
                        StartClusterBuild(state);
                    else if (source.HasVirtualizedGeometry || _clusterProxies.ContainsKey(source))
                        state.Result = new MeshClusterBuildResult(MeshClusterData.Empty(), null);
                }
                continue;
            }
            if (state.Build is { } build)
            {
                if (!build.IsCompleted)
                    continue;
                state.Build = null;
                try
                {
                    state.Result = build.GetAwaiter().GetResult();
                }
                catch (SimplifyMemoryBudgetException exception)
                {
                    state.Failed = true;
                    Diagnostic?.Invoke($"Cluster DAG '{state.Path}#{state.PartId}': {exception.Message}");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    state.Failed = true;
                    Diagnostic?.Invoke($"Cluster DAG '{state.Path}#{state.PartId}': {exception.Message}");
                }
            }
            if (state.Result is null || state.Uploaded || state.Failed)
                continue;
            if (uploaded > 0 && uploadBudgetMs > 0f
                && System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds >= uploadBudgetMs)
                break;
            Mesh? mesh = state.Mesh;
            if (mesh is null)
            {
                state.Failed = true;
                continue;
            }
            try
            {
                MeshClusters? clusters = MeshClusters.Create(_device, state.Result.Clusters);
                if (!deviceIdle && (mesh.Clusters is not null || _proxyMeshes.ContainsKey(mesh)))
                {
                    _device.WaitIdle();
                    deviceIdle = true;
                }
                mesh.SetClusters(clusters);
                if (clusters is not null)
                    TrackClusterResidency(mesh);
                else
                    _clusterResidency.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
                if (_proxyMeshes.Remove(mesh, out Mesh? previousProxy))
                    previousProxy.Dispose();
                if (state.Result.Proxy is { } proxy)
                    _clusterProxies[mesh] = proxy;
                else
                    _clusterProxies.Remove(mesh);
                state.Uploaded = true;
                UploadedClusterSets++;
                uploaded++;
                LastClusterUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or NotSupportedException)
            {
                state.Failed = true;
                Diagnostic?.Invoke($"Cluster upload '{state.Path}#{state.PartId}': {exception.Message}");
            }
            if (uploaded >= budget)
                break;
        }
        EvictClustersToFitPool();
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
        BeginClusterBuild(path, string.Empty, data, mesh);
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
            BeginClusterBuild(path, partId, model, mesh);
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
                BeginClusterBuild(path, partId, model, mesh, skinned: true);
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

    public bool IsPhysicsMeshPending(GameObject gameObject)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gameObject);
        if (gameObject.GetComponent<MeshRenderer>() is not { } renderer || string.IsNullOrWhiteSpace(renderer.ResourceKey))
            return false;
        return _meshImports.ContainsKey(NormalizeMeshPath(renderer.ResourceKey));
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
        byte[][] mipmaps = TextureMipmaps.Create(image.Pixels, image.Width, image.Height,
            semantic is TextureSemantic.Albedo or TextureSemantic.Emission);
        ITexture texture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(image.Width, image.Height),
            Format = GetTextureFormat(semantic),
            MipLevels = (uint)mipmaps.Length,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
        try
        {
            TextureSubresourceData[] subresources = new TextureSubresourceData[mipmaps.Length];
            for (int mip = 0; mip < mipmaps.Length; mip++)
                subresources[mip] = new TextureSubresourceData { MipLevel = (uint)mip, ArrayLayer = 0, Data = mipmaps[mip] };
            _device.UploadTextureSubresources(texture, subresources);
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
        TextureSemantic.Metallic or TextureSemantic.Roughness or TextureSemantic.Normal
            or TextureSemantic.AmbientOcclusion or TextureSemantic.Height => TextureFormat.R8G8B8A8UNorm,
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
            Task[] clusterBuilds = _clusterBuilds.Values
                .Select(state => state.Build)
                .Where(build => build is not null)
                .Select(build => (Task)build!)
                .ToArray();
            Task.WhenAll(clusterBuilds).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        _clusterBuilds.Clear();
        _clusterStatesByMesh.Clear();
        _clusterProxies.Clear();
        foreach (Mesh proxy in _proxyMeshes.Values)
            proxy.Dispose();
        _proxyMeshes.Clear();
        _clusterGate.Dispose();
        _importCancellation.Dispose();
        _importGate.Dispose();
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
