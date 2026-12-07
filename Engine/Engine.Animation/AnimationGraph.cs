using Engine.Mathematics;

namespace Engine.Animation;

public enum AnimationGraphNodeType
{
    Clip,
    Output,
    Blend2,
    Blend3,
    Add2,
    OneShot,
    TimeScale,
    TimeSeek,
    BlendSpace1D,
    BlendSpace2D,
    StateMachine,
}

public sealed class AnimationGraphPoint
{
    public string Node { get; set; } = string.Empty;

    public float Position { get; set; }

    public Vector2 Position2D { get; set; }
}

public sealed class AnimationGraphTransition
{
    public string From { get; set; } = string.Empty;

    public string To { get; set; } = string.Empty;

    public float XfadeTime { get; set; } = 0.2f;

    public AnimationNodeStateMachineSwitchMode SwitchMode { get; set; }

    public AnimationNodeStateMachineAdvanceMode AdvanceMode { get; set; } = AnimationNodeStateMachineAdvanceMode.Enabled;

    public string AdvanceCondition { get; set; } = string.Empty;

    public bool Reset { get; set; } = true;

    public int Priority { get; set; }
}

public sealed class AnimationGraphNode
{
    public string Name { get; set; } = string.Empty;

    public AnimationGraphNodeType Type { get; set; } = AnimationGraphNodeType.Clip;

    public float X { get; set; }

    public float Y { get; set; }

    public string Animation { get; set; } = string.Empty;

    public bool Loop { get; set; } = true;

    public string Parameter { get; set; } = string.Empty;

    public float Value { get; set; }

    public float? ValueY { get; set; }

    public string In { get; set; } = string.Empty;

    public string Blend { get; set; } = string.Empty;

    public string InC { get; set; } = string.Empty;

    public string FireParameter { get; set; } = "fire";

    public string ActiveParameter { get; set; } = "active";

    public float FadeIn { get; set; } = 0.1f;

    public float FadeOut { get; set; } = 0.1f;

    public AnimationNodeOneShotFadeMode FadeMode { get; set; } = AnimationNodeOneShotFadeMode.InOut;

    public bool AutoRestart { get; set; } = true;

    public float MinSpace { get; set; } = -1f;

    public float MaxSpace { get; set; } = 1f;

    public Vector2 MinSpace2D { get; set; } = new(-1f, -1f);

    public Vector2 MaxSpace2D { get; set; } = new(1f, 1f);

    public AnimationBlendSpace2DBlendMode BlendMode { get; set; } = AnimationBlendSpace2DBlendMode.Interpolated;

    public List<AnimationGraphPoint> Points { get; set; } = [];

    public string StartState { get; set; } = string.Empty;

    public bool AllowTransitionToSelf { get; set; }

    public float DefaultCrossFadeTime { get; set; } = 0.2f;

    public List<AnimationGraphTransition> Transitions { get; set; } = [];

    public AnimationGraphNode Clone() => new()
    {
        Name = Name,
        Type = Type,
        X = X,
        Y = Y,
        Animation = Animation,
        Loop = Loop,
        Parameter = Parameter,
        Value = Value,
        ValueY = ValueY,
        In = In,
        Blend = Blend,
        InC = InC,
        FireParameter = FireParameter,
        ActiveParameter = ActiveParameter,
        FadeIn = FadeIn,
        FadeOut = FadeOut,
        FadeMode = FadeMode,
        AutoRestart = AutoRestart,
        MinSpace = MinSpace,
        MaxSpace = MaxSpace,
        MinSpace2D = MinSpace2D,
        MaxSpace2D = MaxSpace2D,
        BlendMode = BlendMode,
        Points = [.. Points.Select(point => new AnimationGraphPoint { Node = point.Node, Position = point.Position, Position2D = point.Position2D })],
        StartState = StartState,
        AllowTransitionToSelf = AllowTransitionToSelf,
        DefaultCrossFadeTime = DefaultCrossFadeTime,
        Transitions = [.. Transitions.Select(transition => new AnimationGraphTransition
        {
            From = transition.From,
            To = transition.To,
            XfadeTime = transition.XfadeTime,
            SwitchMode = transition.SwitchMode,
            AdvanceMode = transition.AdvanceMode,
            AdvanceCondition = transition.AdvanceCondition,
            Reset = transition.Reset,
            Priority = transition.Priority,
        })],
    };
}

