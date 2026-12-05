using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class AnimationNodeTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = "rig";

        public Matrix4x4[]? Pose { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices) => Pose = skinningMatrices.ToArray();
    }

    private sealed class ScriptedMixer : AnimationMixer
    {
        public List<AnimationStateEntry> Scripted { get; } = [];

        protected override void ProcessLayerStates(AnimationLayer layer, float delta, List<AnimationStateEntry> states)
        {
            if (layer == Layers[0])
                states.AddRange(Scripted);
        }
    }

    private static AnimationData PositionAnimation(string name, float length, params (float Time, Vector3 Value)[] keys) => new()
    {
        Name = name,
        Length = length,
        Tracks =
        [
            new AnimationTrack
            {
                Type = AnimationTrackType.Position,
                Path = "bones/Root/position",
                Times = [.. keys.Select(key => key.Time)],
                Vectors = [.. keys.Select(key => key.Value)],
            },
        ],
    };

    private static AnimationNodeAnimation Clip(string name, bool loop = true) => new() { Animation = name, Loop = loop };

    private static AnimationMixer MixerWith(params AnimationData[] animations)
    {
        AnimationMixer mixer = new AnimationMixer();
        AnimationLibrary library = new();
        foreach (AnimationData animation in animations)
            library.AddAnimation(animation.Name, animation);
        mixer.AddLibrary(string.Empty, library);
        return mixer;
    }

    [Fact]
    public void Blend2SplitsWeightBetweenItsInputs()
    {
        AnimationMixer mixer = MixerWith(PositionAnimation("A", 1f, (0f, Vector3.Zero)), PositionAnimation("B", 1f, (0f, Vector3.Zero)));
        AnimationNodeBlend2 blend = new()
        {
            In = Clip("A"),
            Blend = Clip("B"),
            BlendAmountParameter = "amount",
        };
        Dictionary<string, float> parameters = new(StringComparer.Ordinal) { ["amount"] = 0.25f };
        List<AnimationStateEntry> states = [];

        blend.Process(new AnimationNodeContext(mixer, 0f, parameters), 0f, 1f, states);

        Assert.Equal(2, states.Count);
        Assert.Equal("A", states[0].Animation.Name);
        Assert.Equal(0.75f, states[0].Weight, 4);
        Assert.Equal(0.25f, states[1].Weight, 4);
    }

    [Fact]
    public void Add2MarksOnlyTheAddInputAsAdditive()
    {
        AnimationMixer mixer = MixerWith(PositionAnimation("Base", 1f, (0f, Vector3.Zero)), PositionAnimation("Addon", 1f, (0f, Vector3.Zero)));
        AnimationNodeAdd2 add = new()
        {
            In = Clip("Base"),
            Add = Clip("Addon"),
            AmountParameter = "amount",
        };
        Dictionary<string, float> parameters = new(StringComparer.Ordinal) { ["amount"] = 0.5f };
        List<AnimationStateEntry> states = [];

        add.Process(new AnimationNodeContext(mixer, 0f, parameters), 0f, 1f, states);

        Assert.Equal(2, states.Count);
        Assert.False(states[0].Additive);
        Assert.True(states[1].Additive);
        Assert.Equal(0.5f, states[1].Weight, 4);
    }

    [Fact]
    public void AdditiveStatesAreAddedOnTopOfTheBasePose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        Scene.Scene scene = new("Additive");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        ScriptedMixer mixer = root.AddComponent<ScriptedMixer>();
        mixer.Model = "rig";
        AnimationData baseAnimation = PositionAnimation("Base", 1f, (0f, new Vector3(0f, 1f, 0f)), (1f, new Vector3(0f, 1f, 0f)));
        AnimationData addon = PositionAnimation("Addon", 1f, (0f, Vector3.Zero), (1f, new Vector3(0f, 2f, 0f)));
        AnimationLibrary library = new();
        library.AddAnimation("Base", baseAnimation);
        library.AddAnimation("Addon", addon);
        mixer.AddLibrary("set", library);
        mixer.Scripted.Add(new AnimationStateEntry(baseAnimation, 0.5f, 1f));
        mixer.Scripted.Add(new AnimationStateEntry(addon, 0.5f, 1f, Additive: true));

        mixer.Advance(1f / 60f);

        Assert.Equal(2f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void AdditiveWithoutABaseFallsBackToTheAdditivePose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        Scene.Scene scene = new("AdditiveOnly");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        ScriptedMixer mixer = root.AddComponent<ScriptedMixer>();
        mixer.Model = "rig";
        AnimationData addon = PositionAnimation("Addon", 1f, (0f, Vector3.Zero), (1f, new Vector3(0f, 2f, 0f)));
        AnimationLibrary library = new();
        library.AddAnimation("Addon", addon);
        mixer.AddLibrary(string.Empty, library);
        mixer.Scripted.Add(new AnimationStateEntry(addon, 1f, 1f, Additive: true));

        mixer.Advance(1f / 60f);

        Assert.Equal(2f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void TimeScaleAccumulatesTimeInsteadOfScalingTheAbsoluteClock()
    {
        AnimationMixer mixer = MixerWith(PositionAnimation("A", 10f, (0f, Vector3.Zero), (10f, Vector3.Zero)));
        AnimationNodeTimeScale scale = new() { Child = Clip("A"), ScaleParameter = "scale" };
        Dictionary<string, float> parameters = new(StringComparer.Ordinal) { ["scale"] = 1f };
        AnimationNodeContext context = new(mixer, 0.5f, parameters);
        List<AnimationStateEntry> states = [];

        scale.Process(context, 0f, 1f, states);
        Assert.Equal(0.5f, states[0].Time, 3);

        states.Clear();
        parameters["scale"] = 4f;
        scale.Process(context, 0f, 1f, states);
        Assert.Equal(2.5f, states[0].Time, 3);
    }

    [Fact]
    public void OneShotFadesInPlaysOnceAndReportsItsActiveWeight()
    {
        AnimationMixer mixer = MixerWith(PositionAnimation("Shot", 1f, (0f, Vector3.Zero), (1f, Vector3.Zero)));
        AnimationNodeOneShot oneShot = new()
        {
            Child = Clip("Shot"),
            FadeInTime = 0.2f,
            FadeOutTime = 0f,
            FadeMode = AnimationNodeOneShotFadeMode.In,
            FireParameter = "fire",
            ActiveParameter = "active",
        };
        Dictionary<string, float> parameters = new(StringComparer.Ordinal) { ["fire"] = 0f };
        List<AnimationStateEntry> states = [];
        AnimationNodeContext Context(float delta) => new(mixer, delta, parameters);

        oneShot.Process(Context(0.1f), 0f, 1f, states);
        Assert.Empty(states);
        Assert.Equal(0f, parameters["active"], 4);

        parameters["fire"] = 1f;
        oneShot.Process(Context(0.1f), 0f, 1f, states);
        Assert.True(oneShot.IsActive);
        Assert.Equal(0.5f, states[0].Weight, 3);

        parameters["fire"] = 0f;
        states.Clear();
        oneShot.Process(Context(0.1f), 0f, 1f, states);
        Assert.Equal(1f, states[0].Weight, 3);

        states.Clear();
        oneShot.Process(Context(1f), 0f, 1f, states);
        Assert.False(oneShot.IsActive);
        Assert.Empty(states);
        Assert.Equal(0f, parameters["active"], 4);
    }

    private static (AnimationNodeStateMachine Machine, AnimationNodeContext Context) CreateMachine()
    {
        AnimationMixer mixer = MixerWith(
            PositionAnimation("A", 1f, (0f, Vector3.Zero), (1f, Vector3.Zero)),
            PositionAnimation("B", 1f, (0f, Vector3.Zero), (1f, Vector3.Zero)),
            PositionAnimation("C", 1f, (0f, Vector3.Zero), (1f, Vector3.Zero)));
        AnimationNodeStateMachine machine = new();
        machine.AddNode("A", Clip("A", loop: false));
        machine.AddNode("B", Clip("B", loop: false));
        machine.AddNode("C", Clip("C", loop: false));
        machine.AddNode("D", Clip("C", loop: false));
        machine.StartState = "A";
        machine.AddTransition(new AnimationNodeStateMachineTransition { From = "A", To = "B", XfadeTime = 0f });
        machine.AddTransition(new AnimationNodeStateMachineTransition { From = "B", To = "C", XfadeTime = 0f });
        return (machine, new AnimationNodeContext(mixer, 0f));
    }

    private static void Tick(AnimationNodeStateMachine machine, AnimationNodeContext context, float delta)
    {
        context.Delta = delta;
        machine.Process(context, 0f, 1f, []);
    }

    [Fact]
    public void TravelFollowsIntermediateStates()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();

        Tick(machine, context, 0.1f);
        Assert.Equal("A", machine.Playback.CurrentNode);

        machine.Playback.Travel("C");
        Assert.Equal("B", machine.Playback.CurrentNode);
        Assert.Equal("C", machine.Playback.TravelTarget);

        Tick(machine, context, 1.5f);
        Assert.Equal("C", machine.Playback.CurrentNode);
        Assert.Equal(string.Empty, machine.Playback.TravelTarget);
    }

    [Fact]
    public void TravelTeleportsWhenNoRouteExists()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();

        Tick(machine, context, 0.1f);
        machine.Playback.Travel("D");

        Assert.Equal("D", machine.Playback.CurrentNode);
        Assert.Equal(string.Empty, machine.Playback.TravelTarget);
    }

    [Fact]
    public void StopKeepsTheMachineStoppedUntilItIsStartedAgain()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();

        Tick(machine, context, 0.1f);
        machine.Playback.Stop();

        Assert.False(machine.Playback.IsPlaying);

        Tick(machine, context, 0.1f);
        Assert.False(machine.Playback.IsPlaying);
        Assert.Empty(machine.Playback.CurrentNode);

        machine.Playback.Start("B");
        Tick(machine, context, 0.1f);
        Assert.Equal("B", machine.Playback.CurrentNode);
    }

    [Fact]
    public void AtEndSwitchQueuesTheTargetUntilTheStateFinishes()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();
        machine.FindTransition("A", "B")!.SwitchMode = AnimationNodeStateMachineSwitchMode.AtEnd;

        Tick(machine, context, 0.1f);
        machine.Playback.Travel("B");

        Assert.Equal("A", machine.Playback.CurrentNode);
        Assert.Equal("B", machine.Playback.PendingNode);

        Tick(machine, context, 1.5f);
        Assert.Equal("B", machine.Playback.CurrentNode);
    }

    [Fact]
    public void SyncSwitchStartsTheTargetAtTheSourceNormalizedPosition()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();
        machine.FindTransition("A", "B")!.SwitchMode = AnimationNodeStateMachineSwitchMode.Sync;

        Tick(machine, context, 0.5f);
        machine.Playback.Travel("B");
        Tick(machine, context, 0f);

        Assert.Equal("B", machine.Playback.CurrentNode);
        Assert.Equal(0.5f, machine.Playback.CurrentPlayPosition, 3);
    }

    [Fact]
    public void ConditionParameterDrivesEnabledTransitions()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();
        AnimationNodeStateMachineTransition transition = machine.FindTransition("A", "B")!;
        transition.AdvanceCondition = "go";

        Tick(machine, context, 0.1f);
        Assert.Equal("A", machine.Playback.CurrentNode);

        context.Parameters["go"] = 1f;
        Tick(machine, context, 0.1f);
        Assert.Equal("B", machine.Playback.CurrentNode);
    }

    [Fact]
    public void AutoTransitionFiresWhenTheStateEnds()
    {
        (AnimationNodeStateMachine machine, AnimationNodeContext context) = CreateMachine();
        machine.FindTransition("A", "B")!.AdvanceMode = AnimationNodeStateMachineAdvanceMode.Auto;

        Tick(machine, context, 0.5f);
        Assert.Equal("A", machine.Playback.CurrentNode);

        Tick(machine, context, 0.6f);
        Assert.Equal("B", machine.Playback.CurrentNode);
    }

    [Fact]
    public void TreeDrivesTheMixerThroughItsGraph()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        Scene.Scene scene = new("Tree");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        AnimationTree tree = root.AddComponent<AnimationTree>();
        tree.Model = "rig";
        AnimationLibrary library = new();
        library.AddAnimation("Low", PositionAnimation("Low", 1f, (0f, new Vector3(0f, 1f, 0f)), (1f, new Vector3(0f, 1f, 0f))));
        library.AddAnimation("High", PositionAnimation("High", 1f, (0f, new Vector3(0f, 3f, 0f)), (1f, new Vector3(0f, 3f, 0f))));
        tree.AddLibrary(string.Empty, library);
        tree.TreeRoot = new AnimationNodeBlend2
        {
            In = Clip("Low"),
            Blend = Clip("High"),
            BlendAmountParameter = "amount",
        };
        tree.SetParameter("amount", 0.25f);

        tree.Advance(0.5f);

        Assert.Equal(1.5f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }
}