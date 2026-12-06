using System.Diagnostics;
using Engine.Core;

namespace Engine.Scene;

internal sealed class SceneLoadOperation
{
    private const float ReadStart = 0.02f;
    private const float ParseEnd = 0.25f;
    private const float RestoreEnd = 0.4f;
    private const float AssetsEnd = 1f;
    private static readonly TimeSpan AssetTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(16);

    private readonly string _path;
    private readonly ISceneAssetSource _assets;
    private readonly MainThreadDispatcher _dispatcher;
    private readonly ComponentRegistry? _componentRegistry;
    private readonly ILogger? _log;
    private readonly IProgress<SceneLoadProgress>? _progress;
    private readonly CancellationToken _cancellationToken;
    private readonly TaskCompletionSource<Scene> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SceneSnapshot? _snapshot;
    private IReadOnlyList<SceneDiagnostic> _diagnostics = [];
    private Scene? _scene;
    private int _sourceVersion;
    private long _assetStart;

    private SceneLoadOperation(
        string path,
        ISceneAssetSource assets,
        MainThreadDispatcher dispatcher,
        ComponentRegistry? componentRegistry,
        ILogger? log,
        IProgress<SceneLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        _path = path;
        _assets = assets;
        _dispatcher = dispatcher;
        _componentRegistry = componentRegistry;
        _log = log;
        _progress = progress;
        _cancellationToken = cancellationToken;
    }

    public static Task<Scene> Start(
        string path,
        ISceneAssetSource assets,
        MainThreadDispatcher dispatcher,
        ComponentRegistry? componentRegistry,
        ILogger? log,
        IProgress<SceneLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(dispatcher);
        SceneLoadOperation operation = new(path, assets, dispatcher, componentRegistry, log, progress, cancellationToken);
        operation.Begin();
        return operation._completion.Task;
    }

    private void Begin()
    {
        if (_cancellationToken.IsCancellationRequested)
        {
            _completion.TrySetCanceled(_cancellationToken);
            return;
        }
        _ = Task.Run(ReadPhase);
    }

    private void ReadPhase()
    {
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }
        Report(ReadStart, "reading scene file");
        try
        {
            string json = VirtualFileSystem.ReadAllText(_path);
            _snapshot = SceneSerializer.ParseSnapshot(json, out _sourceVersion, out _diagnostics);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            Fail(exception);
            return;
        }
        Report(ParseEnd, "scene parsed");
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }
        _dispatcher.Post(RestorePhase);
    }

    private void RestorePhase()
    {
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }
        try
        {
            _scene = SceneSerializer.RestoreSnapshot(_snapshot!, _sourceVersion, _diagnostics, _componentRegistry);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fail(exception);
            return;
        }
        Report(RestoreEnd, "scene restored");
        BeginAssets();
    }

    private void BeginAssets()
    {
        try
        {
            _assets.BeginSceneAssets(_scene!);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _log?.Warning($"Scene assets of '{Path.GetFileName(_path)}' could not be requested: {exception.Message}");
            Complete();
            return;
        }
        _assetStart = Stopwatch.GetTimestamp();
        PumpAssets();
    }

    private void PumpAssets()
    {
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }
        try
        {
            _assets.PumpSceneAssets();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _log?.Warning($"Scene assets of '{Path.GetFileName(_path)}' failed to load: {exception.Message}");
            Complete();
            return;
        }
        if (_assets.PendingAssets <= 0)
        {
            Complete();
            return;
        }
        Report(AssetProgress(), "loading assets");
        if (Stopwatch.GetElapsedTime(_assetStart) >= AssetTimeout)
        {
            _log?.Warning($"Scene '{Path.GetFileName(_path)}' still waits for {_assets.PendingAssets} asset(s) after " +
                          $"{AssetTimeout.TotalSeconds:F0}s; the scene is presented with what is loaded.");
            Complete();
            return;
        }
        SchedulePump();
    }

    private async void SchedulePump()
    {
        try
        {
            await Task.Delay(PumpInterval, _cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Cancel();
            return;
        }
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }
        _dispatcher.Post(PumpAssets);
    }

    private float AssetProgress()
    {
        int total = _assets.TotalAssets;
        if (total <= 0)
            return RestoreEnd;
        float fraction = Math.Clamp((float)_assets.ResolvedAssets / total, 0f, 1f);
        return RestoreEnd + (AssetsEnd - RestoreEnd) * fraction;
    }

    private void Complete()
    {
        Report(AssetsEnd, "scene ready");
        _completion.TrySetResult(_scene!);
    }

    private void Fail(Exception exception)
    {
        _completion.TrySetException(exception);
    }

    private void Cancel()
    {
        _completion.TrySetCanceled(_cancellationToken);
    }

    private void Report(float value, string stage) =>
        _progress?.Report(new SceneLoadProgress(value, stage, _assets.ResolvedAssets, _assets.TotalAssets));
}
