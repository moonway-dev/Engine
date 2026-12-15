using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Scripting;

public static class Scene
{
    internal static Func<Engine.Scene.Scene?>? ActiveSceneProvider { get; set; }

    public static Engine.Scene.Scene? ActiveScene => ActiveSceneProvider?.Invoke();

    public static GameObject? CreateObject(string name) => ActiveScene?.CreateObject(name);

    public static T? FindComponent<T>(bool includeInactive = true) where T : class =>
        ActiveScene?.FindComponent<T>(includeInactive);

    public static IEnumerable<T> FindComponents<T>() where T : class => FindComponents<T>(includeInactive: true);

    public static IEnumerable<T> FindComponents<T>(bool includeInactive) where T : class =>
        ActiveScene?.FindComponents<T>(includeInactive) ?? Enumerable.Empty<T>();

    public static T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class =>
        ActiveScene?.FindFirstObjectByType<T>(includeInactive);

    public static T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class =>
        ActiveScene?.FindAnyObjectByType<T>(includeInactive);

    public static IEnumerable<T> FindObjectsByType<T>(bool includeInactive = false) where T : class =>
        ActiveScene?.FindObjectsByType<T>(includeInactive) ?? Enumerable.Empty<T>();

    public static GameObject? FindByName(string name, bool includeInactive = true) => ActiveScene?.FindByName(name, includeInactive);

    public static GameObject? FindByPath(string path, bool includeInactive = true) => ActiveScene?.FindByPath(path, includeInactive);

    public static GameObject? FindWithTag(string tag, bool includeInactive = false) => ActiveScene?.FindWithTag(tag, includeInactive);

    public static IEnumerable<GameObject> FindAllWithTag(string tag, bool includeInactive = false) =>
        ActiveScene?.FindAllWithTag(tag, includeInactive) ?? Enumerable.Empty<GameObject>();

    public static Func<GameObject, AssetReference, Vector3?, Quaternion?, GameObject?>? PrefabSpawner { get; set; }

    public static Func<string, GameObject?>? Finder { get; set; }

    public static Action<GameObject>? Destroyer { get; set; }

    public static GameObject? Spawn(GameObject context, AssetReference prefab, Vector3? position = null, Quaternion? rotation = null) =>
        PrefabSpawner?.Invoke(context, prefab, position, rotation);

    public static GameObject? Spawn(GameObject context, string prefabPath, Vector3? position = null, Quaternion? rotation = null) =>
        PrefabSpawner?.Invoke(context, new AssetReference(prefabPath), position, rotation);

    public static GameObject? Find(string name) => Finder is { } finder ? finder(name) : ActiveScene?.Find(name);

    public static void Destroy(GameObject gameObject) => Destroyer?.Invoke(gameObject);

    public static void DontDestroyOnLoad(GameObject gameObject) => gameObject.DontDestroyOnLoad();

    public static bool LoadScene(string path) => ActiveScene?.LoadScene(path) ?? false;
}
