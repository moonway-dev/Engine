using Engine.Core;
using Engine.Mathematics;

namespace Engine.Scene;

public sealed class WorldPartition
{
    private readonly Dictionary<string, WorldPartitionChunk> _chunks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private Scene? _scene;
    private MainThreadDispatcher? _dispatcher;
    private int _maxConcurrentLoads = 2;

    public IReadOnlyCollection<WorldPartitionChunk> Chunks => _chunks.Values;
    public float LoadRadius { get; set; } = 256f;
    public float UnloadRadius { get; set; } = 320f;
    public int MaxConcurrentLoads
    {
        get => _maxConcurrentLoads;
        set => _maxConcurrentLoads = Math.Max(1, value);
    }

    public void Attach(Scene scene, MainThreadDispatcher dispatcher, ComponentRegistry? componentRegistry = null)
    {
        _scene = scene;
        _dispatcher = dispatcher;
    }

    public void Register(WorldPartitionChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        _chunks[chunk.Id] = chunk;
    }

    public bool Remove(string id)
    {
        if (!_chunks.Remove(id, out WorldPartitionChunk? chunk))
            return false;
        if (chunk.Loaded)
            UnloadChunk(chunk);
        return true;
    }

    public async Task UpdateAsync(Vector3 origin, IProgress<SceneLoadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (_scene is null || _dispatcher is null)
            throw new InvalidOperationException("World partition is not attached.");
        List<WorldPartitionChunk> desired = _chunks.Values
            .Where(chunk => chunk.DistanceSquared(origin) <= LoadRadius * LoadRadius)
            .ToList();
        foreach (WorldPartitionChunk chunk in _chunks.Values.ToArray())
            if (chunk.Loaded && chunk.DistanceSquared(origin) > UnloadRadius * UnloadRadius)
                UnloadChunk(chunk);
        List<Task> loads = [];
        foreach (WorldPartitionChunk chunk in desired)
        {
            if (chunk.Loaded || _pending.Contains(chunk.Id) || loads.Count >= MaxConcurrentLoads)
                continue;
            _pending.Add(chunk.Id);
            loads.Add(LoadChunkAsync(chunk, progress, cancellationToken));
        }
        if (loads.Count > 0)
            await Task.WhenAll(loads).ConfigureAwait(false);
    }

    public Task LoadChunkAsync(string id, IProgress<SceneLoadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!_chunks.TryGetValue(id, out WorldPartitionChunk? chunk))
            throw new KeyNotFoundException(id);
        if (chunk.Loaded)
            return Task.CompletedTask;
        if (!_pending.Add(id))
            return Task.CompletedTask;
        return LoadChunkAsync(chunk, progress, cancellationToken);
    }

    public void UnloadChunk(string id)
    {
        if (_chunks.TryGetValue(id, out WorldPartitionChunk? chunk))
            UnloadChunk(chunk);
    }

    private async Task LoadChunkAsync(WorldPartitionChunk chunk, IProgress<SceneLoadProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SceneLoadProgress(0.1f, $"reading chunk {chunk.Id}", 0, 1));
            string json = await Task.Run(() => VirtualFileSystem.ReadAllText(chunk.Path), cancellationToken).ConfigureAwait(false);
            SceneSnapshot snapshot = await Task.Run(() => SceneSnapshot.Parse(json), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            TaskCompletionSource<SceneSnapshotRestoreResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatcher!.Post(() =>
            {
                try
                {
                    SceneSnapshotRestoreResult result = snapshot.RestoreInto(_scene!, CloneIdPolicy.GenerateNewIds);
                    completion.TrySetResult(result);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            });
            SceneSnapshotRestoreResult restored = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            chunk.Roots = restored.RootObjects.ToArray();
            chunk.Loaded = true;
            progress?.Report(new SceneLoadProgress(1f, $"chunk {chunk.Id} ready", 1, 1));
        }
        finally
        {
            _pending.Remove(chunk.Id);
        }
    }

    private void UnloadChunk(WorldPartitionChunk chunk)
    {
        if (!chunk.Loaded)
            return;
        if (_scene is not null)
            foreach (GameObject root in chunk.Roots.ToArray())
                _scene.Remove(root);
        chunk.Roots = [];
        chunk.Loaded = false;
    }
}

public sealed class WorldPartitionChunk
{
    public required string Id { get; init; }
    public required string Path { get; init; }
    public Vector3 Center { get; init; }
    public Vector3 Extents { get; init; } = Vector3.One;
    public bool Loaded { get; internal set; }
    public IReadOnlyList<GameObject> Roots { get; internal set; } = [];

    internal float DistanceSquared(Vector3 point)
    {
        Vector3 delta = point - Center;
        Vector3 outside = new(
            MathF.Max(MathF.Abs(delta.X) - Extents.X, 0f),
            MathF.Max(MathF.Abs(delta.Y) - Extents.Y, 0f),
            MathF.Max(MathF.Abs(delta.Z) - Extents.Z, 0f));
        return outside.LengthSquared;
    }
}
