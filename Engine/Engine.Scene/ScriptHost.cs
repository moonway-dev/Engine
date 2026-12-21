namespace Engine.Scene;

public sealed record ScriptDescription(string Key, string DisplayName, [property: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] [param: System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type ComponentType, string Category = "", int CategoryOrder = 0);

public static class ScriptHost
{
    public static Func<Script, object?>? InstanceFactory { get; set; }

    public static Action<Script>? InstanceAttached { get; set; }

    public static Action<Script, object>? InstanceReleaser { get; set; }

    public static Func<IReadOnlyList<ScriptDescription>>? ScriptsProvider { get; set; }

    public static IReadOnlyList<ScriptDescription> AvailableScripts => ScriptsProvider?.Invoke() ?? [];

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
