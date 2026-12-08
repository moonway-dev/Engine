using System.Reflection;
using Engine.Editor.Commands;
using Engine.Editor.Documents;
using Engine.Editor.DragDrop;
using Engine.Editor.Inspection;
using Engine.Editor.Models;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace Engine.Editor.Panels;

public sealed class InspectorPanel : EditorPanel
{
    private readonly EditorContext _context;
    private readonly EditorIcons _icons;
    private Guid _inspectedObject;
    private Guid? _selectedComponent;
    private string _componentSearch = string.Empty;

    public override string Title => "Inspector";

    public InspectorPanel(EditorContext context, Func<string, IntPtr>? icons = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _icons = new EditorIcons(icons);
    }

    public override void Draw()
    {
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        if (_context.SelectedEditorObject is { } editorObject)
        {
            try
            {
                editorObject.DrawInspector(_context);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            {
                _context.Error = exception.Message;
            }
            ImGui.End();
            return;
        }
        GameObject? gameObject = _context.Document.SelectedObject;
        if (gameObject is null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.MutedText);
            ImGui.TextWrapped("Select an object in the hierarchy.");
            ImGui.PopStyleColor();
            ImGui.End();
            return;
        }
        DrawObject(gameObject);
        ImGui.End();
    }

    private void DrawObject(GameObject gameObject)
    {
        Guid objectId = gameObject.Id;
        if (_inspectedObject != objectId)
        {
            _inspectedObject = objectId;
            _selectedComponent = null;
        }
        ImGui.PushID(objectId.ToString("N"));
        _icons.Inline(EditorIcons.ForObject(gameObject), gameObject.IsActiveInHierarchy);
        bool active = gameObject.Active;
        if (ImGui.Checkbox("##Active", ref active))
            InspectorEditing.SetObjectProperty(_context, objectId, nameof(GameObject.Active), current => current.Active, (current, value) => current.Active = value, active, false);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Active in scene");
        ImGui.SameLine();
        string name = gameObject.Name;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("##Name", ref name, 256))
            InspectorEditing.SetObjectProperty(_context, objectId, nameof(GameObject.Name), current => current.Name, (current, value) => current.Name = value, name);
        InspectorEditing.EndMergeAfterEdit(_context);

        string tag = gameObject.Tag;
        if (ImGui.InputText("Tag", ref tag, 256))
            InspectorEditing.SetObjectProperty(_context, objectId, nameof(GameObject.Tag), current => current.Tag, (current, value) => current.Tag = value, tag);
        InspectorEditing.EndMergeAfterEdit(_context);

        ImGui.SeparatorText("Components");
        if (ImGui.BeginChild("ComponentList", new NumericsVector2(0f, ImGui.GetFrameHeightWithSpacing() * 4f), ImGuiChildFlags.Borders))
        {
            if (DrawComponentRow("Transform", "ios-object", _selectedComponent is null, true))
                _selectedComponent = null;
            foreach (Component component in gameObject.Components.ToArray())
            {
                ImGui.PushID(component.Id.ToString("N"));
                string label = component is MeshRenderer { PartId.Length: > 0 } mesh
                    ? $"{component.ComponentTypeName} ({mesh.PartId.Replace("@local", string.Empty, StringComparison.Ordinal)})"
                    : component.ComponentTypeName;
                if (DrawComponentRow(label, EditorIcons.ForComponent(component), _selectedComponent == component.Id, component.Enabled))
                    _selectedComponent = component.Id;
                if (ImGui.BeginDragDropSource())
                {
                    ImGuiDragPayloads.SetComponent(component.Id);
                    ImGui.TextUnformatted(label);
                    ImGui.EndDragDropSource();
                }
                bool remove = false;
                if (ImGui.BeginPopupContextItem("ComponentActions"))
                {
                    remove = ImGui.MenuItem("Remove Component");
                    ImGui.EndPopup();
                }
                ImGui.PopID();
                if (remove)
                {
                    RemoveComponent(objectId, component.Id);
                    ImGui.EndChild();
                    ImGui.PopID();
                    return;
                }
            }
        }
        ImGui.EndChild();
        DrawAddComponent(gameObject);

