using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Engine.Core;
using Engine.Mathematics;

namespace Engine.Scene;

public static class SceneSerializer
{
    private static readonly ConcurrentDictionary<Type, JsonTypeInfo> RegisteredJsonTypes = new();
    public const int CurrentVersion = 2;

    private static readonly HashSet<Type> SupportedPropertyTypes =
    [
        typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal), typeof(string), typeof(Guid),
        typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Quaternion), typeof(Color),
        typeof(EntityReference), typeof(ComponentReference), typeof(AssetReference),
        typeof(ShaderParameterValues), typeof(PostProcessStep),
    ];

    public static void RegisterSupportedType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)] Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        SupportedPropertyTypes.Add(type);
    }

    public static void RegisterJsonTypeInfo(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        RegisteredJsonTypes[typeInfo.Type] = typeInfo;
    }

    private static readonly JsonSerializerOptions? ReflectionJsonOptions =
        JsonSerializer.IsReflectionEnabledByDefault ? CreateReflectionJsonOptions() : null;

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when JSON reflection is enabled.")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used when JSON reflection is enabled.")]
    private static JsonSerializerOptions CreateReflectionJsonOptions() => new(SceneSnapshotJsonContext.Snapshot.Options)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Save(Scene scene, string path)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = ToJson(scene);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, json);
    }

    public static Scene Load(string path, ComponentRegistry? componentRegistry = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = VirtualFileSystem.ReadAllText(path);
        return FromJson(json, componentRegistry);
    }

    public static string ToJson(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return SceneSnapshot.Capture(scene).ToJson();
    }

    public static Scene FromJson(string json, ComponentRegistry? componentRegistry = null)
    {
        SceneSnapshot snapshot = ParseSnapshot(json, out int sourceVersion, out IReadOnlyList<SceneDiagnostic> diagnostics);
        return RestoreSnapshot(snapshot, sourceVersion, diagnostics, componentRegistry);
    }

    internal static SceneSnapshot ParseSnapshot(string json, out int sourceVersion, out IReadOnlyList<SceneDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(json);
        sourceVersion = ReadSourceVersion(json);
        return SceneSnapshot.Parse(json, out diagnostics);
    }

    internal static Scene RestoreSnapshot(
        SceneSnapshot snapshot,
        int sourceVersion,
        IReadOnlyList<SceneDiagnostic> diagnostics,
        ComponentRegistry? componentRegistry)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Scene scene = snapshot.Restore(CloneIdPolicy.PreserveIds, componentRegistry).Scene;
        scene.SourceVersion = sourceVersion;
        foreach (SceneDiagnostic diagnostic in diagnostics)
            scene.AddDiagnostic(diagnostic);
        return scene;
    }

    internal static void CopyProperties(Component source, Component target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        Dictionary<string, JsonElement>? properties = CaptureProperties(source, out _);
        ApplyProperties(target, properties);
    }

    internal static Dictionary<string, JsonElement>? CaptureProperties(
        Component component,
        out Dictionary<string, SceneReferenceKind>? referenceKinds)
    {
        if (component is Script scriptComponent)
            return CaptureScriptProperties(scriptComponent, out referenceKinds);
        return CaptureComponentProperties(component, out referenceKinds);
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
    private static Type GetComponentSerializationType(Component component)
    {
#if ENGINE_NATIVE_AOT
        if (component.Owner is null)
        {
            throw new InvalidOperationException(
                $"Cannot serialize detached component '{component.GetType().FullName}' in Native AOT; attach it to a scene with registered component metadata.");
        }
        return component.Owner.Scene.ComponentRegistry.GetRegisteredComponentTypeOrThrow(component);
#else
        return component.GetType();
#endif
    }

    private static Dictionary<string, JsonElement>? CaptureComponentProperties(
        Component component,
        out Dictionary<string, SceneReferenceKind>? referenceKinds)
    {
        Dictionary<string, JsonElement>? properties = null;
        referenceKinds = null;
        Type type = GetComponentSerializationType(component);
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (!IsSerializableProperty(property))
                continue;
            object? value;
            try
            {
                value = property.GetValue(component);
            }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException(
                    $"Failed to read component property '{type.Name}.{property.Name}'.",
                    exception.InnerException ?? exception);
            }
            properties ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            properties[property.Name] = SerializePropertyValue(value, property.PropertyType);
            SceneReferenceKind? referenceKind = SceneReferenceRemapper.GetReferenceKind(property);
            if (referenceKind is not null)
            {
                referenceKinds ??= new Dictionary<string, SceneReferenceKind>(StringComparer.Ordinal);
                referenceKinds[property.Name] = referenceKind.Value;
            }
        }
        return properties;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Project script behaviours are discovered through ScriptTypeRegistration.BehaviourType, which roots public properties and fields for reflection.")]
    private static Dictionary<string, JsonElement>? CaptureScriptProperties(
        Script script,
        out Dictionary<string, SceneReferenceKind>? referenceKinds)
    {
        Dictionary<string, JsonElement>? properties = CaptureComponentProperties(script, out referenceKinds);
        object? instance = script.Instance;
        if (instance is null)
        {
            if (script.PendingProperties is { } pending)
            {
                properties ??= new(StringComparer.Ordinal);
                foreach (var pair in pending)
                    properties[pair.Key] = pair.Value;
                if (script.PendingReferenceKinds is { } kinds)
                    referenceKinds = new(kinds, StringComparer.Ordinal);
            }
            return properties;
        }
        Type type = instance.GetType();
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (property.Name == nameof(Script.Script))
                continue;
            if (IsScriptReferenceMember(property, property.PropertyType)
                && property.CanRead && property.GetMethod?.IsPublic == true
                && property.CanWrite && property.SetMethod?.IsPublic == true
                && property.GetIndexParameters().Length == 0)
            {
                object? referenceValue;
                try
                {
                    referenceValue = property.GetValue(instance);
                }
                catch (TargetInvocationException exception)
                {
                    throw new InvalidOperationException(
                        $"Failed to read script property '{type.Name}.{property.Name}'.",
                        exception.InnerException ?? exception);
                }
                properties ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                properties[property.Name] = ScriptReference.Serialize(referenceValue);
                referenceKinds ??= new Dictionary<string, SceneReferenceKind>(StringComparer.Ordinal);
                referenceKinds[property.Name] = ScriptReference.Kind(property.PropertyType);
                continue;
            }
            if (!IsSerializableProperty(property) || property.Name == nameof(Script.Script))
                continue;
            object? value;
            try
            {
                value = property.GetValue(instance);
            }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException(
                    $"Failed to read script property '{type.Name}.{property.Name}'.",
                    exception.InnerException ?? exception);
            }
            properties ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            properties[property.Name] = SerializePropertyValue(value, property.PropertyType);
            SceneReferenceKind? referenceKind = SceneReferenceRemapper.GetReferenceKind(property);
            if (referenceKind is not null)
            {
                referenceKinds ??= new Dictionary<string, SceneReferenceKind>(StringComparer.Ordinal);
                referenceKinds[property.Name] = referenceKind.Value;
            }
        }
        foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                     .OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            if (IsScriptReferenceMember(field, field.FieldType)
                && !field.IsInitOnly && !field.IsLiteral && !field.IsStatic
                && !(properties is not null && properties.ContainsKey(field.Name)))
            {
                object? referenceValue;
                try
                {
                    referenceValue = field.GetValue(instance);
                }
                catch (TargetInvocationException exception)
                {
                    throw new InvalidOperationException(
                        $"Failed to read script field '{type.Name}.{field.Name}'.",
                        exception.InnerException ?? exception);
                }
                properties ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                properties[field.Name] = ScriptReference.Serialize(referenceValue);
                referenceKinds ??= new Dictionary<string, SceneReferenceKind>(StringComparer.Ordinal);
                referenceKinds[field.Name] = ScriptReference.Kind(field.FieldType);
                continue;
            }
            if (!IsSerializableField(field) || properties is not null && properties.ContainsKey(field.Name))
                continue;
            object? value;
            try
            {
                value = field.GetValue(instance);
            }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException(
                    $"Failed to read script field '{type.Name}.{field.Name}'.",
                    exception.InnerException ?? exception);
            }
            properties ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            properties[field.Name] = SerializePropertyValue(value, field.FieldType);
            SceneReferenceKind? referenceKind = SceneReferenceRemapper.GetReferenceKind(field.FieldType);
            if (referenceKind is not null)
            {
                referenceKinds ??= new Dictionary<string, SceneReferenceKind>(StringComparer.Ordinal);
                referenceKinds[field.Name] = referenceKind.Value;
            }
        }
        return properties;
    }

    private static bool IsSerializableField(FieldInfo field)
    {
        if (field.IsInitOnly || field.IsLiteral || field.IsStatic)
            return false;
        if (field.GetCustomAttribute<SceneIgnoreAttribute>() is not null
            || field.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
            return false;
        return IsSupportedPropertyType(field.FieldType);
    }

    private static bool IsScriptReferenceMember(MemberInfo member, Type type)
    {
        if (!ScriptReference.IsSupported(type))
            return false;
        if (member is PropertyInfo property && (property.GetMethod?.IsPublic != true || property.SetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0))
            return false;
        if (member is FieldInfo field && (field.IsInitOnly || field.IsLiteral || field.IsStatic))
            return false;
        return member.GetCustomAttribute<SceneIgnoreAttribute>() is null
            && member.GetCustomAttribute<JsonIgnoreAttribute>() is null;
    }

    internal static void ApplyProperties(
        Component component,
        Dictionary<string, JsonElement>? properties)
    {
        if (properties is null)
            return;
        if (component is Script scriptComponent)
        {
            StageScriptProperties(scriptComponent, properties, null);
            if (scriptComponent.EnsureInstance())
                scriptComponent.ApplyPending();
            return;
        }
        ApplyComponentProperties(component, properties);
    }

    internal static void StageScriptProperties(Script script, Dictionary<string, JsonElement>? properties,
        Dictionary<string, SceneReferenceKind>? referenceKinds)
    {
        if (properties is null)
            return;
        if (properties.TryGetValue(nameof(Script.Script), out JsonElement scriptElement))
            script.Script = scriptElement.GetString() ?? string.Empty;
        script.PendingProperties = properties
            .Where(pair => pair.Key != nameof(Script.Script))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        script.PendingReferenceKinds = referenceKinds;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Project script behaviours are discovered through ScriptTypeRegistration.BehaviourType, which roots public properties and fields for reflection.")]
    internal static void ApplyInstanceProperties(object instance, Dictionary<string, JsonElement> properties, Scene? scene = null)
    {
        Type type = instance.GetType();
        Dictionary<string, PropertyInfo> writableProperties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => IsSerializableProperty(property) || IsScriptReferenceMember(property, property.PropertyType))
            .ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, FieldInfo> writableFields = type
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(field => IsSerializableField(field) || IsScriptReferenceMember(field, field.FieldType))
            .Where(field => !writableProperties.ContainsKey(field.Name))
            .ToDictionary(field => field.Name, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, JsonElement element) in properties)
        {
            if (writableProperties.TryGetValue(key, out PropertyInfo? property))
                ApplyPropertyValue(instance, property, element, scene);
            else if (writableFields.TryGetValue(key, out FieldInfo? field))
                ApplyFieldValue(instance, field, element, scene);
        }
    }

    private static void ApplyFieldValue(
        object target,
        FieldInfo field,
        JsonElement element,
        Scene? scene = null)
    {
        try
        {
            object? value = IsScriptReferenceMember(field, field.FieldType)
                ? ScriptReference.Deserialize(element, field.FieldType, scene)
                : DeserializeValue(element, field.FieldType);
            field.SetValue(target, value);
        }
        catch (Exception exception) when (exception is JsonException
                                          or FormatException
                                          or InvalidCastException
                                          or TargetInvocationException
                                          or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Failed to apply component field '{target.GetType().Name}.{field.Name}'.",
                exception is TargetInvocationException invocation && invocation.InnerException is not null
                    ? invocation.InnerException
                    : exception);
        }
    }

    private static void ApplyComponentProperties(
        Component component,
        Dictionary<string, JsonElement>? properties)
    {
        if (properties is null)
            return;
        Type type = GetComponentSerializationType(component);
        Dictionary<string, PropertyInfo> writableProperties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(IsSerializableProperty)
            .ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, JsonElement element) in properties)
        {
            if (component is NetworkManager manager)
            {
                if (key.Equals("TransportComponent", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyProperty(component, writableProperties[nameof(NetworkManager.Transport)], element);
                    continue;
                }
                if (key.Equals(nameof(NetworkManager.Transport), StringComparison.OrdinalIgnoreCase)
                    && element.ValueKind == JsonValueKind.String && element.GetString() is { } transportName
                    && !Guid.TryParse(transportName, out _))
                {
                    manager.TransportName = transportName;
                    continue;
                }
            }
            if (!writableProperties.TryGetValue(key, out PropertyInfo? property))
                continue;
            ApplyProperty(component, property, element);
        }
    }

    internal static void ApplyProperty(
        Component component,
        PropertyInfo property,
        JsonElement element)
    {
        ApplyPropertyValue(component, property, element);
    }

    private static void ApplyPropertyValue(
        object target,
        PropertyInfo property,
        JsonElement element,
        Scene? scene = null)
    {
        try
        {
            object? value = IsScriptReferenceMember(property, property.PropertyType)
                ? ScriptReference.Deserialize(element, property.PropertyType, scene)
                : DeserializeValue(element, property.PropertyType);
            property.SetValue(target, value);
        }
        catch (Exception exception) when (exception is JsonException
                                          or FormatException
                                          or InvalidCastException
                                          or TargetInvocationException
                                          or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Failed to apply component property '{target.GetType().Name}.{property.Name}'.",
                exception is TargetInvocationException invocation && invocation.InnerException is not null
                    ? invocation.InnerException
                    : exception);
        }
    }

    internal static Vector3 ToVector3(float[] values) => SceneSnapshot.ToVector3(values);

    internal static Quaternion ToQuaternion(float[] values) => SceneSnapshot.ToQuaternion(values);

    private static int ReadSourceVersion(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        return document.RootElement.TryGetProperty("version", out JsonElement version)
            && version.TryGetInt32(out int parsed)
                ? parsed
                : 1;
    }

    private static bool IsSerializableProperty(PropertyInfo property)
    {
        if (!property.CanRead || property.GetMethod?.IsPublic != true
            || !property.CanWrite || property.SetMethod?.IsPublic != true)
            return false;
        if (property.GetIndexParameters().Length != 0)
            return false;
        if (property.GetCustomAttribute<SceneIgnoreAttribute>() is not null
            || property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
            return false;
        if (property.DeclaringType == typeof(Component))
            return false;
        return IsSupportedPropertyType(property.PropertyType);
    }

    public static bool IsSupportedType(Type type) => IsSupportedPropertyType(type);

    private static bool IsSupportedPropertyType(Type type)
    {
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        if (SupportedPropertyTypes.Contains(actual) || actual.IsEnum)
            return true;
        if (actual.IsArray)
            return IsSupportedPropertyType(actual.GetElementType()!);
        if (actual.IsGenericType && actual.GetGenericTypeDefinition() == typeof(List<>))
            return IsSupportedPropertyType(actual.GetGenericArguments()[0]);
        return false;
    }

    private static JsonTypeInfo? GetPropertyTypeInfo(Type type) =>
        RegisteredJsonTypes.TryGetValue(type, out JsonTypeInfo? typeInfo)
            ? typeInfo
            : SceneSnapshotJsonContext.Snapshot.GetTypeInfo(Nullable.GetUnderlyingType(type) ?? type);

    internal static JsonElement SerializePropertyValue(object? value, Type type)
    {
        if (value is null)
            return JsonSerializer.SerializeToElement<object?>(null, SceneSnapshotJsonContext.Snapshot.Object);
        if (value is JsonElement element)
            return element.Clone();
        if (type == typeof(object))
            type = value.GetType();
        if (GetPropertyTypeInfo(type) is { } typeInfo)
            return JsonSerializer.SerializeToElement(value, typeInfo);
        if (ReflectionJsonOptions is { } options)
            return JsonSerializer.SerializeToElement(value, options.GetTypeInfo(type));
        if (value is Enum enumeration)
        {
            string name = enumeration.ToString();
            if (name.Length > 0 && name[0] is not ('-' or >= '0' and <= '9'))
                return JsonSerializer.SerializeToElement(name, SceneSnapshotJsonContext.Snapshot.String);
            using JsonDocument document = JsonDocument.Parse(name);
            return document.RootElement.Clone();
        }
        throw MissingPropertyTypeInfo(type);
    }

    private static NotSupportedException MissingPropertyTypeInfo(Type type) =>
        new($"Scene JSON metadata is missing for '{type}'. Register its generated JsonTypeInfo with SceneSerializer.RegisterJsonTypeInfo.");

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "For a JSON null assigned to a non-nullable value type, this returns its default value. targetType comes only from generated SceneJson metadata or a registered component field/property type, never an arbitrary runtime type.")]
    private static object? DeserializeValue(JsonElement element, Type targetType)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            if (!targetType.IsValueType || Nullable.GetUnderlyingType(targetType) is not null)
                return null;
            return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(targetType);
        }
        if (GetPropertyTypeInfo(targetType) is { } typeInfo)
            return element.Deserialize(typeInfo);
        Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (enumType.IsEnum)
        {
            string? text = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number => element.GetRawText(),
                _ => null,
            };
            if (text is not null && Enum.TryParse(enumType, text, ignoreCase: true, out object? value))
                return value;
            throw new JsonException($"'{element.GetRawText()}' is not a valid {enumType.Name} value.");
        }
        if (ReflectionJsonOptions is { } options)
            return element.Deserialize(options.GetTypeInfo(targetType));
        throw MissingPropertyTypeInfo(targetType);
    }
}
