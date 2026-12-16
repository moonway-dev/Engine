namespace Engine.Scene;

public readonly record struct SceneLoadProgress(float Value, string Stage, int Resolved, int Total);

public sealed class SceneLoadingState
{
    private readonly object _sync = new();
    private bool _isLoading;
    private SceneLoadProgress _progress;
    public bool IsLoading { get { lock (_sync) return _isLoading; } }
    public SceneLoadProgress Progress { get { lock (_sync) return _progress; } }
    public void Begin() { lock (_sync) { _isLoading = true; _progress = new(0f, "starting", 0, 0); } }
    public void Report(SceneLoadProgress progress) { lock (_sync) _progress = progress; }
    public void End() { lock (_sync) _isLoading = false; }
}

public interface ISceneAssetSource
{
    void BeginSceneAssets(Scene scene);

    int TotalAssets { get; }

    int ResolvedAssets { get; }

    int PendingAssets { get; }

    void PumpSceneAssets();

    string Stage => "loading assets";

    float PreparationProgress => TotalAssets > 0 ? (float)ResolvedAssets / TotalAssets : 1f;

    void EndSceneAssets(bool completed) { }
}
