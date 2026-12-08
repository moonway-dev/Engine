using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Scripting;

public static class Scene
{
    internal static Func<Engine.Scene.Scene?>? ActiveSceneProvider { get; set; }

    public static Engine.Scene.Scene? ActiveScene => ActiveSceneProvider?.Invoke();

    public static GameObject? CreateObject(string name) => ActiveScene?.CreateObject(name);

    public static IEnumerable<T> FindComponents<T>() where T : class =>
        ActiveScene?.AllComponents.OfType<T>() ?? Enumerable.Empty<T>();

    public static Func<GameObject, AssetReference, Vector3?, Quaternion?, GameObject?>? PrefabSpawner { get; set; }

    public static Func<string, GameObject?>? Finder { get; set; }

    public static Action<GameObject>? Destroyer { get; set; }

    public static GameObject? Spawn(GameObject context, AssetReference prefab, Vector3? position = null, Quaternion? rotation = null) =>
        PrefabSpawner?.Invoke(context, prefab, position, rotation);

    public static GameObject? Spawn(GameObject context, string prefabPath, Vector3? position = null, Quaternion? rotation = null) =>
        PrefabSpawner?.Invoke(context, new AssetReference(prefabPath), position, rotation);

    public static GameObject? Find(string name) => Finder?.Invoke(name);

    public static void Destroy(GameObject gameObject) => Destroyer?.Invoke(gameObject);

    public static void DontDestroyOnLoad(GameObject gameObject) => gameObject.DontDestroyOnLoad();

    public static bool LoadScene(string path) => ActiveScene?.LoadScene(path) ?? false;
}
