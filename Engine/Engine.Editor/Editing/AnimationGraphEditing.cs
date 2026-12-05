using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Documents;

namespace Engine.Editor.Editing;

public static class AnimationGraphEditing
{
    public static AnimationGraph Graph(AnimationLibraryAsset asset, int layer)
    {
        if (layer <= 0)
            return asset.Graph ??= new AnimationGraph();
        return asset.Layers[layer - 1].Graph ??= new AnimationGraph();
    }

    public static void Mutate(AnimationLibraryDocument document, int layer, string label, Action<AnimationGraph> edit) =>
        document.EditGraph(layer, label, edit);

    public static AnimationGraphNode AddNode(AnimationLibraryDocument document, int layer, AnimationGraphNodeType type, float x, float y)
    {
        AnimationGraphNode? created = null;
        document.EditGraph(layer, "Add Node", graph =>
        {
            string name = type.ToString();
            for (int suffix = 1; graph.Find(name) is not null; suffix++)
                name = type + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AnimationGraphNode node = new() { Name = name, Type = type, X = x, Y = y };
            graph.Nodes.Add(node);
            if (string.IsNullOrEmpty(graph.Root) || type == AnimationGraphNodeType.Output)
                graph.Root = name;
            created = node;
        });
        if (created is not null)
            document.SelectedNode = created.Name;
        return created ?? new AnimationGraphNode();
    }

    public static void RemoveNode(AnimationLibraryDocument document, int layer, string name)
    {
        document.EditGraph(layer, "Delete Node", graph =>
        {
            graph.Nodes.RemoveAll(node => string.Equals(node.Name, name, StringComparison.Ordinal));
            foreach (AnimationGraphNode node in graph.Nodes)
            {
                if (string.Equals(node.In, name, StringComparison.Ordinal))
                    node.In = string.Empty;
                if (string.Equals(node.Blend, name, StringComparison.Ordinal))
                    node.Blend = string.Empty;
                if (string.Equals(node.InC, name, StringComparison.Ordinal))
                    node.InC = string.Empty;
                if (string.Equals(node.StartState, name, StringComparison.Ordinal))
                    node.StartState = string.Empty;
                node.Points.RemoveAll(point => string.Equals(point.Node, name, StringComparison.Ordinal));
                node.Transitions.RemoveAll(transition =>
                    string.Equals(transition.From, name, StringComparison.Ordinal)
                    || string.Equals(transition.To, name, StringComparison.Ordinal));
            }
            if (string.Equals(graph.Root, name, StringComparison.Ordinal))
                graph.Root = graph.Nodes.FirstOrDefault(node => node.Type == AnimationGraphNodeType.Output)?.Name ?? string.Empty;
        });
        if (string.Equals(document.SelectedNode, name, StringComparison.Ordinal))
            document.SelectedNode = string.Empty;
    }

    public static void RenameNode(AnimationLibraryDocument document, int layer, string name, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return;
        document.EditGraph(layer, "Rename Node", graph =>
        {
            AnimationGraphNode? node = graph.Find(name);
            if (node is null || string.Equals(name, newName, StringComparison.Ordinal) || graph.Find(newName) is not null)
                return;
            node.Name = newName;
            foreach (AnimationGraphNode other in graph.Nodes)
            {
                if (string.Equals(other.In, name, StringComparison.Ordinal))
                    other.In = newName;
                if (string.Equals(other.Blend, name, StringComparison.Ordinal))
                    other.Blend = newName;
                if (string.Equals(other.InC, name, StringComparison.Ordinal))
                    other.InC = newName;
                if (string.Equals(other.StartState, name, StringComparison.Ordinal))
                    other.StartState = newName;
                foreach (AnimationGraphPoint point in other.Points)
                {
                    if (string.Equals(point.Node, name, StringComparison.Ordinal))
                        point.Node = newName;
                }
                foreach (AnimationGraphTransition transition in other.Transitions)
                {
                    if (string.Equals(transition.From, name, StringComparison.Ordinal))
                        transition.From = newName;
                    if (string.Equals(transition.To, name, StringComparison.Ordinal))
                        transition.To = newName;
                }
            }
            if (string.Equals(graph.Root, name, StringComparison.Ordinal))
                graph.Root = newName;
        });
        if (string.Equals(document.SelectedNode, name, StringComparison.Ordinal))
            document.SelectedNode = newName;
    }