        Component? selected = gameObject.Components.FirstOrDefault(component => component.Id == _selectedComponent);
        if (selected is null)
        {
            _selectedComponent = null;
            ImGui.SeparatorText("Transform");
            DrawTransform(gameObject);
        }
        else
        {
            ImGui.SeparatorText(selected.ComponentTypeName);
            string? tooltip = selected.GetType().GetCustomAttribute<InspectorTooltipAttribute>(inherit: true)?.Tooltip;
            InspectorEditing.DrawItemTooltip(tooltip);
            bool enabled = selected.Enabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
                InspectorEditing.SetComponentProperty(_context, selected.Id, nameof(Component.Enabled), current => current.Enabled, (current, value) => current.Enabled = value, enabled, false);
            ComponentPropertyInspector.Draw(_context, selected);
        }
        ImGui.PopID();
    }

    private bool DrawComponentRow(string label, string icon, bool selected, bool enabled)
    {
        float labelX = ImGui.GetCursorScreenPos().X + ImGui.GetStyle().FramePadding.X;
        bool clicked = ImGui.Selectable("##Component", selected, ImGuiSelectableFlags.None, new NumericsVector2(0f, ImGui.GetFrameHeight()));
        _icons.DrawRowLabel(icon, label, labelX, enabled);
        return clicked;
    }

    private void DrawTransform(GameObject gameObject)
    {
        Guid id = gameObject.Id;
        Vector3 position = gameObject.Transform.LocalPosition;
        if (DragVector3("Position", ref position, 0.05f))
            InspectorEditing.SetObjectProperty(_context, id, nameof(Transform.LocalPosition), current => current.Transform.LocalPosition, (current, value) => current.Transform.LocalPosition = value, position);
        InspectorEditing.EndMergeAfterEdit(_context);

        Vector3 ypr = gameObject.Transform.LocalRotation.ToYawPitchRoll();
        Vector3 rotation = new(
            ypr.Y * MathUtil.RadToDeg,
            ypr.X * MathUtil.RadToDeg,
            ypr.Z * MathUtil.RadToDeg);
        if (DragVector3("Rotation", ref rotation, 0.5f))
        {
            Quaternion value = Quaternion.FromYawPitchRoll(
                rotation.Y * MathUtil.DegToRad,
                rotation.X * MathUtil.DegToRad,
                rotation.Z * MathUtil.DegToRad);
            InspectorEditing.SetObjectProperty(_context, id, nameof(Transform.LocalRotation), current => current.Transform.LocalRotation, (current, next) => current.Transform.LocalRotation = next, value);
        }
        InspectorEditing.EndMergeAfterEdit(_context);

        Vector3 scale = gameObject.Transform.LocalScale;
        if (DragVector3("Scale", ref scale, 0.05f))
        {
            scale = EditorContext.ClampScale(scale);
            InspectorEditing.SetObjectProperty(_context, id, nameof(Transform.LocalScale), current => current.Transform.LocalScale, (current, value) => current.Transform.LocalScale = value, scale);
        }
        InspectorEditing.EndMergeAfterEdit(_context);
    }

    private void DrawAddComponent(GameObject gameObject)
    {
        if (ImGui.Button("+ Add Component", new NumericsVector2(-1f, 0f)))
        {
            _componentSearch = string.Empty;
            ImGui.OpenPopup("AddComponentPopup");
        }
        if (!ImGui.BeginPopup("AddComponentPopup"))
            return;
        _icons.Inline("ios-search");
        ImGui.SetNextItemWidth(190f);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##ComponentSearch", "Find component", ref _componentSearch, 128);
        ImGui.SeparatorText("Component");
        string search = _componentSearch.Trim();
        Dictionary<string, (string Category, int Order)> scriptCategories = new(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptDescription description in ScriptHost.AvailableScripts)
        {
            if (!string.IsNullOrEmpty(description.Category))
                scriptCategories[description.Key] = (description.Category, description.CategoryOrder != 0 ? description.CategoryOrder : 100);
        }
        List<(string Key, string Category, int Order)> entries = [];
        foreach (string key in _context.Document.Scene.ComponentRegistry.RegisteredKeys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
        {
            if (!key.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;
            Type? type = _context.Document.Scene.ComponentRegistry.GetRegisteredType(key);
            if (type is null || gameObject.GetComponent(type) is not null)
                continue;
            InspectorCategoryAttribute? category = type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true);
            int order = category?.Order ?? 0;
            string name = category?.Name ?? string.Empty;
            if (scriptCategories.TryGetValue(key, out (string Category, int Order) custom))
            {
                name = custom.Category;
                order = custom.Order;
            }
            if (name.Length == 0)
            {
                name = "Other";
                order = int.MaxValue;
            }
            entries.Add((key, name, order));
        }
        foreach (IGrouping<string, (string Key, string Category, int Order)> group in entries
            .GroupBy(entry => entry.Category)
            .OrderBy(group => group.Max(entry => entry.Order))
            .ThenBy(group => group.Key, StringComparer.Ordinal))
        {
            List<(string Key, string Category, int Order)> items = [.. group.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)];
            if (items.Count == 0)
                continue;
            if (search.Length > 0)
            {
                foreach ((string key, _, _) in items)
                    DrawComponentMenuItem(gameObject, key);
                continue;
            }
            if (!ImGui.BeginMenu($"{group.Key}##category"))
                continue;
            foreach ((string key, _, _) in items)
                DrawComponentMenuItem(gameObject, key);
            ImGui.EndMenu();
        }
        ImGui.EndPopup();
    }

    private void DrawComponentMenuItem(GameObject gameObject, string key)
    {
        if (ImGui.MenuItem(key))
            AddComponent(gameObject.Id, key);
    }

    private void AddComponent(Guid objectId, string componentKey)
    {
        SceneDocument document = _context.Document;
        document.Execute(new SnapshotCommand("Add Component", document, () =>
        {
            GameObject current = document.Scene.FindById(objectId)
                ?? throw new InvalidOperationException("The GameObject no longer exists.");
            current.AddComponent(componentKey);
        }), false);
    }

    private void RemoveComponent(Guid objectId, Guid componentId)
    {
        SceneDocument document = _context.Document;
        document.Execute(new SnapshotCommand("Remove Component", document, () =>
        {
            GameObject current = document.Scene.FindById(objectId)
                ?? throw new InvalidOperationException("The GameObject no longer exists.");
            Component? component = document.Scene.FindComponentById(componentId);
            if (component is not null)
                current.RemoveComponent(component);
        }), false);
    }

    private static bool DragVector3(string label, ref Vector3 value, float speed)
    {
        NumericsVector3 vector = new(value.X, value.Y, value.Z);
        InspectorEditing.PrepareField(label);
        bool changed = ImGui.DragFloat3($"##{label}", ref vector, speed);
        if (changed)
            value = new Vector3(vector.X, vector.Y, vector.Z);
        return changed;
    }
}
