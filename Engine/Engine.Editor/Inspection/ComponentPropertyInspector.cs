using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Audio;
using Engine.Core.Networking;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Physics;
using Engine.Scene;
using ImGuiNET;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;
using NumericsVector4 = System.Numerics.Vector4;
using MathJsonConverterFactory = Engine.Mathematics.MathJsonConverterFactory;

namespace Engine.Editor.Inspection;

public static class ComponentInspectorHooks
{
    private static readonly Dictionary<Type, List<Func<EditorContext, Component, bool>>> Hooks = [];

    public static void Register<TComponent>(Func<EditorContext, TComponent, bool> drawer)
        where TComponent : Component
    {
        if (!Hooks.TryGetValue(typeof(TComponent), out List<Func<EditorContext, Component, bool>>? list))
        {
            list = [];
            Hooks[typeof(TComponent)] = list;
        }
        list.Add((context, component) => drawer(context, (TComponent)component));
    }

    internal static bool TryDraw(EditorContext context, Component component)
    {
        for (Type? type = component.GetType(); type is not null; type = type.BaseType)
        {
            if (!Hooks.TryGetValue(type, out List<Func<EditorContext, Component, bool>>? list))
                continue;
            foreach (Func<EditorContext, Component, bool> hook in list)
            {
                if (hook(context, component))
                    return true;
            }
        }
        return false;
    }
}

public static class ComponentPropertyInspector
{
    private static Guid _droppedComponentObject;
    private static readonly Dictionary<Type, IReadOnlyList<PropertyInfo>> PropertyCache = [];

