using Engine.Assets;
using Engine.Editor.Documents;
using Engine.Editor.DragDrop;
using Engine.Rendering;
using Engine.Scene;
using Camera = Engine.Scene.Camera;
using Light = Engine.Scene.Light;
using ImGuiNET;

namespace Engine.Editor.Panels;

public sealed class HierarchyPanel : EditorPanel
{
    private static readonly (string Name, string Key)[] Primitives =
    [
        ("Cube", "unit_box"),
        ("Sphere", "sphere"),
        ("Capsule", "capsule"),
        ("Cylinder", "cylinder"),
        ("Plane", "plane"),
    ];
    private readonly EditorContext _context;
    private readonly EditorIcons _icons;
    private readonly HashSet<Guid> _matching = [];
    private string _search = string.Empty;
    private Guid? _renamingId;
    private string _renameBuffer = string.Empty;
    private bool _focusRename;
    private Guid? _lastSelectedId;
    private readonly HashSet<Guid> _pendingExpand = [];
    private Guid? _pressedId;
    private bool _draggingRow;
    private bool _expandGroups;

    public override string Title => "Hierarchy";

    public HierarchyPanel(EditorContext context, Func<string, IntPtr>? icons = null)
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
        DrawToolbar();
        SceneDocument document = _context.Document;
        TrackSelectionExpansion(document);
        (GameObject[] sceneRoots, GameObject[] persistentRoots) = document.GetHierarchyRoots();
        string search = _search.Trim();
        _matching.Clear();
        if (search.Length != 0)
        {
            foreach (GameObject root in sceneRoots.Concat(persistentRoots))
                CollectMatches(root, search);
        }
        DrawRootGroup("Scene", document.Scene.Name, sceneRoots, search.Length != 0);
        if (persistentRoots.Length != 0)
            DrawRootGroup("Persistent", "Dont Destroy On Load", persistentRoots, search.Length != 0);
        if (search.Length != 0 && _matching.Count == 0)
            ImGui.TextDisabled("No matching objects");
        _expandGroups = false;
        if (ImGui.BeginDragDropTarget())
        {
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid id)
                _context.Hierarchy.Reparent(document.Scene.FindById(id), null);
            ImGui.EndDragDropTarget();
        }
        if (ImGui.BeginPopupContextWindow("HierarchyContext", ImGuiPopupFlags.MouseButtonRight | ImGuiPopupFlags.NoOpenOverItems))
        {
            DrawCreateMenu(null);
            ImGui.EndPopup();
        }
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            _pressedId = null;
            _draggingRow = false;
        }
        ImGui.End();
    }

    public void BeginRenameSelected()
    {
        if (_context.Document.SelectedObject is { } selected)
            BeginRename(selected);
    }

    private void DrawToolbar()
    {
        GameObject? selected = _context.Document.SelectedObject;
        if (_icons.Button("ios-add", "Create Object"))
            ImGui.OpenPopup("CreateObject");
        if (ImGui.BeginPopup("CreateObject"))
        {
            DrawCreateMenu(selected);
            ImGui.EndPopup();
        }
        ImGui.SameLine(0f, 4f);
        if (ImGui.Button("Actions"))
            ImGui.OpenPopup("HierarchyActions");
        if (ImGui.BeginPopup("HierarchyActions"))
        {
            ImGui.BeginDisabled(selected is null);
            if (ImGui.MenuItem("Duplicate", "Ctrl+D"))
                _context.Hierarchy.Duplicate(selected);
            if (ImGui.MenuItem("Delete", "Delete"))
                _context.Hierarchy.Delete(selected);
            ImGui.EndDisabled();
            ImGui.EndPopup();
        }
        _icons.Inline("ios-search");
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##HierarchySearch", "Search objects or components", ref _search, 192);
        ImGui.Spacing();
        ImGui.Separator();
    }

    private void TrackSelectionExpansion(SceneDocument document)
    {
        Guid? selected = document.SelectedObjectId;
        if (selected == _lastSelectedId)
            return;
        _lastSelectedId = selected;
        _expandGroups = selected is not null;
        _pendingExpand.Clear();
        if (selected is not { } id)
            return;
        for (GameObject? current = document.Scene.FindById(id)?.Parent; current is not null; current = current.Parent)
            _pendingExpand.Add(current.Id);
    }

    private void DrawRootGroup(string id, string label, GameObject[] roots, bool searching)
    {
        ImGui.PushID(id);
        if (_expandGroups || searching)
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        bool open = ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.FramePadding);
        if (ImGui.BeginDragDropTarget())
        {
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid objectId)
                _context.Hierarchy.Reparent(_context.Document.Scene.FindById(objectId), null);
            ImGui.EndDragDropTarget();
        }
        if (open)
        {
            foreach (GameObject root in roots)
                DrawObjectNode(root, searching);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private bool CollectMatches(GameObject gameObject, string search)
    {
        bool matches = gameObject.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || gameObject.Components.Any(component => component.ComponentTypeName.Contains(search, StringComparison.OrdinalIgnoreCase));
        foreach (GameObject child in gameObject.Children)
            matches |= CollectMatches(child, search);
        if (matches)
            _matching.Add(gameObject.Id);
        return matches;
    }

    private void DrawObjectNode(GameObject gameObject, bool searching)
    {
        if (searching && !_matching.Contains(gameObject.Id))
            return;
        SceneDocument document = _context.Document;
        ImGui.PushID(gameObject.Id.ToString("N"));
        if (_renamingId == gameObject.Id)
        {
            if (_focusRename)
            {
                ImGui.SetKeyboardFocusHere();
                _focusRename = false;
            }
            bool submitted = ImGui.InputText("##Rename", ref _renameBuffer, 256, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            bool cancel = ImGui.IsKeyPressed(ImGuiKey.Escape);
            if (submitted)
            {
                _context.Hierarchy.Rename(gameObject, _renameBuffer);
                _renamingId = null;
            }
            else if (cancel)
            {
                _renamingId = null;
            }
            else if (ImGui.IsItemDeactivated())
            {
                _context.Hierarchy.Rename(gameObject, _renameBuffer);
                _renamingId = null;
            }
            ImGui.PopID();
            return;
        }

        ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.OpenOnArrow
            | ImGuiTreeNodeFlags.SpanAvailWidth
            | ImGuiTreeNodeFlags.FramePadding;
        if (document.SelectedObjectId == gameObject.Id)
            flags |= ImGuiTreeNodeFlags.Selected;
        if (gameObject.Children.Count == 0)
            flags |= ImGuiTreeNodeFlags.Leaf;
        if (_pendingExpand.Remove(gameObject.Id) || searching)
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        float labelX = ImGui.GetCursorScreenPos().X + ImGui.GetTreeNodeToLabelSpacing();
        bool treeOpen = ImGui.TreeNodeEx("##Node", flags);
        bool active = gameObject.IsActiveInHierarchy;
        _icons.DrawRowLabel(EditorIcons.ForObject(gameObject), gameObject.Name, labelX, active);
        DrawRowTooltip(gameObject, active);
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _pressedId = ImGui.IsItemToggledOpen() ? null : gameObject.Id;
        if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Left)
            && !_draggingRow && _pressedId == gameObject.Id)
        {
            _context.SelectScene();
            document.Select(gameObject);
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            BeginRename(gameObject);
        if (ImGui.BeginDragDropSource())
        {
            _draggingRow = true;
            ImGuiDragPayloads.SetGameObject(gameObject.Id);
            ImGui.TextUnformatted(gameObject.Name);
            ImGui.EndDragDropSource();
        }
        if (ImGui.BeginDragDropTarget())
        {
            Guid? dropped = ImGuiDragPayloads.AcceptGameObject();
            if (dropped is Guid id)
                _context.Hierarchy.Reparent(document.Scene.FindById(id), gameObject);
            ImGui.EndDragDropTarget();
        }
        DrawContextMenu(gameObject);
        if (treeOpen)
        {
            foreach (GameObject child in gameObject.Children.ToArray())
                DrawObjectNode(child, searching);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private static void DrawRowTooltip(GameObject gameObject, bool active)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayNormal) && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(gameObject.Name);
            if (gameObject.Components.Count != 0)
                ImGui.TextDisabled(string.Join(" · ", gameObject.Components.Select(component => component.ComponentTypeName)));
            if (!active)
                ImGui.TextDisabled("Inactive");
            ImGui.EndTooltip();
        }
    }

    private void DrawContextMenu(GameObject gameObject)
    {
        if (!ImGui.BeginPopupContextItem("ObjectContext"))
            return;
        _context.Document.Select(gameObject);
        if (ImGui.BeginMenu("Create Child"))
        {
            DrawCreateMenu(gameObject);
            ImGui.EndMenu();
        }
        ImGui.Separator();
        if (ImGui.MenuItem("Rename", "F2"))
            BeginRename(gameObject);
        if (ImGui.MenuItem("Duplicate", "Ctrl+D"))
            _context.Hierarchy.Duplicate(gameObject);
        if (ImGui.MenuItem("Delete", "Delete"))
            _context.Hierarchy.Delete(gameObject);
        ImGui.EndPopup();
    }

    private void DrawCreateMenu(GameObject? parent)
    {
        if (ImGui.MenuItem("Create Empty"))
            Create(parent, "GameObject");
        if (ImGui.BeginMenu("3D Object"))
        {
            foreach ((string name, string key) in Primitives)
            {
                if (ImGui.MenuItem(name))
                    Create(parent, name, gameObject => gameObject.AddComponent<MeshRenderer>().ResourceKey = PrimitiveMeshAssets.EngineKey(key));
            }
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem("Camera"))
            Create(parent, "Camera", gameObject => gameObject.AddComponent<Camera>());
        if (ImGui.BeginMenu("Light"))
        {
            if (ImGui.MenuItem("Directional Light"))
                Create(parent, "Directional Light", gameObject => gameObject.AddComponent<Light>().Kind = LightKind.Directional);
            if (ImGui.MenuItem("Point Light"))
                Create(parent, "Point Light", gameObject => gameObject.AddComponent<Light>().Kind = LightKind.Point);
            if (ImGui.MenuItem("Spot Light"))
                Create(parent, "Spot Light", gameObject => gameObject.AddComponent<Light>().Kind = LightKind.Spot);
            ImGui.EndMenu();
        }
    }

    private void Create(GameObject? parent, string name, Action<GameObject>? initialize = null)
    {
        _context.SelectScene();
        _context.Hierarchy.Create(name, parent, initialize);
    }

    private void BeginRename(GameObject gameObject)
    {
        _renamingId = gameObject.Id;
        _renameBuffer = gameObject.Name;
        _focusRename = true;
    }
}