public sealed class AnimationGraph
{
    public string Root { get; set; } = string.Empty;

    public List<AnimationGraphNode> Nodes { get; set; } = [];

    public AnimationGraphNode? Find(string name)
    {
        foreach (AnimationGraphNode node in Nodes)
        {
            if (string.Equals(node.Name, name, StringComparison.Ordinal))
                return node;
        }
        return null;
    }

    public bool Remove(string name) => Nodes.RemoveAll(node => string.Equals(node.Name, name, StringComparison.Ordinal)) > 0;

    public AnimationGraph Clone()
    {
        AnimationGraph clone = new() { Root = Root };
        clone.Nodes.AddRange(Nodes.Select(node => node.Clone()));
        return clone;
    }

    public string Validate()
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (AnimationGraphNode node in Nodes)
        {
            if (string.IsNullOrEmpty(node.Name))
                return "Animation graph nodes need a name.";
            if (!names.Add(node.Name))
                return $"Animation graph has duplicate node '{node.Name}'.";
        }
        if (Nodes.Count == 0)
            return string.Empty;
        if (string.IsNullOrEmpty(Root) || !names.Contains(Root))
            return "Animation graph root does not reference an existing node.";
        foreach (AnimationGraphNode node in Nodes)
        {
            foreach (string input in Inputs(node))
            {
                if (!names.Contains(input))
                    return $"Node '{node.Name}' references missing input '{input}'.";
            }
            foreach (AnimationGraphPoint point in node.Points)
            {
                if (!names.Contains(point.Node))
                    return $"Node '{node.Name}' references missing point '{point.Node}'.";
            }
            if (node.Type == AnimationGraphNodeType.StateMachine)
            {
                foreach (AnimationGraphTransition transition in node.Transitions)
                {
                    if (!names.Contains(transition.From))
                        return $"State machine '{node.Name}' transitions from missing state '{transition.From}'.";
                    if (!names.Contains(transition.To))
                        return $"State machine '{node.Name}' transitions to missing state '{transition.To}'.";
                }
                if (!string.IsNullOrEmpty(node.StartState) && !names.Contains(node.StartState))
                    return $"State machine '{node.Name}' starts at missing state '{node.StartState}'.";
            }
        }
        return string.Empty;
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
}

public static class AnimationGraphBuilder
{
    public static AnimationNode? Build(AnimationGraph? graph)
    {
        if (graph is null || graph.Nodes.Count == 0 || string.IsNullOrEmpty(graph.Root))
            return null;
        if (!string.IsNullOrEmpty(graph.Validate()))
            return null;
        Dictionary<string, AnimationNode> built = new(StringComparer.Ordinal);
        HashSet<string> building = new(StringComparer.Ordinal);

        AnimationNode? BuildNode(string name)
        {
            if (built.TryGetValue(name, out AnimationNode? existing))
                return existing;
            AnimationGraphNode? asset = graph.Find(name);
            if (asset is null || !building.Add(name))
                return null;
            AnimationNode node = Create(asset, BuildNode);
            node.Name = name;
            building.Remove(name);
            built[name] = node;
            return node;
        }

        return BuildNode(graph.Root);
    }

