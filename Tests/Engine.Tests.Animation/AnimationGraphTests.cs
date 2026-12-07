using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class AnimationGraphTests
{
    private static AnimationGraph SampleGraph()
    {
        AnimationGraph graph = new() { Root = "Output" };
        graph.Nodes.Add(new AnimationGraphNode { Name = "Low", Type = AnimationGraphNodeType.Clip, Animation = "Low" });
        graph.Nodes.Add(new AnimationGraphNode { Name = "LeanPose", Type = AnimationGraphNodeType.Clip, Animation = "LeanPose" });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Lean",
            Type = AnimationGraphNodeType.Add2,
            In = "Low",
            Blend = "LeanPose",
            Parameter = "lean",
            Value = 0.5f,
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Run", Type = AnimationGraphNodeType.Clip, Animation = "Run", Loop = false });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Locomotion",
            Type = AnimationGraphNodeType.Blend2,
            In = "Lean",
            Blend = "Run",
            Parameter = "run",
            Value = 0.25f,
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Idle", Type = AnimationGraphNodeType.Clip, Animation = "Idle" });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Machine",
            Type = AnimationGraphNodeType.StateMachine,
            StartState = "Idle",
            DefaultCrossFadeTime = 0.3f,
            Points = [new AnimationGraphPoint { Node = "Locomotion" }, new AnimationGraphPoint { Node = "Idle" }],
            Transitions =
            [
                new AnimationGraphTransition { From = "Idle", To = "Locomotion", XfadeTime = 0.1f, Priority = 2 },
                new AnimationGraphTransition
                {
                    From = "Locomotion",
                    To = "Idle",
                    SwitchMode = AnimationNodeStateMachineSwitchMode.AtEnd,
                    AdvanceMode = AnimationNodeStateMachineAdvanceMode.Auto,
                    Reset = false,
                },
            ],
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Machine" });
        return graph;
    }

    private static List<string> Flatten(AnimationGraph graph)
    {
        List<string> lines = [$"root={graph.Root}"];
        foreach (AnimationGraphNode node in graph.Nodes)
        {
            string points = string.Join(",", node.Points
                .OrderBy(point => point.Node, StringComparer.Ordinal)
                .Select(point => $"{point.Node}@{point.Position2D.X}/{point.Position2D.Y}!{point.Position}"));
            string transitions = string.Join(",", node.Transitions
                .OrderBy(transition => transition.From + transition.To, StringComparer.Ordinal)
                .Select(transition => $"{transition.From}>{transition.To}:{transition.SwitchMode}:{transition.AdvanceMode}:{transition.XfadeTime}:{transition.Reset}:{transition.Priority}"));
            lines.Add($"{node.Name}|{node.Type}|{node.Animation}|{node.Loop}|{node.In}|{node.Blend}|{node.InC}|{node.Parameter}|{node.Value}|{node.StartState}|{node.DefaultCrossFadeTime}|{points}|{transitions}");
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    [Fact]
    public void DescribeThenBuildReproducesTheGraph()
    {
        AnimationGraph original = SampleGraph();

        AnimationNode? root = AnimationGraphBuilder.Build(original);

        Assert.NotNull(root);
        AnimationGraph described = AnimationGraphBuilder.Describe(root);
        Assert.Equal(string.Empty, described.Validate());
        Assert.Equal(Flatten(original), Flatten(described));
    }

    [Fact]
    public void DescribeThenBuildReproducesBlendSpaces()
    {
        AnimationNodeBlendSpace1D linear = new()
        {
            MinSpace = 0f,
            MaxSpace = 2f,
            BlendPositionParameter = "speed",
            BlendPosition = 0.5f,
        };
        linear.AddBlendPoint(new AnimationNodeAnimation { Name = "Idle", Animation = "Idle" }, 0f);
        linear.AddBlendPoint(new AnimationNodeAnimation { Name = "Walk", Animation = "Walk" }, 1f);
        linear.AddBlendPoint(new AnimationNodeAnimation { Name = "Run", Animation = "Run" }, 2f);
        AnimationNodeBlendSpace2D freeform = new()
        {
            BlendPositionParameter = "move",
            BlendMode = AnimationBlendSpace2DBlendMode.Carry,
            MinSpace = new Vector2(-1f, -1f),
            MaxSpace = new Vector2(1f, 1f),
        };
        freeform.AddBlendPoint(new AnimationNodeAnimation { Name = "Front", Animation = "Front" }, new Vector2(0f, 1f));
        freeform.AddBlendPoint(new AnimationNodeAnimation { Name = "Back", Animation = "Back" }, new Vector2(0f, -1f));
        AnimationNodeOutput output = new() { Name = "Output", Child = freeform };

        AnimationGraph graph = AnimationGraphBuilder.Describe(output);
        AnimationNode? rebuilt = AnimationGraphBuilder.Build(graph);

        Assert.NotNull(rebuilt);
        Assert.Equal(Flatten(graph), Flatten(AnimationGraphBuilder.Describe(rebuilt)));
    }

    [Fact]
    public void DescribeKeepsOnlyNodesReachableFromTheRoot()
    {
        AnimationNodeOutput output = new()
        {
            Name = "Output",
            Child = new AnimationNodeAnimation { Name = "Used", Animation = "Used" },
        };

        AnimationGraph graph = AnimationGraphBuilder.Describe(output);

        Assert.Equal(new string[] { "Output", "Used" }, graph.Nodes.Select(node => node.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("Output", graph.Root);
    }

    [Fact]
    public void ValidateReportsMissingReferencesAndDuplicateNames()
    {
        AnimationGraph duplicate = SampleGraph();
        duplicate.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Clip });
        Assert.Contains("duplicate", duplicate.Validate(), StringComparison.OrdinalIgnoreCase);

        AnimationGraph dangling = SampleGraph();
        dangling.Find("Locomotion")!.Blend = "Missing";
        Assert.Contains("Missing", dangling.Validate());
        Assert.Null(AnimationGraphBuilder.Build(dangling));

        AnimationGraph badRoot = SampleGraph();
        badRoot.Root = "Nothing";
        Assert.Contains("root", badRoot.Validate(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(string.Empty, new AnimationGraph().Validate());

        AnimationGraph selfReference = new() { Root = "Loop" };
        selfReference.Nodes.Add(new AnimationGraphNode { Name = "Loop", Type = AnimationGraphNodeType.Output, In = "Loop" });
        Assert.NotNull(AnimationGraphBuilder.Build(selfReference));
    }

    [Fact]
    public void BuiltStateMachineStartsTravelsAndCrossFades()
    {
        AnimationGraph graph = new() { Root = "Output" };
        graph.Nodes.Add(new AnimationGraphNode { Name = "Idle", Type = AnimationGraphNodeType.Clip, Animation = "Idle" });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Run", Type = AnimationGraphNodeType.Clip, Animation = "Run" });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Machine",
            Type = AnimationGraphNodeType.StateMachine,
            StartState = "Idle",
            Points = [new AnimationGraphPoint { Node = "Idle" }, new AnimationGraphPoint { Node = "Run" }],
            Transitions =
            [
                new AnimationGraphTransition
                {
                    From = "Idle",
                    To = "Run",
                    XfadeTime = 0.1f,
                    AdvanceMode = AnimationNodeStateMachineAdvanceMode.Disabled,
                },
            ],
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Machine" });

        AnimationMixer mixer = new AnimationMixer();
        AnimationLibrary library = new();
        library.AddAnimation("Idle", Data("Idle"));
        library.AddAnimation("Run", Data("Run"));
        mixer.AddLibrary(string.Empty, library);

        AnimationNodeOutput output = Assert.IsType<AnimationNodeOutput>(AnimationGraphBuilder.Build(graph));
        AnimationNodeStateMachine machine = Assert.IsType<AnimationNodeStateMachine>(output.Child);
        AnimationNodeContext context = new(mixer, 0f);

        machine.Process(context, 0f, 1f, []);
        Assert.Equal("Idle", machine.Playback.CurrentNode);

        machine.Playback.Travel("Run");
        Assert.Equal("Run", machine.Playback.CurrentNode);
        Assert.Equal(0.1f, machine.Playback.CrossFadeTime, 4);

        context.Delta = 0.05f;
        List<AnimationStateEntry> states = [];
        machine.Process(context, 0f, 1f, states);

        Assert.Equal(2, states.Count);
        Assert.Equal("Idle", states[0].Animation.Name);
        Assert.Equal(0.5f, states[0].Weight, 3);
        Assert.Equal("Run", states[1].Animation.Name);
        Assert.Equal(0.5f, states[1].Weight, 3);

        machine.Playback.Stop();
        machine.Process(context, 0f, 1f, []);
        Assert.False(machine.Playback.IsPlaying);
    }

    [Fact]
    public void BlendSpace2DDefaultsSurviveDescribeAndBuild()
    {
        AnimationNodeBlendSpace2D space = new() { Name = "Space", BlendPosition = new Vector2(0.25f, -0.75f) };
        AnimationGraph graph = AnimationGraphBuilder.Describe(space);
        AnimationGraphNode asset = Assert.Single(graph.Nodes);
        Assert.Equal(0.25f, asset.Value);
        Assert.Equal(-0.75f, asset.ValueY);
        AnimationNodeBlendSpace2D rebuilt = Assert.IsType<AnimationNodeBlendSpace2D>(AnimationGraphBuilder.Build(graph));
        Assert.Equal(0.25f, rebuilt.BlendPosition.X);
        Assert.Equal(-0.75f, rebuilt.BlendPosition.Y);
        asset.ValueY = null;
        rebuilt = Assert.IsType<AnimationNodeBlendSpace2D>(AnimationGraphBuilder.Build(graph));
        Assert.Equal(0.25f, rebuilt.BlendPosition.Y);
    }

    [Fact]
    public void DescribeAssignsUniqueNamesToDistinctNodesWithTheSameName()
    {
        AnimationNodeBlend2 root = new()
        {
            Name = "Same",
            In = new AnimationNodeAnimation { Name = "Same", Animation = "A" },
            Blend = new AnimationNodeAnimation { Name = "Same", Animation = "B" },
        };
        AnimationGraph graph = AnimationGraphBuilder.Describe(root);
        Assert.Equal(string.Empty, graph.Validate());
        Assert.Equal(3, graph.Nodes.Select(node => node.Name).Distinct().Count());
        AnimationNodeBlend2 rebuilt = Assert.IsType<AnimationNodeBlend2>(AnimationGraphBuilder.Build(graph));
        Assert.Equal("A", Assert.IsType<AnimationNodeAnimation>(rebuilt.In).Animation);
        Assert.Equal("B", Assert.IsType<AnimationNodeAnimation>(rebuilt.Blend).Animation);
    }

    [Fact]
    public void BlendSpace2DReadsYParameterWithoutXParameter()
    {
        AnimationMixer mixer = new();
        AnimationLibrary library = new();
        library.AddAnimation("Low", Data("Low"));
        library.AddAnimation("High", Data("High"));
        mixer.AddLibrary(string.Empty, library);
        AnimationNodeBlendSpace2D space = new()
        {
            BlendPositionParameter = "move",
            BlendMode = AnimationBlendSpace2DBlendMode.Discrete,
            BlendPosition = new Vector2(0f, -1f),
        };
        space.AddBlendPoint(new AnimationNodeAnimation { Animation = "Low" }, new Vector2(0f, -1f));
        space.AddBlendPoint(new AnimationNodeAnimation { Animation = "High" }, new Vector2(0f, 1f));
        AnimationNodeContext context = new(mixer, 0f, new Dictionary<string, float> { ["move_y"] = 1f });
        List<AnimationStateEntry> states = [];
        space.Process(context, 0f, 1f, states);
        Assert.Equal("High", Assert.Single(states).Animation.Name);
    }

    private static AnimationData Data(string name) => new()
    {
        Name = name,
        Length = 1f,
        Tracks =
        [
            new AnimationTrack
            {
                Type = AnimationTrackType.Position,
                Path = "bones/Root/position",
                Times = [0f, 1f],
                Vectors = [Vector3.Zero, Vector3.Zero],
            },
        ],
    };
}