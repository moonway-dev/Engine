using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class AnimationLayerTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = "rig";

        public Matrix4x4[]? Pose { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices) => Pose = skinningMatrices.ToArray();
    }

    private sealed class Recorder : Component, IPoseModifier
    {
        public List<string> Log { get; set; } = [];

        public string Tag { get; set; } = string.Empty;

        public int Runs { get; private set; }

        public bool Enabled { get; set; } = true;

        public int Order { get; set; }

        public void Modify(AnimationPose pose)
        {
            Runs++;
            Log.Add(Tag);
        }
    }

    private static AnimationData JointAnimation(Skeleton skeleton, int joint, Vector3 value, string name)
    {
        return new AnimationData
        {
            Name = name,
            Length = 1f,
            Tracks =
            [
                new AnimationTrack
                {
                    Type = AnimationTrackType.Position,
                    Path = AnimationData.BonePath(skeleton.JointNames[joint], "position"),
                    Times = [0f, 1f],
                    Vectors = [value, value],
                },
            ],
        };
    }

    private static (GameObject Root, AnimationPlayer Player, PoseTarget Target, Skeleton Skeleton) Create()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        Scene.Scene scene = new("Layers");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "rig";
        AnimationLibrary library = new();
        library.AddAnimation("Root", JointAnimation(skeleton, 0, new Vector3(0f, 1f, 0f), "Root"));
        library.AddAnimation("Middle", JointAnimation(skeleton, 1, new Vector3(0f, 5f, 0f), "Middle"));
        player.AddLibrary(string.Empty, library);
        return (root, player, target, skeleton);
    }

    [Fact]
    public void OverrideLayerOnlyReplacesTheJointsItAnimates()
    {
        (_, AnimationPlayer player, PoseTarget target, Skeleton skeleton) = Create();
        player.Play("Root", 0f);
        AnimationClipLayer top = player.AddClipLayer("UpperBody");
        player.Play("Middle", 0f, 1f, false, 1);
        Assert.Equal(2, player.Layers.Count);

        player.Advance(0.1f);

        Assert.Equal(1f, target.Pose![0].M24, 3);
        Assert.Equal(5f, target.Pose![1].M24, 3);
        _ = top;
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void MaskedLayerLeavesUnmaskedJointsAlone()
    {
        (_, AnimationPlayer player, PoseTarget target, Skeleton skeleton) = Create();
        player.Play("Root", 0f);
        AnimationClipLayer top = player.AddClipLayer("Arms", mask: Mask(skeleton, "Middle"));
        player.Play("Middle", 0f, 1f, false, 1);

        player.Advance(0.1f);

        Assert.Equal(1f, target.Pose![0].M24, 3);
        Assert.Equal(5f, target.Pose![2].M24, 3);
        _ = top;
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void LayerWeightBlendsTowardsTheLayersBelow()
    {
        (_, AnimationPlayer player, PoseTarget target, Skeleton skeleton) = Create();
        player.Play("Middle", 0f);
        player.AddClipLayer("Half", weight: 0.5f);
        player.Play("Root", 0f, 1f, false, 1);
        _ = skeleton;

        player.Advance(0.1f);

        Assert.Equal(4.5f, target.Pose![1].M24, 3);
        Assert.Equal(0.5f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void DisabledOrZeroWeightLayersDoNotContribute()
    {
        (_, AnimationPlayer player, PoseTarget target, _) = Create();
        player.Play("Middle", 0f);
        AnimationClipLayer disabled = player.AddClipLayer("Disabled");
        player.Play("Root", 0f, 1f, false, 1);
        disabled.Enabled = false;

        player.Advance(0.1f);
        Assert.Equal(0f, target.Pose![0].M24, 3);

        disabled.Enabled = true;
        disabled.Weight = 0f;
        player.Advance(0.1f);
        Assert.Equal(0f, target.Pose![0].M24, 3);

        disabled.Weight = 1f;
        player.Advance(0.1f);
        Assert.Equal(1f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void AdditiveLayerAddsItsDeltaOnTopOfTheBasePose()
    {
        (_, AnimationPlayer player, PoseTarget target, Skeleton skeleton) = Create();
        AnimationLibrary library = player.GetLibrary(string.Empty)!;
        library.RemoveAnimation("Root");
        library.AddAnimation("RootLow", JointAnimation(skeleton, 0, new Vector3(0f, 1f, 0f), "RootLow"));
        library.AddAnimation("RootHigh", JointAnimation(skeleton, 0, new Vector3(0f, 4f, 0f), "RootHigh"));
        player.Play("RootLow", 0f);
        player.AddClipLayer("Additive", weight: 0.5f, blendMode: AnimationLayerBlendMode.Additive);
        player.Play("RootHigh", 0f, 1f, false, 1);

        player.Advance(0.1f);

        Assert.Equal(3f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void CurveTracksAreExposedToCode()
    {
        (_, AnimationPlayer player, _, Skeleton skeleton) = Create();
        AnimationData animated = new()
        {
            Name = "Curved",
            Length = 1f,
            Tracks =
            [
                new AnimationTrack
                {
                    Type = AnimationTrackType.Value,
                    Path = AnimationData.ValuePath("speed"),
                    Times = [0f, 1f],
                    Floats = [0.5f, 2.5f],
                },
                new AnimationTrack
                {
                    Type = AnimationTrackType.Position,
                    Path = AnimationData.BonePath(skeleton.JointNames[0], "position"),
                    Times = [0f, 1f],
                    Vectors = [Vector3.Zero, Vector3.Zero],
                },
            ],
        };
        player.GetLibrary(string.Empty)!.AddAnimation("Curved", animated);
        player.Play("Curved", 0f);

        player.Advance(0.25f);

        Assert.Equal(1f, player.GetCurveValue("value/speed"), 3);
        Assert.True(player.TryGetCurveValue("value/speed", out float value));
        Assert.Equal(1f, value, 3);
        Assert.Equal(-1f, player.GetCurveValue("value/missing", -1f), 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void CurveTracksReactToLiveEdits()
    {
        (_, AnimationPlayer player, _, Skeleton skeleton) = Create();
        AnimationData animated = new()
        {
            Name = "Edited",
            Length = 1f,
            Tracks =
            [
                new AnimationTrack
                {
                    Type = AnimationTrackType.Value,
                    Path = AnimationData.ValuePath("blend"),
                    Times = [0f, 1f],
                    Floats = [0f, 0f],
                },
            ],
        };
        player.GetLibrary(string.Empty)!.AddAnimation("Edited", animated);
        player.Play("Edited", 0f);
        player.Advance(0.1f);
        Assert.Equal(0f, player.GetCurveValue("value/blend"), 3);

        AnimationTrack track = animated.Track("value/blend")!;
        track.Floats = [0.75f, 0.75f];
        player.Advance(0.1f);

        Assert.Equal(0.75f, player.GetCurveValue("value/blend"), 3);
        _ = skeleton;
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void PoseModifiersRunInOrderAndAfterThePoseIsBuilt()
    {
        (GameObject root, AnimationPlayer player, _, _) = Create();
        List<string> log = [];
        Recorder late = new() { Tag = "late", Order = 20, Log = log };
        Recorder early = new() { Tag = "early", Order = 10, Log = log };
        player.AddPoseModifier(late);
        player.AddPoseModifier(early);

        Assert.Equal(2, player.PoseModifiers.Count);

        player.Advance(0.1f);

        Assert.Equal(new string[] { "early", "late" }, log);
        Assert.Equal(1, early.Runs);
        Assert.Equal(1, late.Runs);

        player.RemovePoseModifier(early);
        log.Clear();
        player.Advance(0.1f);
        Assert.Equal(new string[] { "late" }, log);
        Assert.Equal(1, early.Runs);
        Assert.Equal(2, late.Runs);
        _ = root;
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void AdditiveLayerIgnoresUnmaskedJoints()
    {
        (_, AnimationPlayer player, PoseTarget target, Skeleton skeleton) = Create();
        AnimationLibrary library = player.GetLibrary(string.Empty)!;
        library.AddAnimation("TipAdd", JointAnimation(skeleton, 2, new Vector3(0f, 3f, 0f), "TipAdd"));
        player.Play("Middle", 0f);
        player.AddClipLayer("AdditiveTip", weight: 1f, blendMode: AnimationLayerBlendMode.Additive, mask: Mask(skeleton, "Tip"));
        player.Play("TipAdd", 0f, 1f, false, 1);

        player.Advance(0.1f);

        Assert.Equal(6f, target.Pose![2].M24, 3);
        Assert.Equal(4f, target.Pose![1].M24, 3);
        AnimationModelResolver.Reset();
    }

    private static AvatarMask Mask(Skeleton skeleton, params string[] joints)
    {
        AvatarMask mask = AvatarMask.None(skeleton);
        foreach (string joint in joints)
        {
            int index = skeleton.IndexOf(joint);
            if (index >= 0)
                mask[index] = true;
        }
        return mask;
    }
}
