using System.Collections;
using Engine.Editor.DragDrop;
using Engine.Scene;
using ImGuiNET;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Editor.Inspection;

internal static class ScriptReferenceInspector
{
    private static Guid _chooserObjectId;

    private static Type ElementType(Type type) => type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];

    internal static string TypeLabel(Type type) => ScriptReference.IsSingle(type) ? type.Name
        : type.IsArray ? $"{ElementType(type).Name}[]" : $"List<{ElementType(type).Name}>";

    internal static Guid[]? Capture(Type type, object? value)
    {
        if (ScriptReference.IsSingle(type))
            return [ScriptReference.GetId(value)];
        return value is IList list ? list.Cast<object?>().Select(ScriptReference.GetId).ToArray() : null;
    }

    internal static object? Resolve(SceneModel scene, Type type, Guid[]? ids)
    {
        if (ids is null)
            return null;
        if (ScriptReference.IsSingle(type))
            return ScriptReference.Resolve(scene, type, ids[0]);
        Type element = ElementType(type);
        IList result = type.IsArray ? Array.CreateInstance(element, ids.Length) : (IList)Activator.CreateInstance(type)!;
        for (int i = 0; i < ids.Length; i++)
        {
            object? value = ScriptReference.Resolve(scene, element, ids[i]);
            if (type.IsArray)
                result[i] = value;
            else
                result.Add(value);
        }
        return result;
    }

    internal static Guid[]? Draw(EditorContext context, Type type, object? value, string label, string? tooltip)
    {
        string title = $"{label} ({TypeLabel(type)})";
        if (ScriptReference.IsSingle(type))
        {
            InspectorEditing.PrepareField(title);
            Guid? next = DrawSlot(context, type, ScriptReference.GetId(value), tooltip, false);
            return next.HasValue ? [next.Value] : null;
        }

        Type element = ElementType(type);
        IList? list = value as IList;
        int count = list?.Count ?? 0;
        ImGui.SeparatorText($"{title}  {count}");
        InspectorEditing.DrawItemTooltip(tooltip);
        for (int i = 0; i < count; i++)
        {
            ImGui.PushID(i);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"[{i}]");
            ImGui.SameLine();
            Guid? next = DrawSlot(context, element, ScriptReference.GetId(list![i]), tooltip, true);
            ImGui.SameLine();
            bool remove = ImGui.Button("Remove");
            ImGui.PopID();
            if (remove || next.HasValue)
            {
                Guid[] ids = Capture(type, list)!;
                if (remove)
                    return [.. ids.AsSpan(0, i), .. ids.AsSpan(i + 1)];
                ids[i] = next.GetValueOrDefault();
                return ids;
            }
        }
        bool add = ImGui.SmallButton($"+ Add {element.Name}");
        InspectorEditing.DrawItemTooltip("Click to add an empty slot or drop a reference to append it.");
        Guid? append = AcceptDrop(context.Document.Scene, element);
        return add || append.HasValue ? [.. Capture(type, list) ?? [], append ?? Guid.Empty] : null;
    }

    private static Guid? DrawSlot(EditorContext context, Type type, Guid id, string? tooltip, bool removable)
    {
        SceneModel scene = context.Document.Scene;
        object? value = ScriptReference.Resolve(scene, type, id);
        GameObject? owner = value switch
        {
            GameObject gameObject => gameObject,
            Transform transform => transform.Owner,
            Component component => component.Owner,
            null => null,
            _ => scene.FindComponentById(id)?.Owner,
        };
        string display = owner is null ? (id == Guid.Empty ? "None" : "Missing")
            : ScriptReference.Kind(type) == SceneReferenceKind.Entity ? owner.Name
            : $"{owner.Name} / {DisplayName(value!)}";
        float width = ImGui.GetContentRegionAvail().X;
        if (removable)
            width -= ButtonWidth("Remove");
        if (id != Guid.Empty)
            width -= ButtonWidth("Clear");
        EditorTheme.PushFieldButton();
        bool pressed = ImGui.Button($"{display}###reference", new System.Numerics.Vector2(Math.Max(1, width), 0f));
        ImGui.PopStyleColor(3);
        if (pressed && owner is not null)
            context.Document.Select(owner);
        bool clear = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (ImGui.IsItemHovered())
        {
            string hint = $"{type.Name}: {display}\nDrop a hierarchy object or component. Click to select, right-click to clear.";
            ImGui.SetTooltip(tooltip is null ? hint : $"{tooltip}\n{hint}");
        }
        Guid? next = AcceptDrop(scene, type);
        if (id != Guid.Empty)
        {
            ImGui.SameLine();
            if (ImGui.Button("Clear") || clear)
                return Guid.Empty;
        }
        return next == id ? null : next;
    }

    private static float ButtonWidth(string text) =>
        ImGui.CalcTextSize(text).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;

    private static string DisplayName(object value) => value switch
    {
        Script { Instance: { } instance } => $"{instance.GetType().Name} (Script)",
        Component component => component.ComponentTypeName,
        _ => value.GetType().Name,
    };

    internal static object[] Candidates(GameObject owner, Type type)
    {
        if (ScriptReference.Kind(type) == SceneReferenceKind.Entity)
            return [ScriptReference.Resolve(owner.Scene, type, owner.Id)!];
        return owner.Components.Select(component => ScriptReference.FromComponent(component, type)).OfType<object>().ToArray();
    }

    internal static Guid? ComponentDrop(Component component, Type type) =>
        ScriptReference.FromComponent(component, type) is { } match ? ScriptReference.GetId(match) : null;

    private static Guid? AcceptDrop(SceneModel scene, Type type)
    {
        const string chooser = "Choose reference";
        Guid? result = null;
        if (ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragPayloads.AcceptComponent() is Guid componentId
                && scene.FindComponentById(componentId) is { } component)
                result = ComponentDrop(component, type);
            if (ImGuiDragPayloads.AcceptGameObject() is Guid objectId && scene.FindById(objectId) is { } owner)
            {
                object[] matches = Candidates(owner, type);
                if (matches.Length == 1)
                    result = ScriptReference.GetId(matches[0]);
                else if (matches.Length > 1)
                {
                    _chooserObjectId = objectId;
                    ImGui.OpenPopup(chooser);
                }
            }
            ImGui.EndDragDropTarget();
        }
        if (ImGui.BeginPopup(chooser))
        {
            if (scene.FindById(_chooserObjectId) is { } source)
            {
                ImGui.SeparatorText($"{source.Name} / {type.Name}");
                int index = 0;
                foreach (object match in Candidates(source, type))
                {
                    Guid id = ScriptReference.GetId(match);
                    if (ImGui.Selectable($"{++index}. {DisplayName(match)}##{id:N}"))
                        result = id;
                }
            }
            ImGui.EndPopup();
        }
        return result;
    }
}
