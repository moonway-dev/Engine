using Engine.Core;

namespace Engine.Scene;

public static class SceneManager
{
    public static Scene Load(string path) => SceneSerializer.Load(path);

    public static Scene Load(string path, ComponentRegistry componentRegistry) => SceneSerializer.Load(path, componentRegistry);

    public static Scene FromJson(string json) => SceneSerializer.FromJson(json);

    public static Scene FromJson(string json, ComponentRegistry componentRegistry) => SceneSerializer.FromJson(json, componentRegistry);

    public static Task<Scene> LoadAsync(
        string path,
        ISceneAssetSource assets,
        MainThreadDispatcher dispatcher,
        ILogger? log = null,
        IProgress<SceneLoadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        LoadAsync(path, assets, dispatcher, null, log, progress, cancellationToken);

    public static Task<Scene> LoadAsync(
        string path,
        ISceneAssetSource assets,
        MainThreadDispatcher dispatcher,
        ComponentRegistry? componentRegistry,
        ILogger? log = null,
        IProgress<SceneLoadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SceneLoadOperation.Start(path, assets, dispatcher, componentRegistry, log, progress, cancellationToken);
}