    private static AnimationNode Create(AnimationGraphNode asset, Func<string, AnimationNode?> resolve) => asset.Type switch
    {
        AnimationGraphNodeType.Output => new AnimationNodeOutput { Child = resolve(asset.In) },
        AnimationGraphNodeType.Blend2 => new AnimationNodeBlend2
        {
            In = resolve(asset.In),
            Blend = resolve(asset.Blend),
            BlendAmountParameter = asset.Parameter,
            BlendAmount = asset.Value,
        },
        AnimationGraphNodeType.Blend3 => new AnimationNodeBlend3
        {
            InA = resolve(asset.In),
            InB = resolve(asset.Blend),
            InC = resolve(asset.InC),
            BlendAmountParameter = asset.Parameter,
            BlendAmount = asset.Value,
        },
        AnimationGraphNodeType.Add2 => new AnimationNodeAdd2
        {
            In = resolve(asset.In),
            Add = resolve(asset.Blend),
            AmountParameter = asset.Parameter,
            Amount = asset.Value,
        },
        AnimationGraphNodeType.OneShot => new AnimationNodeOneShot
        {
            Child = resolve(asset.In),
            FadeInTime = asset.FadeIn,
            FadeOutTime = asset.FadeOut,
            FadeMode = asset.FadeMode,
            AutoRestart = asset.AutoRestart,
            FireParameter = asset.FireParameter,
            ActiveParameter = asset.ActiveParameter,
        },
        AnimationGraphNodeType.TimeScale => new AnimationNodeTimeScale
        {
            Child = resolve(asset.In),
            ScaleParameter = asset.Parameter,
            Scale = asset.Value,
        },
        AnimationGraphNodeType.TimeSeek => new AnimationNodeTimeSeek
        {
            Child = resolve(asset.In),
            SeekRequestParameter = asset.Parameter,
            SeekRequest = asset.Value,
        },
        AnimationGraphNodeType.BlendSpace1D => BuildBlendSpace1D(asset, resolve),
        AnimationGraphNodeType.BlendSpace2D => BuildBlendSpace2D(asset, resolve),
        AnimationGraphNodeType.StateMachine => BuildStateMachine(asset, resolve),
        _ => new AnimationNodeAnimation
        {
            Animation = asset.Animation,
            Loop = asset.Loop,
        },
    };

    private static AnimationNode BuildBlendSpace1D(AnimationGraphNode asset, Func<string, AnimationNode?> resolve)
    {
        AnimationNodeBlendSpace1D space = new()
        {
            MinSpace = asset.MinSpace,
            MaxSpace = asset.MaxSpace,
            BlendPositionParameter = asset.Parameter,
            BlendPosition = asset.Value,
            Loop = asset.Loop,
        };
        foreach (AnimationGraphPoint point in asset.Points)
        {
            if (resolve(point.Node) is { } child)
                space.AddBlendPoint(child, point.Position);
        }
        return space;
    }

    private static AnimationNode BuildBlendSpace2D(AnimationGraphNode asset, Func<string, AnimationNode?> resolve)
    {
        AnimationNodeBlendSpace2D space = new()
        {
            MinSpace = asset.MinSpace2D,
            MaxSpace = asset.MaxSpace2D,
            BlendPositionParameter = asset.Parameter,
            BlendPosition = new Vector2(asset.Value, asset.ValueY ?? asset.Value),
            BlendMode = asset.BlendMode,
            Loop = asset.Loop,
        };
        foreach (AnimationGraphPoint point in asset.Points)
        {
            if (resolve(point.Node) is { } child)
                space.AddBlendPoint(child, point.Position2D);
        }
        return space;
    }

    private static AnimationNode BuildStateMachine(AnimationGraphNode asset, Func<string, AnimationNode?> resolve)
    {
        AnimationNodeStateMachine machine = new()
        {
            StartState = asset.StartState,
            AllowTransitionToSelf = asset.AllowTransitionToSelf,
            DefaultCrossFadeTime = asset.DefaultCrossFadeTime,
        };
        foreach (AnimationGraphPoint state in asset.Points)
        {
            if (resolve(state.Node) is { } child)
                machine.AddNode(state.Node, child);
        }
        foreach (AnimationGraphTransition transition in asset.Transitions)
        {
            machine.AddTransition(new AnimationNodeStateMachineTransition
            {
                From = transition.From,
                To = transition.To,
                XfadeTime = transition.XfadeTime,
                SwitchMode = transition.SwitchMode,
                AdvanceMode = transition.AdvanceMode,
                AdvanceCondition = transition.AdvanceCondition,
                Reset = transition.Reset,
                Priority = transition.Priority,
            });
        }
        return machine;
    }

