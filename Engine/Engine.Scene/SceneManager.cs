namespace Engine.Scene;

public static class SceneManager
{
    public static Scene Load(string path) => SceneSerializer.Load(path);

    public static Scene Load(string path, ComponentRegistry componentRegistry) => SceneSerializer.Load(path, componentRegistry);

    public static Scene FromJson(string json) => SceneSerializer.FromJson(json);

    public static Scene FromJson(string json, ComponentRegistry componentRegistry) => SceneSerializer.FromJson(json, componentRegistry);
}
