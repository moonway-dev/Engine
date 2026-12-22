namespace Engine.Scene;

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;

public sealed record ScriptDescription(string Key, string DisplayName, [property: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] [param: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type ComponentType, string Category = "", int CategoryOrder = 0, [property: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)] [param: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)] Type? BehaviourType = null);

public static class ScriptHost
{
    private static readonly ConditionalWeakTable<Assembly, IReadOnlyDictionary<Type, FieldInfo[]>> GeneratedRollbackFields = new();
#if !ENGINE_NATIVE_AOT
    private static readonly ConditionalWeakTable<Type, FieldInfo[]> DynamicRollbackFields = new();
#endif

    public static Func<Script, object?>? InstanceFactory { get; set; }

    public static Action<Script>? InstanceAttached { get; set; }

    public static Action<Script, object>? InstanceReleaser { get; set; }

    public static Func<IReadOnlyList<ScriptDescription>>? ScriptsProvider { get; set; }

    public static IReadOnlyList<ScriptDescription> AvailableScripts => ScriptsProvider?.Invoke() ?? [];

    public static FieldInfo CreateRollbackField([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type declaringType, string fieldName) =>
        declaringType.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
        ?? throw new InvalidOperationException($"Generated rollback field '{declaringType.FullName}.{fieldName}' was not found.");

    public static void RegisterGeneratedRollbackFields(Assembly assembly, IReadOnlyDictionary<Type, FieldInfo[]> fields) =>
        GeneratedRollbackFields.Add(assembly, fields);

    public static bool TryGetGeneratedRollbackFields(Type behaviourType, out FieldInfo[] fields)
    {
        if (GeneratedRollbackFields.TryGetValue(behaviourType.Assembly, out var registered) && registered.TryGetValue(behaviourType, out fields!))
            return true;
        fields = [];
        return false;
    }

#if !ENGINE_NATIVE_AOT
    public static FieldInfo[] FindDynamicRollbackFields([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type instanceType) =>
        DynamicRollbackFields.GetValue(instanceType, _ => DiscoverDynamicRollbackFields(instanceType));

    private static FieldInfo[] DiscoverDynamicRollbackFields([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type instanceType)
    {
        List<FieldInfo> fields = [];
        for (Type? type = instanceType; type is not null && type != typeof(object); type = type.BaseType)
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.IsDefined(typeof(RollbackStateAttribute), inherit: false))
                    continue;
                if (field.IsStatic || field.IsLiteral || field.IsInitOnly || !IsRollbackFieldType(field.FieldType))
                    throw new InvalidOperationException($"Rollback field '{field.DeclaringType?.FullName}.{field.Name}' must be a writable instance field of a value type without references or a string.");
                fields.Add(field);
            }
        return fields.ToArray();
    }

    private static bool IsRollbackFieldType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type type)
    {
        if (type == typeof(string))
            return true;
        if (!type.IsValueType)
            return false;
        if (type.IsPrimitive || type.IsEnum || type == typeof(IntPtr) || type == typeof(UIntPtr))
            return true;
        return type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .All(field => IsRollbackNestedValueType(field.FieldType));
    }

    private static bool IsRollbackNestedValueType(Type type) => type.IsValueType && (type.IsPrimitive || type.IsEnum
        || type == typeof(IntPtr) || type == typeof(UIntPtr)
        || type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).All(field => IsRollbackNestedValueType(field.FieldType)));
#endif

    internal static void AttachInstance(Script component)
    {
        if (InstanceFactory is null || component.Owner?.Scene.ComponentRegistry.DeferScriptInstances == true
            || string.IsNullOrWhiteSpace(component.Script))
            return;
        component.Instance = InstanceFactory(component);
        if (component.Instance is not null)
            InstanceAttached?.Invoke(component);
    }

    internal static void DetachInstance(Script component)
    {
        object? instance = component.Instance;
        component.Instance = null;
        if (instance is not null)
            InstanceReleaser?.Invoke(component, instance);
    }
}
