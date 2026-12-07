using System.Globalization;
using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Documents;
using Engine.Editor.Editing;
using Engine.Mathematics;
using Engine.Scene;
using ImGuiNET;
using NumericsVector2 = System.Numerics.Vector2;

namespace Engine.Editor.Panels;

internal sealed class AnimationGraphPanel : EditorPanel
{
    private const float NodeWidth = 184f;
    private const float NodeHeight = 62f;
    private const float SideWidth = 232f;
    private const float GridStep = 20f;
    private const float TypeColumnWidth = 132f;

    private static readonly (AnimationGraphNodeType Type, string Label)[] NodeKinds =
    [
        (AnimationGraphNodeType.Clip, "Clip"),
        (AnimationGraphNodeType.Blend2, "Blend 2"),
        (AnimationGraphNodeType.Blend3, "Blend 3"),
        (AnimationGraphNodeType.Add2, "Additive"),
        (AnimationGraphNodeType.OneShot, "One Shot"),
        (AnimationGraphNodeType.TimeScale, "Time Scale"),
        (AnimationGraphNodeType.TimeSeek, "Time Seek"),
        (AnimationGraphNodeType.BlendSpace1D, "Blend Space 1D"),
        (AnimationGraphNodeType.BlendSpace2D, "Blend Space 2D"),
        (AnimationGraphNodeType.StateMachine, "State Machine"),
        (AnimationGraphNodeType.Output, "Output"),
    ];

    private readonly EditorContext _context;
    private NumericsVector2 _pan = new(24f, 24f);
    private float _zoom = 1f;
    private int _dragNode = -1;
    private NumericsVector2 _dragOffset;
    private int _linkFrom = -1;
    private NumericsVector2 _linkTo;
    private AnimationLibraryAsset? _dragSnapshot;
    private bool _showGrid = true;

    public AnimationGraphPanel(EditorContext context) => _context = context;

    public override string Title => "Animation Graph";

    private AnimationLibraryDocument? Document => _context.SelectedLibrary;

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
        if (Document is not { } document)
        {
            ImGui.TextWrapped("Select an .animlib asset in the project browser to edit its animation graph.");
            ImGui.End();
            return;
        }

        DrawToolbar(document);
        ImGui.Separator();

        if (ImGui.BeginChild("##graph-layers", new NumericsVector2(SideWidth, 0f), ImGuiChildFlags.Borders))
            DrawLayers(document);
        ImGui.EndChild();
        ImGui.SameLine();

        float inspectorWidth = MathF.Min(SideWidth, MathF.Max(180f, ImGui.GetContentRegionAvail().X * 0.34f));
        if (ImGui.BeginChild("##graph-canvas", new NumericsVector2(-inspectorWidth - ImGui.GetStyle().ItemSpacing.X, 0f), ImGuiChildFlags.Borders))
            DrawCanvas(document);
        ImGui.EndChild();
        _inspectorWidth = inspectorWidth;
        ImGui.SameLine();
        if (ImGui.BeginChild("##graph-inspector", new NumericsVector2(inspectorWidth, 0f), ImGuiChildFlags.Borders))
            DrawInspector(document);
        ImGui.EndChild();