    public static AnimationGraph Describe(AnimationNode? root)
    {
        AnimationGraph graph = new();
        if (root is null)
            return graph;
        Dictionary<AnimationNode, string> names = [];
        int counter = 0;
        HashSet<string> usedNames = new(StringComparer.Ordinal);
        foreach (AnimationNode node in Walk(root))
        {
            string baseName = string.IsNullOrEmpty(node.Name) ? "node" : node.Name;
            string name = baseName;
            while (!usedNames.Add(name))
                name = $"{baseName}{counter++}";
            names[node] = name;
        }
        graph.Root = names[root];
        foreach (AnimationNode node in Walk(root))
        {
            AnimationGraphNode asset = DescribeNode(node);
            asset.Name = names[node];
            graph.Nodes.Add(asset);
        }
        foreach (AnimationNode node in Walk(root))
        {
            AnimationGraphNode asset = graph.Find(names[node])!;
            switch (node)
            {
                case AnimationNodeOutput output:
                    asset.In = Name(output.Child);
                    break;
                case AnimationNodeBlend2 blend:
                    asset.In = Name(blend.In);
                    asset.Blend = Name(blend.Blend);
                    break;
                case AnimationNodeBlend3 blend:
                    asset.In = Name(blend.InA);
                    asset.Blend = Name(blend.InB);
                    asset.InC = Name(blend.InC);
                    break;
                case AnimationNodeAdd2 add:
                    asset.In = Name(add.In);
                    asset.Blend = Name(add.Add);
                    break;
                case AnimationNodeOneShot oneShot:
                    asset.In = Name(oneShot.Child);
                    break;
                case AnimationNodeTimeScale scale:
                    asset.In = Name(scale.Child);
                    break;
                case AnimationNodeTimeSeek seek:
                    asset.In = Name(seek.Child);
                    break;
                case AnimationNodeBlendSpace1D space:
                    foreach (AnimationBlendPoint point in space.Points)
                        asset.Points.Add(new AnimationGraphPoint { Node = Name(point.Node), Position = point.Position });
                    break;
                case AnimationNodeBlendSpace2D space:
                    foreach (AnimationBlendPoint point in space.Points)
                        asset.Points.Add(new AnimationGraphPoint { Node = Name(point.Node), Position2D = point.Position2D });
                    break;
                case AnimationNodeStateMachine machine:
                    foreach (string state in machine.States.Keys.OrderBy(value => value, StringComparer.Ordinal))
                        asset.Points.Add(new AnimationGraphPoint { Node = state });
                    foreach (AnimationNodeStateMachineTransition transition in machine.Transitions)
                    {
                        asset.Transitions.Add(new AnimationGraphTransition
                        {
                            From = transition.From,
                            To = transition.To,
                            XfadeTime = transition.XfadeTime,
                            SwitchMode = transition.SwitchMode,
                            AdvanceMode = transition.AdvanceMode,
                            AdvanceCondition = transition.AdvanceCondition,
                            Reset = transition.Reset,
                            Priority = transition.Priority,
                        });
                    }
                    break;
            }
        }
        return graph;

        string Name(AnimationNode? node) => node is not null && names.TryGetValue(node, out string? value) ? value : string.Empty;
    }