    public static void DuplicateNode(AnimationLibraryDocument document, int layer, string name)
    {
        document.EditGraph(layer, "Duplicate Node", graph =>
        {
            AnimationGraphNode? source = graph.Find(name);
            if (source is null)
                return;
            AnimationGraphNode clone = source.Clone();
            string candidate = name + "Copy";
            for (int suffix = 1; graph.Find(candidate) is not null; suffix++)
                candidate = name + "Copy" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            clone.Name = candidate;
            clone.X += 24f;
            clone.Y += 24f;
            graph.Nodes.Add(clone);
        });
    }

    public static void SetRoot(AnimationLibraryDocument document, int layer, string name) =>
        document.EditGraph(layer, "Set Root", graph => graph.Root = name);

    public static bool Connect(AnimationLibraryDocument document, int layer, string source, string target)
    {
        bool connected = false;
        document.EditGraph(layer, "Connect Node", graph =>
        {
            AnimationGraphNode? node = graph.Find(target);
            if (node is null || string.Equals(source, target, StringComparison.Ordinal))
                return;
            switch (node.Type)
            {
                case AnimationGraphNodeType.StateMachine:
                    if (node.Points.Any(point => string.Equals(point.Node, source, StringComparison.Ordinal)))
                        return;
                    node.Points.Add(new AnimationGraphPoint { Node = source });
                    if (string.IsNullOrEmpty(node.StartState))
                        node.StartState = source;
                    break;
                case AnimationGraphNodeType.Output:
                case AnimationGraphNodeType.TimeScale:
                case AnimationGraphNodeType.TimeSeek:
                case AnimationGraphNodeType.OneShot:
                    node.In = source;
                    break;
                default:
                    if (string.IsNullOrEmpty(node.In))
                        node.In = source;
                    else if (string.IsNullOrEmpty(node.Blend))
                        node.Blend = source;
                    else if (string.IsNullOrEmpty(node.InC))
                        node.InC = source;
                    else
                        node.In = source;
                    break;
            }
            connected = true;
        });
        return connected;
    }

    public static void SetInput(AnimationLibraryDocument document, int layer, string nodeName, bool primary, string value) =>
        document.EditGraph(layer, "Set Input", graph =>
        {
            AnimationGraphNode? node = graph.Find(nodeName);
            if (node is null)
                return;
            if (primary)
                node.In = value;
            else
                node.Blend = value;
        });

    public static void EditNode(AnimationLibraryDocument document, int layer, string nodeName, string label, Action<AnimationGraphNode> edit) =>
        document.EditGraph(layer, label, graph =>
        {
            if (graph.Find(nodeName) is { } node)
                edit(node);
        });

    public static void AddLayer(AnimationLibraryDocument document, string name, AnimationLayerBlendMode mode) =>
        document.Edit("Add Layer", asset =>
        {
            string unique = string.IsNullOrWhiteSpace(name) ? "Layer" : name;
            for (int suffix = 1; asset.Layers.Any(layer => string.Equals(layer.Name, unique, StringComparison.Ordinal)); suffix++)
                unique = name + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            asset.Layers = [.. asset.Layers, new AnimationLibraryLayer { Name = unique, BlendMode = mode }];
        });

    public static void RemoveLayer(AnimationLibraryDocument document, int index)
    {
        if (index <= 0)
            return;
        document.Edit("Remove Layer", asset =>
        {
            List<AnimationLibraryLayer> layers = [.. asset.Layers];
            layers.RemoveAt(index - 1);
            asset.Layers = [.. layers];
        });
    }