    private static readonly JsonSerializerOptions CloneOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { MathJsonConverterFactory.Instance, new JsonStringEnumConverter() },
    };

    private static bool _directEdit;
    private static bool _directChanged;

    public static void Draw(EditorContext context, Component component)
    {
        if (ComponentInspectorHooks.TryDraw(context, component))
            return;
        ImGui.PushID(component.Id.ToString("N"));
        string? currentGroup = null;
        bool groupOpen = true;
        foreach (PropertyInfo property in GetProperties(component.GetType()))
        {
            string? group = property.GetCustomAttribute<InspectorGroupAttribute>()?.Name;
            if (group == "3D" && component is AudioSource { BlendMode: AudioBlendMode.TwoD })
                continue;
            if (!string.Equals(group, currentGroup, StringComparison.Ordinal))
            {
                if (currentGroup is not null)
                    ImGui.Unindent(8f);
                currentGroup = group;
                if (group is not null)
                {
                    ImGui.Spacing();
                    groupOpen = ImGui.CollapsingHeader(group, ImGuiTreeNodeFlags.DefaultOpen);
                    ImGui.Indent(8f);
                }
            }
            if (currentGroup is null || groupOpen)
                DrawProperty(context, component, property);
        }
        if (currentGroup is not null)
            ImGui.Unindent(8f);
        if (component is NetworkManager manager)
            ImGui.TextWrapped(manager.Status);
        if (component is NetworkStatistics statistics)
        {
            ImGui.TextUnformatted($"Snapshots sent: {statistics.SnapshotsSent} ({statistics.PayloadBytesSent} bytes)");
            ImGui.TextUnformatted($"Snapshots received: {statistics.SnapshotsReceived} ({statistics.PayloadBytesReceived} bytes)");
        }
        DrawButtons(component);
        ImGui.PopID();
    }

    private static void DrawButtons(Component component)
    {
        List<(MethodInfo Method, string Label)> buttons = [.. component.GetType()
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => (Method: method, Label: method.GetCustomAttribute<InspectorButtonAttribute>()?.Label ?? string.Empty))
            .Where(button => button.Label.Length > 0 && button.Method.ReturnType == typeof(void) && button.Method.GetParameters().Length == 0)];
        if (buttons.Count == 0)
            return;
        ImGui.Spacing();
        foreach ((MethodInfo method, string? label) in buttons)
        {
            if (ImGui.SmallButton($"{label}##{method.Name}"))
                method.Invoke(component, null);
            ImGui.SameLine();
        }
        ImGui.NewLine();
    }

    private static IReadOnlyList<PropertyInfo> GetProperties(Type type)
    {
        if (PropertyCache.TryGetValue(type, out IReadOnlyList<PropertyInfo>? cached))
            return cached;
        List<PropertyInfo> properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead
                && property.CanWrite
                && property.GetIndexParameters().Length == 0
                && property.DeclaringType != typeof(Component)
                && property.GetCustomAttribute<InspectorHiddenAttribute>() is null
                && (IsSupported(property.PropertyType) || IsAudioMixerProperty(property)))
            .OrderBy(property => property.MetadataToken)
            .ToList();
        IReadOnlyList<PropertyInfo> result = properties;
        PropertyCache[type] = result;
        return result;
    }

    private static bool IsSupported(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsLeaf(type))
            return true;
        if (!SceneSerializer.IsSupportedType(type))
            return false;
        return IsList(type) ? IsEditable(ElementType(type)) : IsRecord(type);
    }

    private static bool IsAudioMixerProperty(MemberInfo member) =>
        member.DeclaringType == typeof(AudioSource) && member.Name == nameof(AudioSource.MixerId);

    private static bool IsLeaf(Type type) =>
        type.IsEnum
        || type == typeof(bool)
        || type == typeof(int)
        || type == typeof(float)
        || type == typeof(double)
        || type == typeof(string)
        || type == typeof(Vector2)
        || type == typeof(Vector3)
        || type == typeof(Vector4)
        || type == typeof(Quaternion)
        || type == typeof(AssetReference)
        || type == typeof(EntityReference)
        || type == typeof(ComponentReference)
        || type == typeof(GameObject)
        || type == typeof(Transform);

    private static bool IsEditable(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return IsLeaf(type) || (SceneSerializer.IsSupportedType(type) && (IsList(type) ? IsEditable(ElementType(type)) : IsRecord(type)));
    }

    private static bool IsRecord(Type type) =>
        type.IsClass
        && type != typeof(string)
        && !type.IsAbstract
        && !typeof(Component).IsAssignableFrom(type)
        && !typeof(GameObject).IsAssignableFrom(type)
        && type.GetConstructor(Type.EmptyTypes) is not null;

    internal static bool IsList(Type type) =>
        type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>));

    private static Type ElementType(Type type) =>
        type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];

    public static void DrawProperty(EditorContext context, Component component, PropertyInfo property) =>
        DrawMember(context, component, component, property);

    public static void DrawProperty(EditorContext context, Component component, object target, PropertyInfo property) =>
        DrawMember(context, component, target, property);

    public static void DrawMember(EditorContext context, Component component, object target, MemberInfo member)
    {
        Type type = Nullable.GetUnderlyingType(MemberType(member)) ?? MemberType(member);
        string label = member.GetCustomAttribute<InspectorLabelAttribute>()?.Label ?? Humanize(member.Name);
        string? tooltip = member.GetCustomAttribute<InspectorTooltipAttribute>()?.Tooltip;
        bool sameTarget = ReferenceEquals(target, component);
        if (!sameTarget && component is Script && ScriptReference.IsSupported(type))
        {
            ImGui.PushID(member.Name);
            Guid[]? edit = ScriptReferenceInspector.Draw(context, type, MemberValue(target, member), label, tooltip);
            ImGui.PopID();
            if (edit is not null)
                SetScriptReference(context, component.Id, member.Name, edit);
            return;
        }
        Func<Component, object> read = sameTarget
            ? current => MemberValue(current, member)!
            : current => MemberValue(ScriptTarget(current), member)!;
        Action<Component, object> write = sameTarget
            ? (current, value) => SetMemberValue(current, member, value)
            : (current, value) => SetMemberValue(ScriptTarget(current), member, value);
        DrawValue(context, component, member, $"##{member.Name}", type, read, write, label, tooltip);
    }

    private static void DrawValue(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Type type,
        Func<Component, object> read,
        Action<Component, object> write,
        string label,
        string? tooltip)
    {
        InspectorEditing.PrepareField(label);
        if (IsAudioMixerProperty(member))
            DrawAudioMixer(context, component, member, id, read, write);
        else if (type == typeof(bool))
            DrawBool(context, component, member, id, read, write);
        else if (type == typeof(int))
            DrawInt(context, component, member, id, read, write);
        else if (type == typeof(float) || type == typeof(double))
            DrawFloat(context, component, member, id, type, read, write);
        else if (type == typeof(string))
            DrawString(context, component, member, id, read, write);
        else if (type.IsEnum)
            DrawEnum(context, component, member, id, read, write);
        else if (type == typeof(Vector2))
            DrawVector2(context, component, member, id, read, write);
        else if (type == typeof(Vector3))
            DrawVector3(context, component, member, id, read, write);
        else if (type == typeof(Vector4))
            DrawVector4(context, component, member, id, read, write);
        else if (type == typeof(Quaternion))
            DrawQuaternion(context, component, member, id, read, write);
        else if (type == typeof(AssetReference))
            DrawAssetReference(context, component, member, id, read, write);
        else if (type == typeof(GameObject) || type == typeof(Transform))
            DrawObjectReference(context, component, member, id, read, write, type);
        else if (type == typeof(EntityReference))
            DrawEntityReference(context, component, member, id, read, write);
        else if (type == typeof(ComponentReference))
            DrawComponentReference(context, component, member, id, read, write);
        else if (IsList(type))
            DrawList(context, component, member, id, type, read, write);
        else if (IsRecord(type))
            DrawRecordMember(context, component, member, id, type, read, write);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip ?? $"{label} ({type.Name})");
    }

    private static void DrawAudioMixer(EditorContext context, Component component, MemberInfo member, string id,
        Func<Component, object> read, Action<Component, object> write)
    {
        Guid current = (Guid)read(component);
        string preview = current == Guid.Empty ? "None" : context.Audio?.FindMixer(current)?.Name ?? "Missing Mixer";
        if (!ImGui.BeginCombo(id, preview))
            return;
        if (ImGui.Selectable("None", current == Guid.Empty))
            Execute(context, component, member, read, write, Guid.Empty, false);
        if (context.Audio is { } audio)
        {
            foreach (var mixer in audio.Mixers)
            {
                ImGui.PushID(mixer.Id.ToString("N"));
                bool selected = mixer.Id == current;
                if (ImGui.Selectable(mixer.Name, selected) && !selected)
                    Execute(context, component, member, read, write, mixer.Id, false);
                if (selected)
                    ImGui.SetItemDefaultFocus();
                ImGui.PopID();
            }
        }
        ImGui.EndCombo();
    }

    private static void DrawList(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Type type,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Type elementType = ElementType(type);
        bool isArray = type.IsArray;
        object? current = read(component);
        IList list = isArray
            ? ToList(current as IList, elementType)
            : (IList)Clone(CloneSource(current, type, elementType), type);
        ImGui.PushID(id);
        bool changed = false;
        ImGui.SeparatorText($"{Humanize(member.Name)} ({list.Count})");
        int removeIndex = -1;
        for (int index = 0; index < list.Count; index++)
        {
            ImGui.PushID(index);
            object? element = list[index];
            bool elementChanged = false;
            if (IsRecord(elementType))
            {
                object clone = CloneRecord(element, elementType);
                if (ImGui.TreeNode($"{Humanize(elementType.Name)} {index}"))
                {
                    elementChanged = DrawRecord(context, component, elementType, clone);
                    ImGui.TreePop();
                }
                if (elementChanged)
                    list[index] = clone;
            }
            else
            {
                object?[] box = [element];
                DrawValue(context, component, member, $"##E{index}", Nullable.GetUnderlyingType(elementType) ?? elementType,
                    _ => box[0] ?? NewElement(elementType),
                    (_, value) => box[0] = value,
                    $"{index}", null);
                if (!Equals(box[0], element))
                {
                    list[index] = box[0];
                    elementChanged = true;
                }
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove"))
                removeIndex = index;
            changed |= elementChanged;
            ImGui.PopID();
        }
        if (removeIndex >= 0)
        {
            list.RemoveAt(removeIndex);
            changed = true;
        }
        if (ImGui.SmallButton($"+ Add {Humanize(elementType.Name)}"))
        {
            list.Add(NewElement(elementType));
            changed = true;
        }
        ImGui.PopID();
        if (!changed)
            return;
        Execute(context, component, member, read, write, isArray ? ToArray(list, elementType) : list, false);
    }

    private static void DrawRecordMember(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Type type,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        object clone = CloneRecord(read(component), type);
        bool open = ImGui.TreeNode($"{Humanize(member.Name)}{id}");
        bool changed = false;
        if (open)
        {
            changed = DrawRecord(context, component, type, clone);
            ImGui.TreePop();
        }
        if (changed)
            Execute(context, component, member, read, write, clone, false);
    }

    private static bool DrawRecord(EditorContext context, Component component, Type type, object target)
    {
        bool previousMode = _directEdit;
        bool previousChanged = _directChanged;
        _directEdit = true;
        _directChanged = false;
        try
        {
            foreach (MemberInfo nested in GetRecordMembers(type))
            {
                Type nestedType = Nullable.GetUnderlyingType(MemberType(nested)) ?? MemberType(nested);
                string label = nested.GetCustomAttribute<InspectorLabelAttribute>()?.Label ?? Humanize(nested.Name);
                string? tooltip = nested.GetCustomAttribute<InspectorTooltipAttribute>()?.Tooltip;
                MemberInfo captured = nested;
                DrawValue(context, component, captured, $"##{captured.Name}", nestedType,
                    _ => MemberValue(target, captured)!,
                    (_, value) => SetMemberValue(target, captured, value),
                    label,
                    tooltip);
            }
            return _directChanged;
        }
        finally
        {
            _directEdit = previousMode;
            _directChanged = previousChanged || _directChanged;
        }
    }

    private static IReadOnlyList<MemberInfo> GetRecordMembers(Type type)
    {
        List<MemberInfo> members = [];
        HashSet<string> names = [];
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(candidate => candidate.MetadataToken))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length != 0)
                continue;
            if (property.GetCustomAttribute<InspectorHiddenAttribute>() is not null
                || property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
                continue;
            if (!IsSupported(property.PropertyType))
                continue;
            members.Add(property);
            names.Add(property.Name);
        }
        foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.IsInitOnly || field.IsLiteral || field.IsStatic)
                continue;
            if (field.GetCustomAttribute<InspectorHiddenAttribute>() is not null
                || field.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
                continue;
            if (!IsSupported(field.FieldType) || !names.Add(field.Name))
                continue;
            members.Add(field);
        }
        return members.OrderBy(candidate => candidate.MetadataToken).ToList();
    }

    private static object CloneSource(object? current, Type type, Type elementType)
    {
        if (current is not null)
            return current;
        return type.IsArray
            ? Array.CreateInstance(elementType, 0)
            : Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
    }

    private static IList ToList(IList? source, Type elementType)
    {
        IList list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
        if (source is null)
            return list;
        foreach (object? element in source)
            list.Add(element is null ? NewElement(elementType) : CloneRecord(element, elementType));
        return list;
    }

    private static object ToArray(IList list, Type elementType)
    {
        Array array = Array.CreateInstance(elementType, list.Count);
        for (int index = 0; index < list.Count; index++)
            array.SetValue(list[index], index);
        return array;
    }

    private static object NewElement(Type elementType)
    {
        Type actual = Nullable.GetUnderlyingType(elementType) ?? elementType;
        if (actual.IsArray)
            return Array.CreateInstance(actual.GetElementType()!, 0);
        if (actual == typeof(string))
            return string.Empty;
        return Activator.CreateInstance(actual)!;
    }

    private static object CloneRecord(object? value, Type type)
    {
        if (value is null)
            return Activator.CreateInstance(type)!;
        if (!IsRecord(type))
            return value;
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, type, CloneOptions);
        return JsonSerializer.Deserialize(json, type, CloneOptions)!;
    }

    private static object Clone(object value, Type type)
    {
        if (value is not IList list)
            return value;
        Type elementType = ElementType(type);
        return type.IsArray ? ToArray(list, elementType) : ToList(list, elementType);
    }

    internal static Type MemberType(MemberInfo member) => member switch
    {
        PropertyInfo property => property.PropertyType,
        FieldInfo field => field.FieldType,
        _ => throw new ArgumentException($"Unsupported member '{member.Name}'.", nameof(member)),
    };

    private static object? MemberValue(object target, MemberInfo member) => member switch
    {
        PropertyInfo property => property.GetValue(target),
        FieldInfo field => field.GetValue(target),
        _ => throw new ArgumentException($"Unsupported member '{member.Name}'.", nameof(member)),
    };

    private static void SetMemberValue(object target, MemberInfo member, object? value)
    {
        switch (member)
        {
            case PropertyInfo property:
                property.SetValue(target, value);
                break;
            case FieldInfo field:
                field.SetValue(target, value);
                break;
            default:
                throw new ArgumentException($"Unsupported member '{member.Name}'.", nameof(member));
        }
    }

    public static bool IsSupportedType(Type type) => ScriptReference.IsSupported(type) || IsSupported(type);

    internal static void SetScriptReference(EditorContext context, Guid componentId, string memberName, Guid[] ids)
    {
        MemberInfo? ResolveMember(object instance) =>
            ScriptComponentInspector.GetInstanceMembers(instance.GetType()).FirstOrDefault(member =>
                member.Name == memberName && ScriptReference.IsSupported(MemberType(member)));

        InspectorEditing.SetComponentProperty<Guid[]?>(
            context,
            componentId,
            $"Script.{memberName}",
            current =>
            {
                object instance = ScriptTarget(current);
                MemberInfo member = ResolveMember(instance)
                    ?? throw new InvalidOperationException($"Script reference '{memberName}' no longer exists.");
                return ScriptReferenceInspector.Capture(MemberType(member), MemberValue(instance, member));
            },
            (current, next) =>
            {
                if (current is not Script { Instance: { } instance } || ResolveMember(instance) is not { } member)
                    return;
                Type type = MemberType(member);
                if (ScriptReference.IsSingle(type) && next is not { Length: 1 })
                    return;
                SetMemberValue(instance, member, ScriptReferenceInspector.Resolve(current.Scene, type, next));
            },
            ids,
            false);
    }

    private static object ScriptTarget(Component component) =>
        component is Script script
            ? script.Instance ?? throw new InvalidOperationException("The script is not loaded.")
            : component;

    private static void DrawBool(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        bool value = (bool)read(component)!;
        if (ImGui.Checkbox(id, ref value))
            Execute(context, component, member, read, write, value, false);
    }

    private static void DrawInt(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        int value = (int)read(component)!;
        InspectorRangeAttribute? range = member.GetCustomAttribute<InspectorRangeAttribute>();
        if (member.GetCustomAttribute<InspectorLayerAttribute>() is not null)
        {
            DrawLayerCombo(context, component, member, id, read, write, value);
            return;
        }
        bool changed = range is { } r
            ? ImGui.SliderInt(id, ref value, (int)r.Min, (int)r.Max)
            : ImGui.DragInt(id, ref value, 0.2f);
        if (changed)
            Execute(context, component, member, read, write, value, false);
    }

    private static void DrawLayerCombo(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write,
        int value)
    {
        string[] names = [.. PhysicsLayers.Names];
        int index = value >= 0 && value < names.Length ? value : 0;
        if (ImGui.Combo(id, ref index, names, names.Length))
            Execute(context, component, member, read, write, index, false);
    }

    private static void DrawFloat(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Type type,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        float value = Convert.ToSingle(read(component));
        InspectorRangeAttribute? range = member.GetCustomAttribute<InspectorRangeAttribute>();
        bool changed = range is { } r
            ? ImGui.SliderFloat(id, ref value, r.Min, r.Max)
            : ImGui.DragFloat(id, ref value, 0.05f);
        if (!changed)
            return;
        Execute(context, component, member, read, write, ConvertFloatValue(value, type));
    }

    internal static object ConvertFloatValue(float value, Type type) => type == typeof(double) ? (object)(double)value : value;

    private static void DrawString(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        string value = (string)read(component)!;
        if (ImGui.InputText(id, ref value, 1024))
            Execute(context, component, member, read, write, value);
        InspectorEditing.EndMergeAfterEdit(context);
        if (member.GetCustomAttribute<InspectorAssetDropAttribute>() is not { } drop
            || !Enum.TryParse(drop.Kind, ignoreCase: true, out AssetKind acceptedKind))
            return;
        if (ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragPayloads.AcceptAsset() is { } accepted
                && (acceptedKind == AssetKind.Unknown || accepted.Kind == acceptedKind))
                Execute(context, component, member, read, write, accepted.RelativePath, false);
            ImGui.EndDragDropTarget();
        }
    }

    private static void DrawEnum(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Type type = MemberType(member);
        object value = read(component)!;
        if (type.GetCustomAttribute<FlagsAttribute>() is not null)
        {
            ulong bits = Convert.ToUInt64(value);
            foreach (object flag in Enum.GetValues(type))
            {
                ulong bit = Convert.ToUInt64(flag);
                if (bit == 0)
                    continue;
                bool enabled = (bits & bit) == bit;
                if (ImGui.Checkbox($"{Humanize(Enum.GetName(type, flag)!)}{id}", ref enabled))
                {
                    bits = enabled ? bits | bit : bits & ~bit;
                    Execute(context, component, member, read, write, Enum.ToObject(type, bits), false);
                }
            }
            return;
        }
        string[] enumNames = Enum.GetNames(type);
        string[] names = [.. enumNames.Select(name => type.GetField(name)?.GetCustomAttribute<InspectorLabelAttribute>()?.Label ?? Humanize(name))];
        int index = Math.Max(Array.IndexOf(enumNames, Enum.GetName(type, value)), 0);
        if (ImGui.Combo(id, ref index, names, names.Length))
            Execute(context, component, member, read, write, Enum.Parse(type, enumNames[index]), false);
    }

    private static void DrawVector2(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Vector2 value = (Vector2)read(component)!;
        NumericsVector2 numerics = new(value.X, value.Y);
        if (ImGui.DragFloat2(id, ref numerics, 0.02f))
            Execute(context, component, member, read, write, new Vector2(numerics.X, numerics.Y));
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void DrawVector3(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Vector3 value = (Vector3)read(component)!;
        NumericsVector3 numerics = new(value.X, value.Y, value.Z);
        bool changed = member.GetCustomAttribute<InspectorColorAttribute>() is not null
            ? ImGui.ColorEdit3(id, ref numerics)
            : ImGui.DragFloat3(id, ref numerics, 0.05f);
        if (changed)
            Execute(context, component, member, read, write, new Vector3(numerics.X, numerics.Y, numerics.Z));
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void DrawVector4(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Vector4 value = (Vector4)read(component)!;
        NumericsVector4 numerics = new(value.X, value.Y, value.Z, value.W);
        bool changed = member.GetCustomAttribute<InspectorColorAttribute>() is not null
            ? ImGui.ColorEdit4(id, ref numerics, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf)
            : ImGui.DragFloat4(id, ref numerics, 0.05f);
        if (changed)
            Execute(context, component, member, read, write, new Vector4(numerics.X, numerics.Y, numerics.Z, numerics.W));
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void DrawQuaternion(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        Quaternion value = (Quaternion)read(component)!;
        Vector3 ypr = value.ToYawPitchRoll();
        NumericsVector3 rotation = new(
            ypr.Y * MathUtil.RadToDeg,
            ypr.X * MathUtil.RadToDeg,
            ypr.Z * MathUtil.RadToDeg);
        if (ImGui.DragFloat3(id, ref rotation, 0.5f))
        {
            Quaternion next = Quaternion.FromYawPitchRoll(
                rotation.Y * MathUtil.DegToRad,
                rotation.X * MathUtil.DegToRad,
                rotation.Z * MathUtil.DegToRad);
            Execute(context, component, member, read, write, next);
        }
        InspectorEditing.EndMergeAfterEdit(context);
    }

    private static void DrawObjectReference(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write,
        Type type)
    {
        GameObject? gameObject = read(component) switch
        {
            GameObject reference => reference,
            Transform transform => transform.Owner,
            _ => null,
        };
        EditorTheme.PushFieldButton();
        bool pressed = ImGui.Button(gameObject is null ? $"None{id}" : $"{gameObject.Name}{id}", new NumericsVector2(-1f, 0f));
        ImGui.PopStyleColor(3);
        if (pressed && gameObject is not null)
            context.Document.Select(gameObject);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            Execute(context, component, member, read, write, null, false);
        if (ImGui.BeginDragDropTarget())
        {
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid droppedId)
            {
                GameObject? target = context.Document.Scene.FindById(droppedId);
                if (target is not null)
                {
                    object value = type == typeof(GameObject) ? target : (object)target.Transform;
                    Execute(context, component, member, read, write, value, false);
                }
            }
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(gameObject is null
                ? $"{member.Name}: drag a hierarchy object here, right-click clears"
                : $"{member.Name}: {gameObject.Name}\nClick selects it, right-click clears, drag another object to reassign.");
        }
    }

    private static void DrawEntityReference(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        var value = (EntityReference)read(component)!;
        GameObject? gameObject = value.IsEmpty ? null : context.Document.Scene.FindById(value.Id);
        EditorTheme.PushFieldButton();
        bool pressed = ImGui.Button(gameObject is null ? $"None{id}" : $"{gameObject.Name}{id}", new NumericsVector2(-1f, 0f));
        ImGui.PopStyleColor(3);
        if (pressed && gameObject is not null)
            context.Document.Select(gameObject);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            Execute(context, component, member, read, write, EntityReference.Empty, false);
        if (ImGui.BeginDragDropTarget())
        {
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid droppedId)
                Execute(context, component, member, read, write, new EntityReference(droppedId), false);
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(gameObject is null
                ? $"{member.Name}: drag a hierarchy object here, right-click clears"
                : $"{member.Name}: {gameObject.Name}\nClick selects it, right-click clears, drag another object to reassign.");
        }
    }

    private static void DrawComponentReference(
        EditorContext context, Component component, MemberInfo member, string id,
        Func<Component, object> read, Action<Component, object> write)
    {
        var value = (ComponentReference)read(component);
        bool transportOnly = member.DeclaringType == typeof(NetworkManager) && member.Name == nameof(NetworkManager.Transport);
        Component? target = value.IsEmpty ? null : context.Document.Scene.FindComponentById(value.Id);
        EditorTheme.PushFieldButton();
        bool pressed = ImGui.Button(target is null ? $"None{id}" : $"{target.Owner.Name} / {target.ComponentTypeName}{id}", new NumericsVector2(-1f, 0f));
        ImGui.PopStyleColor(3);
        if (pressed && target is not null)
            context.Document.Select(target.Owner);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && !value.IsEmpty)
            Execute(context, component, member, read, write, ComponentReference.Empty, false);
        if (ImGui.BeginDragDropTarget())
        {
            Guid? droppedComponent = ImGuiDragPayloads.AcceptComponent();
            if (droppedComponent is Guid componentId && context.Document.Scene.FindComponentById(componentId) is { } candidate
                && (!transportOnly || candidate is NetworkTransportComponent))
                Execute(context, component, member, read, write, new ComponentReference(componentId), false);
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid droppedId && context.Document.Scene.FindById(droppedId) is { } droppedObject)
            {
                Component[] candidates = droppedObject.Components.Where(candidate => !transportOnly || candidate is NetworkTransportComponent).ToArray();
                if (candidates.Length == 1)
                    Execute(context, component, member, read, write, new ComponentReference(candidates[0].Id), false);
                else if (candidates.Length > 1)
                {
                    _droppedComponentObject = droppedObject.Id;
                    ImGui.OpenPopup($"SelectComponent{id}");
                }
            }
            ImGui.EndDragDropTarget();
        }
        if (ImGui.BeginPopup($"SelectComponent{id}"))
        {
            if (context.Document.Scene.FindById(_droppedComponentObject) is { } droppedObject)
            {
                foreach (Component candidate in droppedObject.Components)
                {
                    if (transportOnly && candidate is not NetworkTransportComponent)
                        continue;
                    ImGui.PushID(candidate.Id.ToString());
                    if (ImGui.Selectable(candidate.ComponentTypeName))
                        Execute(context, component, member, read, write, new ComponentReference(candidate.Id), false);
                    ImGui.PopID();
                }
            }
            ImGui.EndPopup();
        }
    }

    private static void DrawAssetReference(
        EditorContext context,
        Component component,
        MemberInfo member,
        string id,
        Func<Component, object> read,
        Action<Component, object> write)
    {
        AssetReference value = (AssetReference)read(component)!;
        AssetKind kind = member.GetCustomAttribute<InspectorAssetDropAttribute>() is { } dropAttribute
            && Enum.TryParse(dropAttribute.Kind, ignoreCase: true, out AssetKind parsed)
                ? parsed
                : InferAssetKind(member.Name);
        bool panel = kind == AssetKind.PanelSettings;
        string display = panel && value.IsEmpty ? "None (Screen Space)" : ResolveDisplay(context, value, kind);
        AssetDragPayload? drop = AssetDropField.Draw(panel ? "Panel Settings" : member.Name, display, kind);
        if (drop is { } payload)
        {
            if (panel)
                InspectorEditing.TryMaterialAction(context, () => Execute(context, component, member, read, write,
                    context.Materials.GetReference(payload.RelativePath), false));
            else
                Execute(context, component, member, read, write, new AssetReference(payload.RelativePath), false);
        }
        if (value.IsEmpty)
            return;
        if (kind == AssetKind.Material || panel)
        {
            if (ImGui.SmallButton($"Open{id}"))
                InspectorEditing.TryMaterialAction(context, () =>
                {
                    if (panel)
                        context.SelectPanelSettings(value);
                    else
                        context.SelectMaterial(value);
                });
            ImGui.SameLine();
        }
        if (ImGui.SmallButton($"Clear{id}"))
            Execute(context, component, member, read, write, default(AssetReference), false);
    }

    private static void Execute(
        EditorContext context,
        Component component,
        MemberInfo member,
        Func<Component, object> read,
        Action<Component, object> write,
        object? value,
        bool merge = true)
    {
        if (_directEdit)
        {
            write(component, value!);
            _directChanged = true;
            return;
        }
        InspectorEditing.SetComponentProperty(
            context,
            component.Id,
            $"{component.GetType().Name}.{member.Name}",
            current => read(current),
            (current, next) => write(current, next!),
            value,
            merge);
    }

    private static string ResolveDisplay(EditorContext context, AssetReference value, AssetKind kind)
    {
        if (value.IsEmpty)
            return string.Empty;
        try
        {
            string path = kind == AssetKind.Material || context.ModelAssets is not { } assets
                ? context.Materials.ResolvePath(value)
                : assets.ResolvePath(value);
            return Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            return kind == AssetKind.Material ? "Missing Material" : value.Key;
        }
    }

    private static AssetKind InferAssetKind(string propertyName)
    {
        if (propertyName.Contains("Material", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Material;
        if (propertyName.Contains("Texture", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Texture;
        if (propertyName.Contains("Mesh", StringComparison.OrdinalIgnoreCase)
            || propertyName.Contains("Model", StringComparison.OrdinalIgnoreCase))
            return AssetKind.Mesh;
        return AssetKind.Unknown;
    }

    private static string Humanize(string name)
    {
        System.Text.StringBuilder builder = new(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char current = name[i];
            if (i > 0
                && char.IsUpper(current)
                && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                builder.Append(' ');
            builder.Append(current);
        }
        return builder.ToString();
    }
}
