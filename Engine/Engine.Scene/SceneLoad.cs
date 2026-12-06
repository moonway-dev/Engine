namespace Engine.Scene;

public readonly record struct SceneLoadProgress(float Value, string Stage, int Resolved, int Total);

public interface ISceneAssetSource
{
    void BeginSceneAssets(Scene scene);

    int TotalAssets { get; }

    int ResolvedAssets { get; }

    int PendingAssets { get; }

    void PumpSceneAssets();
}