    public static void EditLayer(AnimationLibraryDocument document, int index, string label, Action<AnimationLibraryLayer> edit)
    {
        if (index <= 0)
            return;
        document.Edit(label, asset => edit(asset.Layers[index - 1]));
    }

    public static void AddState(AnimationLibraryDocument document, int layer, string machine, string state) =>
        document.EditGraph(layer, "Add State", graph =>
        {
            AnimationGraphNode? node = graph.Find(machine);
            if (node is null || node.Points.Any(point => string.Equals(point.Node, state, StringComparison.Ordinal)))
                return;
            node.Points.Add(new AnimationGraphPoint { Node = state });
            if (string.IsNullOrEmpty(node.StartState))
                node.StartState = state;
        });

    public static void RemoveState(AnimationLibraryDocument document, int layer, string machine, int index) =>
        document.EditGraph(layer, "Remove State", graph =>
        {
            AnimationGraphNode? node = graph.Find(machine);
            if (node is null || index < 0 || index >= node.Points.Count)
                return;
            string removed = node.Points[index].Node;
            node.Points.RemoveAt(index);
            node.Transitions.RemoveAll(transition =>
                string.Equals(transition.From, removed, StringComparison.Ordinal)
                || string.Equals(transition.To, removed, StringComparison.Ordinal));
            if (string.Equals(node.StartState, removed, StringComparison.Ordinal))
                node.StartState = node.Points.Count > 0 ? node.Points[0].Node : string.Empty;
        });

    public static void SetStartState(AnimationLibraryDocument document, int layer, string machine, string state) =>
        document.EditGraph(layer, "Start State", graph =>
        {
            if (graph.Find(machine) is { } node)
                node.StartState = state;
        });

    public static void AddTransition(AnimationLibraryDocument document, int layer, string machine, string from, string to) =>
        document.EditGraph(layer, "Add Transition", graph =>
        {
            if (graph.Find(machine) is { } node)
                node.Transitions.Add(new AnimationGraphTransition { From = from, To = to });
        });

    public static void RemoveTransition(AnimationLibraryDocument document, int layer, string machine, int index) =>
        document.EditGraph(layer, "Remove Transition", graph =>
        {
            AnimationGraphNode? node = graph.Find(machine);
            if (node is null || index < 0 || index >= node.Transitions.Count)
                return;
            node.Transitions.RemoveAt(index);
        });

    public static void EditTransition(AnimationLibraryDocument document, int layer, string machine, int index, Action<AnimationGraphTransition> edit) =>
        document.EditGraph(layer, "Transition", graph =>
        {
            AnimationGraphNode? node = graph.Find(machine);
            if (node is null || index < 0 || index >= node.Transitions.Count)
                return;
            edit(node.Transitions[index]);
        });

    public static void AddPoint(AnimationLibraryDocument document, int layer, string nodeName, string pointNode) =>
        document.EditGraph(layer, "Add Point", graph =>
        {
            if (graph.Find(nodeName) is { } node)
                node.Points.Add(new AnimationGraphPoint { Node = pointNode });
        });

    public static void RemovePoint(AnimationLibraryDocument document, int layer, string nodeName, int index) =>
        document.EditGraph(layer, "Remove Point", graph =>
        {
            AnimationGraphNode? node = graph.Find(nodeName);
            if (node is null || index < 0 || index >= node.Points.Count)
                return;
            node.Points.RemoveAt(index);
        });

    public static void EditPoint(AnimationLibraryDocument document, int layer, string nodeName, int index, Action<AnimationGraphPoint> edit) =>
        document.EditGraph(layer, "Point", graph =>
        {
            AnimationGraphNode? node = graph.Find(nodeName);
            if (node is null || index < 0 || index >= node.Points.Count)
                return;
            edit(node.Points[index]);
        });
}