    private static AnimationGraphNode DescribeNode(AnimationNode node) => node switch
    {
        AnimationNodeOutput => new AnimationGraphNode { Type = AnimationGraphNodeType.Output },
        AnimationNodeBlend2 blend => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.Blend2,
            Parameter = blend.BlendAmountParameter,
            Value = blend.BlendAmount,
        },
        AnimationNodeBlend3 blend => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.Blend3,
            Parameter = blend.BlendAmountParameter,
            Value = blend.BlendAmount,
        },
        AnimationNodeAdd2 add => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.Add2,
            Parameter = add.AmountParameter,
            Value = add.Amount,
        },
        AnimationNodeOneShot oneShot => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.OneShot,
            FadeIn = oneShot.FadeInTime,
            FadeOut = oneShot.FadeOutTime,
            FadeMode = oneShot.FadeMode,
            AutoRestart = oneShot.AutoRestart,
            FireParameter = oneShot.FireParameter,
            ActiveParameter = oneShot.ActiveParameter,
        },
        AnimationNodeTimeScale scale => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.TimeScale,
            Parameter = scale.ScaleParameter,
            Value = scale.Scale,
        },
        AnimationNodeTimeSeek seek => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.TimeSeek,
            Parameter = seek.SeekRequestParameter,
            Value = seek.SeekRequest,
        },
        AnimationNodeBlendSpace1D space => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.BlendSpace1D,
            Parameter = space.BlendPositionParameter,
            Value = space.BlendPosition,
            MinSpace = space.MinSpace,
            MaxSpace = space.MaxSpace,
            Loop = space.Loop,
        },
        AnimationNodeBlendSpace2D space => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.BlendSpace2D,
            Parameter = space.BlendPositionParameter,
            Value = space.BlendPosition.X,
            ValueY = space.BlendPosition.Y,
            MinSpace2D = space.MinSpace,
            MaxSpace2D = space.MaxSpace,
            BlendMode = space.BlendMode,
            Loop = space.Loop,
        },
        AnimationNodeStateMachine machine => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.StateMachine,
            StartState = machine.StartState,
            AllowTransitionToSelf = machine.AllowTransitionToSelf,
            DefaultCrossFadeTime = machine.DefaultCrossFadeTime,
        },
        AnimationNodeAnimation animation => new AnimationGraphNode
        {
            Type = AnimationGraphNodeType.Clip,
            Animation = animation.Animation,
            Loop = animation.Loop,
        },
        _ => new AnimationGraphNode { Type = AnimationGraphNodeType.Output },
    };

    public static AnimationNodeStateMachine? FindStateMachine(AnimationNode? root)
    {
        foreach (AnimationNode node in Walk(root!))
        {
            if (node is AnimationNodeStateMachine machine)
                return machine;
        }
        return null;
    }

    public static IEnumerable<AnimationNode> Children(AnimationNode node)
    {
        switch (node)
        {
            case AnimationNodeOutput output:
                if (output.Child is not null)
                    yield return output.Child;
                break;
            case AnimationNodeBlend2 blend:
                if (blend.In is not null)
                    yield return blend.In;
                if (blend.Blend is not null)
                    yield return blend.Blend;
                break;
            case AnimationNodeBlend3 blend:
                if (blend.InA is not null)
                    yield return blend.InA;
                if (blend.InB is not null)
                    yield return blend.InB;
                if (blend.InC is not null)
                    yield return blend.InC;
                break;
            case AnimationNodeAdd2 add:
                if (add.In is not null)
                    yield return add.In;
                if (add.Add is not null)
                    yield return add.Add;
                break;
            case AnimationNodeOneShot oneShot:
                if (oneShot.Child is not null)
                    yield return oneShot.Child;
                break;
            case AnimationNodeTimeScale scale:
                if (scale.Child is not null)
                    yield return scale.Child;
                break;
            case AnimationNodeTimeSeek seek:
                if (seek.Child is not null)
                    yield return seek.Child;
                break;
            case AnimationNodeBlendSpace1D space:
                foreach (AnimationBlendPoint point in space.Points)
                    yield return point.Node;
                break;
            case AnimationNodeBlendSpace2D space:
                foreach (AnimationBlendPoint point in space.Points)
                    yield return point.Node;
                break;
            case AnimationNodeStateMachine machine:
                foreach (string name in machine.States.Keys.OrderBy(value => value, StringComparer.Ordinal))
                    yield return machine.States[name];
                break;
        }
    }

    private static IEnumerable<AnimationNode> Walk(AnimationNode root)
    {
        HashSet<AnimationNode> seen = [];
        Stack<AnimationNode> pending = new();
        pending.Push(root);
        while (pending.Count > 0)
        {
            AnimationNode node = pending.Pop();
            if (!seen.Add(node))
                continue;
            yield return node;
            foreach (AnimationNode child in Children(node))
                pending.Push(child);
        }
    }
}