using System.Collections;
using System.Text.Json;

namespace Engine.Scene;

public interface IScriptInstance
{
    Script Component { get; }
}

public static class ScriptReference
{
    public static bool IsSingle(Type type) => type == typeof(GameObject) || type == typeof(Transform)
        || typeof(Component).IsAssignableFrom(type) || typeof(IScriptInstance).IsAssignableFrom(type);

    private static Type? ElementType(Type type) => type.IsSZArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

    public static bool IsSupported(Type type) => IsSingle(type) || ElementType(type) is { } element && IsSingle(element);

    public static SceneReferenceKind Kind(Type type)
    {
        Type target = ElementType(type) ?? type;
        return target == typeof(GameObject) || target == typeof(Transform) ? SceneReferenceKind.Entity : SceneReferenceKind.Component;
    }

    public static Guid GetId(object? value) => value switch
    {
        GameObject gameObject => gameObject.Id,
        Transform transform => transform.Owner?.Id ?? Guid.Empty,
        Component component => component.Id,
        IScriptInstance behaviour => behaviour.Component?.Id ?? Guid.Empty,
        _ => Guid.Empty,
    };

    public static object? FromComponent(Component component, Type type)
    {
        if (type == typeof(GameObject))
            return component.Owner;
        if (type == typeof(Transform))
            return component.Transform;
        if (type.IsInstanceOfType(component))
            return component;
        return component is Script { Instance: { } instance } && type.IsInstanceOfType(instance) ? instance : null;
    }

    public static object? Resolve(Scene scene, Type type, Guid id)
    {
        if (id == Guid.Empty)
            return null;
        if (type == typeof(GameObject))
            return scene.FindById(id);
        if (type == typeof(Transform))
            return scene.FindById(id)?.Transform;
        return scene.FindComponentById(id) is { } component ? FromComponent(component, type) : null;
    }

    private static Guid? IdOrNull(object? value) => GetId(value) is var id && id != Guid.Empty ? id : null;

    internal static JsonElement Serialize(object? value) => value is IList list
        ? JsonSerializer.SerializeToElement(list.Cast<object?>().Select(IdOrNull).ToArray(), SceneSnapshotJsonContext.Default.NullableGuidArray)
        : JsonSerializer.SerializeToElement(IdOrNull(value), SceneSnapshotJsonContext.Default.NullableGuid);

    private static Guid ReadId(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object && (value.TryGetProperty("id", out var id) || value.TryGetProperty("Id", out id)))
            value = id;
        return value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out Guid parsed) ? parsed : Guid.Empty;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Array reference property types are declared by registered, rooted component and generated script metadata; their element array types are statically present in the AOT application.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "The only constructed collection is List<T> from a registered, rooted public property or field type; List<T> has a public parameterless constructor.")]
    internal static object? Deserialize(JsonElement value, Type type, Scene? scene)
    {
        if (scene is null || value.ValueKind == JsonValueKind.Null)
            return null;
        if (ElementType(type) is not { } element)
            return Resolve(scene, type, ReadId(value));
        if (value.ValueKind != JsonValueKind.Array)
            return null;
        IList result = type.IsArray ? Array.CreateInstance(element, value.GetArrayLength()) : (IList)Activator.CreateInstance(type)!;
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            object? target = Resolve(scene, element, ReadId(item));
            if (type.IsArray)
                result[index++] = target;
            else
                result.Add(target);
        }
        return result;
    }
}
