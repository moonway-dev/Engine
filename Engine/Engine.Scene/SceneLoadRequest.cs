namespace Engine.Scene;

public sealed record SceneLoadRequest(string Path, Action<Scene>? Prepare = null, Action? Completed = null, Action<string>? Failed = null);