        ImGui.End();
    }

    private float _inspectorWidth = SideWidth;

    private void DrawToolbar(AnimationLibraryDocument document)
    {
        if (ImGui.Button("Save"))
            Save(document);
        ImGui.SameLine();
        ImGui.BeginDisabled(!document.History.CanUndo);
        if (ImGui.Button("Undo"))
            document.History.Undo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!document.History.CanRedo);
        if (ImGui.Button("Redo"))
            document.History.Redo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Add Node"))
            ImGui.OpenPopup("##add-node");
        if (ImGui.BeginPopup("##add-node"))
        {
            foreach ((AnimationGraphNodeType type, string label) in NodeKinds)
            {
                if (ImGui.MenuItem(label))
                    AddNode(document, type);
            }
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.Checkbox("Grid", ref _showGrid);
        ImGui.SameLine();
        if (ImGui.Button("Reset View"))
        {
            _pan = new NumericsVector2(24f, 24f);
            _zoom = 1f;
        }
        ImGui.SameLine();
        ImGui.TextDisabled(document.HasExternalConflict
            ? "file changed on disk"
            : document.IsDirty ? "unsaved changes" : document.Path);
    }

    private void DrawLayers(AnimationLibraryDocument document)
    {
        ImGui.TextUnformatted("Layers");
        ImGui.Separator();
        for (int index = 0; index < document.LayerCount; index++)
        {
            string name = index == 0 ? "Base" : document.Layer(index)?.Name ?? "Layer";
            if (index == 0)
                ImGui.TextUnformatted(name);
            else if (ImGui.Selectable($"{name}  ({(document.Layer(index)!.BlendMode == AnimationLayerBlendMode.Additive ? "add" : "override")})", document.SelectedLayer == index))
                document.SelectedLayer = index;
            if (ImGui.IsItemClicked() && index == 0)
                document.SelectedLayer = 0;
        }
        ImGui.Separator();
        if (ImGui.Button("Add Override"))
        {
            AnimationGraphEditing.AddLayer(document, "Layer", AnimationLayerBlendMode.Override);
            document.SelectedLayer = document.LayerCount - 1;
        }
        if (ImGui.Button("Add Additive"))
        {
            AnimationGraphEditing.AddLayer(document, "Layer", AnimationLayerBlendMode.Additive);
            document.SelectedLayer = document.LayerCount - 1;
        }
        if (document.SelectedLayer > 0)
        {
            if (ImGui.Button("Remove"))
            {
                AnimationGraphEditing.RemoveLayer(document, document.SelectedLayer);
                document.SelectLayer(document.LayerCount - 1);
            }
        }

        if (document.SelectedLayer > 0 && document.Layer(document.SelectedLayer) is { } layer)
        {
            ImGui.Separator();
            ImGui.TextUnformatted("Layer");
            int selected = document.SelectedLayer;
            string name = layer.Name;
            if (ImGui.InputText("Name##layer", ref name, 96))
                AnimationGraphEditing.EditLayer(document, selected, "Layer Name", target => target.Name = name);
            bool enabled = layer.Enabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
                AnimationGraphEditing.EditLayer(document, selected, "Layer Enabled", target => target.Enabled = enabled);
            float weight = layer.Weight;
            if (ImGui.SliderFloat("Weight", ref weight, 0f, 1f))
                AnimationGraphEditing.EditLayer(document, selected, "Layer Weight", target => target.Weight = weight);
            int mode = (int)layer.BlendMode;
            if (ImGui.Combo("Blend", ref mode, ["Override", "Additive"], 2))
                AnimationGraphEditing.EditLayer(document, selected, "Layer Blend", target => target.BlendMode = (AnimationLayerBlendMode)mode);
            ImGui.TextUnformatted("Mask");
            ImGui.SameLine();
            ImGui.TextDisabled(layer.MaskJoints.Length == 0 ? "whole skeleton" : $"{layer.MaskJoints.Length} bones");
            if (ImGui.SmallButton("Edit Mask"))
                _maskLayer = document.SelectedLayer;
        }

        if (_maskLayer > 0 && _maskLayer < document.LayerCount && document.Layer(_maskLayer) is { } masked)
            DrawMaskEditor(document, _maskLayer, masked);
        DrawPreview(document);
    }

    private int _maskLayer = -1;

    private void DrawMaskEditor(AnimationLibraryDocument document, int index, AnimationLibraryLayer layer)
    {
        ImGui.Separator();
        ImGui.TextUnformatted("Mask bones");
        HashSet<string> selected = new(layer.MaskJoints, StringComparer.Ordinal);
        List<string> joints = JointNames(document);
        if (joints.Count == 0)
            ImGui.TextDisabled("assign a model with a skeleton to pick bones");
        for (int joint = 0; joint < joints.Count; joint++)
        {
            bool active = selected.Contains(joints[joint]);
            if (!ImGui.Checkbox($"{joints[joint]}##mask{joint}", ref active))
                continue;
            List<string> next = [.. layer.MaskJoints];
            if (active)
                next.Add(joints[joint]);
            else
                next.Remove(joints[joint]);
            AnimationGraphEditing.EditLayer(document, index, "Layer Mask", target => target.MaskJoints = [.. next]);
        }
        if (ImGui.Button("Close Mask"))
            _maskLayer = -1;
    }

    private List<string> JointNames(AnimationLibraryDocument document)
    {
        List<string> names = [];
        foreach (AnimationClipEntry entry in document.Working.Clips)
        {
            if (!_context.Libraries.Exists(entry.Clip))
                continue;
            AnimationClipAsset clip;
            try
            {
                clip = LoadClip(entry.Clip);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
            {
                continue;
            }
            foreach (AnimationTrackAsset track in clip.Tracks)
            {
                if (!string.IsNullOrEmpty(track.JointName) && !names.Contains(track.JointName, StringComparer.Ordinal))
                    names.Add(track.JointName);
            }
            if (names.Count > 0)
                break;
        }
        if (names.Count > 0)
            return names;
        return SceneJointNames();
    }

    private AnimationClipAsset LoadClip(string path) => _context.Clips.Load(new AssetReference(path));

    private List<string> SceneJointNames()
    {
        List<string> names = [];
        if (_context.Document.Scene is not { } scene)
            return names;
        foreach (Engine.Scene.GameObject root in scene.EnumerateHierarchy())
        {
            if (root.GetComponent<AnimationMixer>() is not { } mixer || mixer.Skeleton is not { } skeleton)
                continue;
            foreach (string name in skeleton.JointNames)
                names.Add(name);
            break;
        }
        return names;
    }

    private GameObject? PreviewTarget(AnimationLibraryDocument document)
    {
        if (_context.Document.Scene is not { } scene)
            return null;
        string library = Path.GetRelativePath(_context.AssetsRoot, document.Path).Replace('\\', '/');
        foreach (GameObject root in scene.EnumerateHierarchy())
        {
            if (root.GetComponent<AnimationMixer>() is { } mixer
                && string.Equals(mixer.LibraryAsset, library, StringComparison.OrdinalIgnoreCase))
                return root;
        }
        return null;
    }

    private void DrawPreview(AnimationLibraryDocument document)
    {
        GameObject? target = PreviewTarget(document);
        ImGui.Separator();
        ImGui.TextUnformatted("Preview");
        if (target is null)
        {
            ImGui.TextDisabled("scene has no AnimationTree/Player using this library");
            return;
        }
        AnimationMixer mixer = target.GetComponent<AnimationMixer>()!;
        if (ImGui.Button("Apply To Scene"))
            mixer.ReloadLibraryAsset();
        ImGui.SameLine();
        ImGui.TextDisabled(mixer.Active ? "running" : "inactive");
        if (mixer is AnimationTree tree)
        {
            ImGui.TextDisabled(string.IsNullOrEmpty(tree.CurrentAnimationName) ? "state: <none>" : $"state: {tree.CurrentAnimationName}");
            AnimationNodeStateMachinePlayback? playback = tree.Playback;
            if (playback is not null && tree.StateMachine is { } machine)
            {
                if (playback.IsPlaying)
                {
                    ImGui.TextDisabled($"t = {playback.CurrentPlayPosition:0.00} / {playback.CurrentLength:0.00}");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Stop"))
                        playback.Stop();
                }
                foreach (string state in machine.States.Keys)
                {
                    if (ImGui.SmallButton(state))
                        playback.Travel(state);
                    ImGui.SameLine();
                }
                ImGui.NewLine();
            }
        }
        foreach (string parameter in ParameterNames(document))
        {
            float value = mixer.GetParameter(parameter);
            ImGui.SetNextItemWidth(120f);
            if (ImGui.DragFloat(parameter, ref value, 0.01f, -2f, 8f))
                mixer.SetParameter(parameter, value);
            ImGui.SameLine();
            ImGui.TextDisabled($"curve {mixer.GetCurveValue(parameter):0.00}");
        }
    }

    private static List<string> ParameterNames(AnimationLibraryDocument document)
    {
        List<string> names = [];
        for (int layer = 0; layer < document.LayerCount; layer++)
        {
            if (document.LayerGraph(layer) is not { } graph)
                continue;
            foreach (AnimationGraphNode node in graph.Nodes)
            {
                if (string.IsNullOrEmpty(node.Parameter))
                    continue;
                if (node.Type == AnimationGraphNodeType.Output || node.Type == AnimationGraphNodeType.StateMachine)
                    continue;
                if (!names.Contains(node.Parameter, StringComparer.Ordinal))
                    names.Add(node.Parameter);
            }
            foreach (AnimationGraphNode node in graph.Nodes)
            {
                foreach (AnimationGraphTransition transition in node.Transitions)
                {
                    if (string.IsNullOrEmpty(transition.AdvanceCondition))
                        continue;
                    if (!names.Contains(transition.AdvanceCondition, StringComparer.Ordinal))
                        names.Add(transition.AdvanceCondition);
                }
            }
        }
        return names;
    }

    private void DrawCanvas(AnimationLibraryDocument document)
    {
        AnimationGraph? graph = document.LayerGraph(document.SelectedLayer);
        DrawCanvasToolbar(document, graph);
        NumericsVector2 origin = ImGui.GetCursorScreenPos();
        NumericsVector2 size = ImGui.GetContentRegionAvail();
        size.Y = MathF.Max(size.Y, 120f);
        ImGui.InvisibleButton("##graph-surface", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool hovered = ImGui.IsItemHovered();
        bool active = ImGui.IsItemActive();
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        NumericsVector2 canvasMin = origin;
        NumericsVector2 canvasMax = origin + size;
        draw.PushClipRect(canvasMin, canvasMax, true);

        if (_showGrid)
            DrawGrid(draw, origin, size);

        if (graph is null || graph.Nodes.Count == 0)
        {
            draw.AddText(origin + new NumericsVector2(16f, 16f), ImGui.GetColorU32(EditorTheme.MutedText), "empty graph - use Add Node to build one");
            draw.PopClipRect();
            return;
        }

        HandlePanZoom(hovered, active);
        NumericsVector2 ToScreen(NumericsVector2 graphPosition) => origin + (_pan + graphPosition) * _zoom;
        NumericsVector2 ToGraph(NumericsVector2 screen) => (screen - origin) / _zoom - _pan;

        DrawLinks(draw, graph, ToScreen, document);
        HandleLinkDrag(document, graph, ToScreen, ToGraph, hovered);
        HandleNodeDrag(document, graph, ToScreen, ToGraph, hovered);

        for (int index = 0; index < graph.Nodes.Count; index++)
            DrawNode(draw, graph, index, ToScreen, document);

        draw.PopClipRect();
    }

    private void DrawCanvasToolbar(AnimationLibraryDocument document, AnimationGraph? graph)
    {
        ImGui.TextUnformatted(document.SelectedLayer == 0 ? "Base graph" : $"Layer '{document.LayerName(document.SelectedLayer)}'");
        ImGui.SameLine();
        ImGui.TextDisabled($"root: {(graph is null || string.IsNullOrEmpty(graph.Root) ? "<none>" : graph.Root)}");
        ImGui.SameLine();
        if (graph is not null)
        {
            int count = graph.Nodes.Count;
            ImGui.TextDisabled($"{count.ToString(CultureInfo.InvariantCulture)} nodes");
        }
        if (graph is null)
        {
            if (ImGui.Button("Create Graph"))
                document.SetLayerGraph(document.SelectedLayer, _ => { });
            return;
        }
        if (graph.Nodes.Count > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("Set Root"))
                _pickRoot = true;
        }
        if (_pickRoot)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(150f);
            string current = string.IsNullOrEmpty(graph.Root) ? "<none>" : graph.Root;
            if (ImGui.BeginCombo("##root-pick", current))
            {
                foreach (AnimationGraphNode node in graph.Nodes)
                {
                    if (!ImGui.Selectable(node.Name, string.Equals(node.Name, graph.Root, StringComparison.Ordinal)))
                        continue;
                    AnimationGraphEditing.SetRoot(document, document.SelectedLayer, node.Name);
                    _pickRoot = false;
                }
                ImGui.EndCombo();
            }
        }
    }

    private bool _pickRoot;

    private void DrawGrid(ImDrawListPtr draw, NumericsVector2 origin, NumericsVector2 size)
    {
        NumericsVector2 step = new(GridStep * _zoom, GridStep * _zoom);
        if (step.X < 6f)
            return;
        uint color = ImGui.GetColorU32(new System.Numerics.Vector4(1f, 1f, 1f, 0.04f));
        for (float x = _pan.X % step.X; x < size.X; x += step.X)
            draw.AddLine(origin + new NumericsVector2(x, 0f), origin + new NumericsVector2(x, size.Y), color);
        for (float y = _pan.Y % step.Y; y < size.Y; y += step.Y)
            draw.AddLine(origin + new NumericsVector2(0f, y), origin + new NumericsVector2(size.X, y), color);
    }

    private void HandlePanZoom(bool hovered, bool active)
    {
        if (hovered && ImGui.GetIO().MouseWheel != 0f)
            _zoom = Math.Clamp(_zoom * (1f + ImGui.GetIO().MouseWheel * 0.12f), 0.35f, 2.5f);
        if (active && (ImGui.IsMouseDragging(ImGuiMouseButton.Middle) || ImGui.IsMouseDragging(ImGuiMouseButton.Right)))
            _pan += ImGui.GetIO().MouseDelta / _zoom;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.CloseCurrentPopup();
    }

    private void DrawLinks(ImDrawListPtr draw, AnimationGraph graph, Func<NumericsVector2, NumericsVector2> toScreen, AnimationLibraryDocument document)
    {
        for (int index = 0; index < graph.Nodes.Count; index++)
        {
            AnimationGraphNode node = graph.Nodes[index];
            NumericsVector2 target = toScreen(NodePosition(node));
            uint color = ImGui.GetColorU32(new System.Numerics.Vector4(0.55f, 0.72f, 0.95f, 0.85f));
            foreach (string input in Inputs(node))
                DrawEdge(draw, graph, input, target, color, toScreen, dashed: false);
            foreach (AnimationGraphPoint point in node.Points)
            {
                if (node.Type != AnimationGraphNodeType.StateMachine)
                    continue;
                DrawEdge(draw, graph, point.Node, target, ImGui.GetColorU32(new System.Numerics.Vector4(0.95f, 0.78f, 0.45f, 0.8f)), toScreen, dashed: true);
            }
            if (node.Type == AnimationGraphNodeType.StateMachine)
            {
                foreach (AnimationGraphTransition transition in node.Transitions)
                    DrawEdge(draw, graph, transition.To, toScreen(NodePosition(node)), ImGui.GetColorU32(new System.Numerics.Vector4(0.95f, 0.55f, 0.45f, 0.75f)), toScreen, dashed: true);
            }
        }
        _ = document;
    }

    private void DrawEdge(ImDrawListPtr draw, AnimationGraph graph, string sourceName, NumericsVector2 targetTopLeft, uint color, Func<NumericsVector2, NumericsVector2> toScreen, bool dashed)
    {
        if (graph.Find(sourceName) is not { } source)
            return;
        NumericsVector2 from = toScreen(NodePosition(source)) + new NumericsVector2(NodeWidth * _zoom, NodeHeight * _zoom * 0.5f);
        NumericsVector2 to = targetTopLeft + new NumericsVector2(0f, NodeHeight * _zoom * 0.5f);
        float bend = MathF.Max(24f, MathF.Abs(to.X - from.X) * 0.45f);
        NumericsVector2 controlA = from + new NumericsVector2(bend, 0f);
        NumericsVector2 controlB = to - new NumericsVector2(bend, 0f);
        draw.AddBezierCubic(from, controlA, controlB, to, color, dashed ? 1.4f : 1.8f);
        NumericsVector2 direction = to - controlB;
        float length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        if (length > 1e-3f)
        {
            direction /= length;
            NumericsVector2 normal = new(-direction.Y, direction.X);
            draw.AddTriangleFilled(to, to - direction * 9f + normal * 4.5f, to - direction * 9f - normal * 4.5f, color);
        }
    }

    private void HandleNodeDrag(AnimationLibraryDocument document, AnimationGraph graph, Func<NumericsVector2, NumericsVector2> toScreen, Func<NumericsVector2, NumericsVector2> toGraph, bool hovered)
    {
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && _dragNode < 0 && _linkFrom < 0)
        {
            NumericsVector2 mouse = ImGui.GetIO().MousePos;
            for (int index = graph.Nodes.Count - 1; index >= 0; index--)
            {
                if (!HitNode(graph.Nodes[index], mouse, toScreen))
                    continue;
                if (NearOutputPin(graph.Nodes[index], mouse, toScreen))
                {
                    _linkFrom = index;
                    break;
                }
                _dragNode = index;
                _dragOffset = toGraph(mouse) - NodePosition(graph.Nodes[index]);
                _dragSnapshot = document.Snapshot();
                document.SelectedNode = graph.Nodes[index].Name;
                break;
            }
        }

        if (_dragNode >= 0)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                NumericsVector2 position = toGraph(ImGui.GetIO().MousePos) - _dragOffset;
                graph.Nodes[_dragNode].X = MathF.Round(position.X / GridStep) * GridStep;
                graph.Nodes[_dragNode].Y = MathF.Round(position.Y / GridStep) * GridStep;
            }
            else
            {
                if (_dragSnapshot is { } snapshot)
                    document.PushSnapshot("Move Node", snapshot);
                _dragSnapshot = null;
                _dragNode = -1;
            }
        }
    }

    private void HandleLinkDrag(AnimationLibraryDocument document, AnimationGraph graph, Func<NumericsVector2, NumericsVector2> toScreen, Func<NumericsVector2, NumericsVector2> toGraph, bool hovered)
    {
        if (_linkFrom < 0)
            return;
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        _linkTo = ImGui.GetIO().MousePos;
        if (_linkFrom < graph.Nodes.Count)
        {
            NumericsVector2 from = toScreen(NodePosition(graph.Nodes[_linkFrom])) + new NumericsVector2(NodeWidth * _zoom, NodeHeight * _zoom * 0.5f);
            draw.AddBezierCubic(from, from + new NumericsVector2(40f, 0f), _linkTo - new NumericsVector2(40f, 0f), _linkTo, ImGui.GetColorU32(new System.Numerics.Vector4(0.6f, 0.9f, 0.6f, 0.95f)), 2f);
        }
        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            return;
        string source = graph.Nodes[_linkFrom].Name;
        _linkFrom = -1;
        if (!hovered)
            return;
        for (int index = graph.Nodes.Count - 1; index >= 0; index--)
        {
            AnimationGraphNode target = graph.Nodes[index];
            if (!HitNode(target, ImGui.GetIO().MousePos, toScreen) || string.Equals(target.Name, source, StringComparison.Ordinal))
                continue;
            AnimationGraphEditing.Connect(document, document.SelectedLayer, source, target.Name);
            _ = toGraph;
            return;
        }
    }

    private void DrawNode(ImDrawListPtr draw, AnimationGraph graph, int index, Func<NumericsVector2, NumericsVector2> toScreen, AnimationLibraryDocument document)
    {
        AnimationGraphNode node = graph.Nodes[index];
        NumericsVector2 position = toScreen(NodePosition(node));
        NumericsVector2 size = new(NodeWidth * _zoom, NodeHeight * _zoom);
        if (size.X < 40f)
            return;
        bool selected = string.Equals(node.Name, document.SelectedNode, StringComparison.Ordinal);
        bool root = string.Equals(node.Name, graph.Root, StringComparison.Ordinal);
        uint body = ImGui.GetColorU32(new System.Numerics.Vector4(0.16f, 0.17f, 0.2f, 0.96f));
        uint header = ImGui.GetColorU32(NodeColor(node.Type));
        draw.AddRectFilled(position, position + size, body, 5f);
        draw.AddRectFilled(position, position + new NumericsVector2(size.X, 20f * _zoom), header, 5f, ImDrawFlags.RoundCornersTop);
        draw.AddRect(position, position + size, selected
            ? ImGui.GetColorU32(new System.Numerics.Vector4(1f, 0.85f, 0.35f, 1f))
            : ImGui.GetColorU32(new System.Numerics.Vector4(0f, 0f, 0f, 0.65f)), 5f, ImDrawFlags.None, selected ? 2.4f : 1.2f);
        if (_zoom < 0.55f)
            return;

        string title = root ? $"* {node.Name}" : node.Name;
        draw.AddText(position + new NumericsVector2(7f, 2f) * _zoom, ImGui.GetColorU32(new System.Numerics.Vector4(0.05f, 0.06f, 0.08f, 1f)), title);
        string subtitle = NodeSubtitle(node);
        draw.AddText(position + new NumericsVector2(7f, 24f) * _zoom, ImGui.GetColorU32(EditorTheme.MutedText), subtitle);
        NumericsVector2 pin = position + new NumericsVector2(NodeWidth * _zoom - 7f, NodeHeight * _zoom * 0.5f);
        draw.AddCircleFilled(pin, 5f * MathF.Max(0.6f, _zoom), ImGui.GetColorU32(new System.Numerics.Vector4(0.65f, 0.9f, 0.65f, 1f)));
    }

    private static NumericsVector2 NodePosition(AnimationGraphNode node) => new(node.X, node.Y);

    private static bool HitNode(AnimationGraphNode node, NumericsVector2 mouse, Func<NumericsVector2, NumericsVector2> toScreen)
    {
        NumericsVector2 position = toScreen(NodePosition(node));
        NumericsVector2 size = new(NodeWidth, NodeHeight);
        NumericsVector2 local = mouse - position;
        return local.X >= 0f && local.Y >= 0f && local.X <= size.X && local.Y <= size.Y;
    }

    private bool NearOutputPin(AnimationGraphNode node, NumericsVector2 mouse, Func<NumericsVector2, NumericsVector2> toScreen)
    {
        NumericsVector2 pin = toScreen(NodePosition(node)) + new NumericsVector2(NodeWidth * _zoom, NodeHeight * _zoom * 0.5f);
        float radius = MathF.Max(10f, 12f * _zoom);
        return (mouse - pin).LengthSquared() <= radius * radius;
    }

    private static string NodeSubtitle(AnimationGraphNode node) => node.Type switch
    {
        AnimationGraphNodeType.Clip => string.IsNullOrEmpty(node.Animation) ? "no animation" : node.Animation,
        AnimationGraphNodeType.Blend2 or AnimationGraphNodeType.Blend3 or AnimationGraphNodeType.Add2 or AnimationGraphNodeType.TimeScale or AnimationGraphNodeType.TimeSeek =>
            string.IsNullOrEmpty(node.Parameter) ? $"value {node.Value:0.##}" : node.Parameter,
        AnimationGraphNodeType.BlendSpace1D or AnimationGraphNodeType.BlendSpace2D => $"{node.Points.Count} points",
        AnimationGraphNodeType.StateMachine => $"{node.Points.Count} states, {node.Transitions.Count} transitions",
        AnimationGraphNodeType.OneShot => $"fire: {node.FireParameter}",
        _ => string.Empty,
    };

    private static System.Numerics.Vector4 NodeColor(AnimationGraphNodeType type) => type switch
    {
        AnimationGraphNodeType.Clip => new System.Numerics.Vector4(0.31f, 0.46f, 0.68f, 1f),
        AnimationGraphNodeType.Output => new System.Numerics.Vector4(0.32f, 0.6f, 0.36f, 1f),
        AnimationGraphNodeType.StateMachine => new System.Numerics.Vector4(0.62f, 0.45f, 0.3f, 1f),
        AnimationGraphNodeType.BlendSpace1D or AnimationGraphNodeType.BlendSpace2D => new System.Numerics.Vector4(0.44f, 0.36f, 0.62f, 1f),
        AnimationGraphNodeType.Add2 => new System.Numerics.Vector4(0.58f, 0.38f, 0.5f, 1f),
        AnimationGraphNodeType.OneShot => new System.Numerics.Vector4(0.6f, 0.52f, 0.28f, 1f),
        _ => new System.Numerics.Vector4(0.35f, 0.4f, 0.48f, 1f),
    };

    private void DrawInspector(AnimationLibraryDocument document)
    {
        AnimationGraph? graph = document.LayerGraph(document.SelectedLayer);
        if (graph is null || graph.Nodes.Count == 0)
        {
            ImGui.TextDisabled("no node selected");
            return;
        }
        AnimationGraphNode? node = graph.Find(document.SelectedNode) ?? graph.Nodes[0];
        document.SelectedNode = node.Name;
        int layer = document.SelectedLayer;
        string nodeName = node.Name;

        void EditNode(string label, Action<AnimationGraphNode> edit) =>
            AnimationGraphEditing.EditNode(document, layer, nodeName, label, edit);

        ImGui.TextUnformatted(node.Name);
        ImGui.TextDisabled(node.Type.ToString());
        ImGui.Separator();

        string name = node.Name;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("##node-name", ref name, 64))
            AnimationGraphEditing.RenameNode(document, layer, nodeName, name);

        ImGui.SetNextItemWidth(TypeColumnWidth);
        int typeValue = Math.Max(0, Array.FindIndex(NodeKinds, kind => kind.Type == node.Type));
        if (ImGui.Combo("Type", ref typeValue, [.. NodeKinds.Select(kind => kind.Label)], NodeKinds.Length))
            EditNode("Node Type", target => target.Type = NodeKinds[typeValue].Type);

        switch (node.Type)
        {
            case AnimationGraphNodeType.Clip:
                DrawClipInspector(document, graph, node, EditNode);
                break;
            case AnimationGraphNodeType.Blend2:
            case AnimationGraphNodeType.Blend3:
            case AnimationGraphNodeType.Add2:
                DrawParameterInspector(document, graph, node, EditNode, blend3: node.Type == AnimationGraphNodeType.Blend3);
                break;
            case AnimationGraphNodeType.TimeScale:
            case AnimationGraphNodeType.TimeSeek:
                DrawClockInspector(node, EditNode);
                break;
            case AnimationGraphNodeType.OneShot:
                DrawOneShotInspector(document, graph, node, EditNode);
                break;
            case AnimationGraphNodeType.BlendSpace1D:
            case AnimationGraphNodeType.BlendSpace2D:
                DrawBlendSpaceInspector(document, graph, node, EditNode);
                break;
            case AnimationGraphNodeType.StateMachine:
                DrawStateMachineInspector(document, graph, node, EditNode);
                break;
            case AnimationGraphNodeType.Output:
                DrawInputPicker(document, graph, node, EditNode, "Input", target => target.In, (target, value) => target.In = value);
                break;
        }

        ImGui.Separator();
        if (node.Type != AnimationGraphNodeType.Output)
        {
            if (ImGui.Button("Set as Root"))
                AnimationGraphEditing.SetRoot(document, layer, nodeName);
            ImGui.SameLine();
        }
        if (ImGui.Button("Duplicate"))
            AnimationGraphEditing.DuplicateNode(document, layer, nodeName);
        ImGui.SameLine();
        if (ImGui.Button("Delete"))
        {
            AnimationGraphEditing.RemoveNode(document, layer, nodeName);
            document.SelectedNode = string.Empty;
        }
    }

    private void DrawClipInspector(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit)
    {
        List<string> animations = [];
        if (_context.ModelAssets is { } assets)
        {
            foreach (string name in document.Working.Clips.Select(clip => clip.Name))
                animations.Add(name);
            _ = assets;
        }
        if (!string.IsNullOrEmpty(node.Animation) && !animations.Contains(node.Animation, StringComparer.Ordinal))
            animations.Add(node.Animation);
        if (animations.Count == 0)
        {
            ImGui.TextDisabled("library has no clips");
        }
        else
        {
            int current = Math.Max(0, animations.FindIndex(name => string.Equals(name, node.Animation, StringComparison.Ordinal)));
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.Combo("##clip", ref current, [.. animations], animations.Count))
            {
                string chosen = animations[current];
                edit("Clip", target => target.Animation = chosen);
            }
        }
        bool loop = node.Loop;
        if (ImGui.Checkbox("Loop", ref loop))
            edit("Loop", target => target.Loop = loop);
    }

    private void DrawParameterInspector(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit, bool blend3)
    {
        DrawInputPicker(document, graph, node, edit, "In", target => target.In, (target, value) => target.In = value);
        DrawInputPicker(document, graph, node, edit, blend3 ? "In B" : "Blend", target => target.Blend, (target, value) => target.Blend = value);
        if (blend3)
            DrawInputPicker(document, graph, node, edit, "In C", target => target.InC, (target, value) => target.InC = value);
        string parameter = node.Parameter;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("Parameter", ref parameter, 128))
            edit("Parameter", target => target.Parameter = parameter);
        float value = node.Value;
        if (ImGui.DragFloat("Default", ref value, 0.01f, -2f, 2f))
            edit("Default Value", target => target.Value = value);
    }

    private void DrawClockInspector(AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit)
    {
        string parameter = node.Parameter;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("Parameter", ref parameter, 128))
            edit("Parameter", target => target.Parameter = parameter);
        float value = node.Value;
        if (ImGui.DragFloat("Default", ref value, 0.01f, -10f, 10f))
            edit("Default Value", target => target.Value = value);
    }

    private void DrawOneShotInspector(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit)
    {
        DrawInputPicker(document, graph, node, edit, "Clip", target => target.In, (target, value) => target.In = value);
        string fire = node.FireParameter;
        if (ImGui.InputText("Fire", ref fire, 96))
            edit("Fire Parameter", target => target.FireParameter = fire);
        string active = node.ActiveParameter;
        if (ImGui.InputText("Active", ref active, 96))
            edit("Active Parameter", target => target.ActiveParameter = active);
        float fadeIn = node.FadeIn;
        if (ImGui.DragFloat("Fade In", ref fadeIn, 0.01f, 0f, 4f))
            edit("Fade In", target => target.FadeIn = fadeIn);
        float fadeOut = node.FadeOut;
        if (ImGui.DragFloat("Fade Out", ref fadeOut, 0.01f, 0f, 4f))
            edit("Fade Out", target => target.FadeOut = fadeOut);
        bool restart = node.AutoRestart;
        if (ImGui.Checkbox("Auto Restart", ref restart))
            edit("Auto Restart", target => target.AutoRestart = restart);
    }

    private void DrawBlendSpaceInspector(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit)
    {
        string parameter = node.Parameter;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("Parameter", ref parameter, 128))
            edit("Parameter", target => target.Parameter = parameter);
        if (node.Type == AnimationGraphNodeType.BlendSpace2D)
        {
            ImGui.TextWrapped("Parameters: X uses the name above; Y uses the same name with _y appended.");
            float x = node.Value;
            if (ImGui.DragFloat("Default X", ref x, 0.05f))
                edit("Default X", target => target.Value = x);
            float y = node.ValueY ?? node.Value;
            if (ImGui.DragFloat("Default Y", ref y, 0.05f))
                edit("Default Y", target => target.ValueY = y);
            int mode = (int)node.BlendMode;
            if (ImGui.Combo("Mode", ref mode, ["Interpolated", "Discrete", "Carry"], 3))
                edit("Blend Mode", target => target.BlendMode = (AnimationBlendSpace2DBlendMode)mode);
        }
        ImGui.TextUnformatted("Points");
        for (int index = 0; index < node.Points.Count; index++)
        {
            AnimationGraphPoint point = node.Points[index];
            int pointIndex = index;
            ImGui.PushID(index);
            string current = string.IsNullOrEmpty(point.Node) ? "<none>" : point.Node;
            ImGui.SetNextItemWidth(TypeColumnWidth);
            if (ImGui.BeginCombo("##point-node", current))
            {
                foreach (AnimationGraphNode candidate in graph.Nodes)
                {
                    if (!ImGui.Selectable(candidate.Name, string.Equals(candidate.Name, point.Node, StringComparison.Ordinal)))
                        continue;
                    string chosen = candidate.Name;
                    edit("Point Node", target => target.Points[pointIndex].Node = chosen);
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (node.Type == AnimationGraphNodeType.BlendSpace2D)
            {
                float x = point.Position2D.X;
                ImGui.SetNextItemWidth(52f);
                if (ImGui.DragFloat("##px", ref x, 0.05f, -8f, 8f))
                    edit("Point X", target => target.Points[pointIndex].Position2D = new Vector2(x, target.Points[pointIndex].Position2D.Y));
                ImGui.SameLine();
                float y = point.Position2D.Y;
                ImGui.SetNextItemWidth(52f);
                if (ImGui.DragFloat("##py", ref y, 0.05f, -8f, 8f))
                    edit("Point Y", target => target.Points[pointIndex].Position2D = new Vector2(target.Points[pointIndex].Position2D.X, y));
            }
            else
            {
                float position = point.Position;
                ImGui.SetNextItemWidth(110f);
                if (ImGui.DragFloat("##p1", ref position, 0.05f, -8f, 8f))
                    edit("Point Position", target => target.Points[pointIndex].Position = position);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("x"))
                edit("Remove Point", target => target.Points.RemoveAt(pointIndex));
            ImGui.PopID();
        }
        if (ImGui.Button("Add Point"))
        {
            edit("Add Point", target => target.Points.Add(new AnimationGraphPoint
            {
                Node = graph.Nodes.FirstOrDefault(candidate => candidate.Type == AnimationGraphNodeType.Clip)?.Name ?? string.Empty,
            }));
        }
    }

    private void DrawStateMachineInspector(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit)
    {
        ImGui.TextUnformatted("States");
        for (int index = 0; index < node.Points.Count; index++)
        {
            AnimationGraphPoint point = node.Points[index];
            int pointIndex = index;
            ImGui.PushID($"state{index}");
            string current = string.IsNullOrEmpty(point.Node) ? "<none>" : point.Node;
            ImGui.SetNextItemWidth(-32f);
            if (ImGui.BeginCombo("##state-node", current))
            {
                foreach (AnimationGraphNode candidate in graph.Nodes)
                {
                    if (!ImGui.Selectable(candidate.Name, string.Equals(candidate.Name, point.Node, StringComparison.Ordinal)))
                        continue;
                    string chosen = candidate.Name;
                    edit("State Node", target => target.Points[pointIndex].Node = chosen);
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("x"))
                edit("Remove State", target => target.Points.RemoveAt(pointIndex));
            ImGui.PopID();
        }
        if (ImGui.Button("Add State"))
        {
            edit("Add State", target => target.Points.Add(new AnimationGraphPoint
            {
                Node = graph.Nodes.FirstOrDefault(candidate => candidate.Type == AnimationGraphNodeType.Clip && !target.Points.Any(point => point.Node == candidate.Name))?.Name ?? string.Empty,
            }));
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Start state");
        ImGui.SetNextItemWidth(-1f);
        int start = Math.Max(0, node.Points.FindIndex(point => string.Equals(point.Node, node.StartState, StringComparison.Ordinal)));
        string[] states = node.Points.Count == 0 ? ["<none>"] : [.. node.Points.Select(point => point.Node)];
        if (ImGui.Combo("##start", ref start, states, states.Length))
        {
            string chosen = node.Points[start].Node;
            edit("Start State", target => target.StartState = chosen);
        }
        bool allowSelf = node.AllowTransitionToSelf;
        if (ImGui.Checkbox("Allow Self Transition", ref allowSelf))
            edit("Allow Self", target => target.AllowTransitionToSelf = allowSelf);
        float crossFade = node.DefaultCrossFadeTime;
        if (ImGui.DragFloat("Default Fade", ref crossFade, 0.01f, 0f, 4f))
            edit("Default Fade", target => target.DefaultCrossFadeTime = crossFade);

        ImGui.Separator();
        ImGui.TextUnformatted("Transitions");
        for (int index = 0; index < node.Transitions.Count; index++)
        {
            AnimationGraphTransition transition = node.Transitions[index];
            int transitionIndex = index;
            ImGui.PushID($"transition{index}");
            ImGui.SetNextItemWidth(74f);
            int from = Math.Max(0, States(node).IndexOf(transition.From));
            if (ImGui.Combo("##from", ref from, [.. States(node)], States(node).Count))
            {
                string chosen = States(node)[from];
                edit("Transition From", target => target.Transitions[transitionIndex].From = chosen);
            }
            ImGui.SameLine();
            ImGui.TextUnformatted("->");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(74f);
            int to = Math.Max(0, States(node).IndexOf(transition.To));
            if (ImGui.Combo("##to", ref to, [.. States(node)], States(node).Count))
            {
                string chosen = States(node)[to];
                edit("Transition To", target => target.Transitions[transitionIndex].To = chosen);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("x"))
                edit("Remove Transition", target => target.Transitions.RemoveAt(transitionIndex));
            ImGui.SetNextItemWidth(74f);
            float xfade = transition.XfadeTime;
            if (ImGui.DragFloat("Fade", ref xfade, 0.01f, 0f, 4f))
                edit("Transition Fade", target => target.Transitions[transitionIndex].XfadeTime = xfade);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(96f);
            int switchMode = (int)transition.SwitchMode;
            if (ImGui.Combo("##switch", ref switchMode, ["Immediate", "Sync", "At End"], 3))
                edit("Switch Mode", target => target.Transitions[transitionIndex].SwitchMode = (AnimationNodeStateMachineSwitchMode)switchMode);
            ImGui.SetNextItemWidth(96f);
            int advance = (int)transition.AdvanceMode;
            if (ImGui.Combo("##advance", ref advance, ["Disabled", "Enabled", "Auto"], 3))
                edit("Advance Mode", target => target.Transitions[transitionIndex].AdvanceMode = (AnimationNodeStateMachineAdvanceMode)advance);
            string condition = transition.AdvanceCondition;
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.InputText("Condition", ref condition, 128))
                edit("Advance Condition", target => target.Transitions[transitionIndex].AdvanceCondition = condition);
            bool reset = transition.Reset;
            if (ImGui.Checkbox("Reset", ref reset))
                edit("Transition Reset", target => target.Transitions[transitionIndex].Reset = reset);
            ImGui.SameLine();
            int priority = transition.Priority;
            ImGui.SetNextItemWidth(64f);
            if (ImGui.InputInt("Priority", ref priority))
                edit("Transition Priority", target => target.Transitions[transitionIndex].Priority = priority);
            ImGui.PopID();
            ImGui.Separator();
        }
        if (ImGui.Button("Add Transition") && States(node).Count > 0)
        {
            List<string> statesList = States(node);
            edit("Add Transition", target => target.Transitions.Add(new AnimationGraphTransition
            {
                From = statesList[0],
                To = statesList.Count > 1 ? statesList[1] : statesList[0],
            }));
        }
    }

    private static List<string> States(AnimationGraphNode node) =>
        node.Points.Count == 0 ? ["<none>"] : [.. node.Points.Select(point => point.Node)];

    private void DrawInputPicker(AnimationLibraryDocument document, AnimationGraph graph, AnimationGraphNode node, Action<string, Action<AnimationGraphNode>> edit, string label, Func<AnimationGraphNode, string> read, Action<AnimationGraphNode, string> write)
    {
        string current = read(node);
        ImGui.SetNextItemWidth(TypeColumnWidth);
        string display = string.IsNullOrEmpty(current) ? "<none>" : current;
        if (!ImGui.BeginCombo(label, display))
            return;
        if (ImGui.Selectable("<none>", string.IsNullOrEmpty(current)))
            edit(label, target => write(target, string.Empty));
        foreach (AnimationGraphNode candidate in graph.Nodes)
        {
            if (string.Equals(candidate.Name, node.Name, StringComparison.Ordinal))
                continue;
            if (ImGui.Selectable(candidate.Name, string.Equals(candidate.Name, current, StringComparison.Ordinal)))
                edit(label, target => write(target, candidate.Name));
        }
        ImGui.EndCombo();
    }

    private static IEnumerable<string> Inputs(AnimationGraphNode node)
    {
        if (!string.IsNullOrEmpty(node.In))
            yield return node.In;
        if (!string.IsNullOrEmpty(node.Blend))
            yield return node.Blend;
        if (!string.IsNullOrEmpty(node.InC))
            yield return node.InC;
    }

    private void AddNode(AnimationLibraryDocument document, AnimationGraphNodeType type)
    {
        int layer = document.SelectedLayer;
        NumericsVector2 spawn = new(-_pan.X + 120f, -_pan.Y + 120f);
        int index = document.LayerGraph(layer)?.Nodes.Count ?? 0;
        AnimationGraphNode created = AnimationGraphEditing.AddNode(document, layer, type, spawn.X + index * 18f, spawn.Y + index * 18f);
        document.SelectedNode = created.Name;
    }

    private void AddLayer(AnimationLibraryDocument document, AnimationLayerBlendMode mode)
    {
        document.Edit("Add Layer", asset =>
        {
            string name = "Layer";
            int suffix = 1;
            while (asset.Layers.Any(layer => string.Equals(layer.Name, name, StringComparison.Ordinal)))
                name = $"Layer{++suffix}";
            asset.Layers = [.. asset.Layers, new AnimationLibraryLayer { Name = name, BlendMode = mode }];
        });
        document.SelectedLayer = document.LayerCount - 1;
    }

    private void RemoveLayer(AnimationLibraryDocument document)
    {
        int index = document.SelectedLayer;
        if (index <= 0)
            return;
        document.Edit("Remove Layer", asset =>
        {
            List<AnimationLibraryLayer> layers = [.. asset.Layers];
            layers.RemoveAt(index - 1);
            asset.Layers = [.. layers];
        });
        document.SelectLayer(document.LayerCount - 1);
    }

    private void Save(AnimationLibraryDocument document)
    {
        try
        {
            document.Save();
            _context.Error = null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            _context.Error = exception.Message;
        }
    }
}
