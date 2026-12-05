using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class RootMotionTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = "rig";

        public Matrix4x4[]? Pose { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices) => Pose = skinningMatrices.ToArray();
    }

    private static (GameObject Root, AnimationPlayer Player, PoseTarget Target) Create(int joint = 0, float distance = 4f)
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip walk = TestRig.TranslationClip(skeleton, joint, distance);
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        Scene.Scene scene = new("RootMotion");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "rig";
        player.RootMotionTrack = AnimationData.BonePath(skeleton.JointNames[joint], "position");
        player.Loop = true;
        player.AddLibrary(string.Empty, AnimationLibrary.FromClip(walk, skeleton));
        player.Play("Translation", 0f);
        return (root, player, target);
    }

    [Fact]
    public void ExposesRootTranslationAsFrameDeltasAndRemovesItFromThePose()
    {
        (GameObject root, AnimationPlayer player, PoseTarget target) = Create();
        Vector3 accumulated = Vector3.Zero;
        for (int frame = 0; frame < 12; frame++)
        {
            player.Advance(1f / 6f);
            accumulated += player.RootMotionPositionDelta;
        }

        Assert.True(accumulated.Y > 1f, accumulated.ToString());
        Matrix4x4 rootSkinning = target.Pose![0];
        Assert.Equal(1f, rootSkinning.M11, 3);
        Assert.Equal(1f, rootSkinning.M22, 3);
        Assert.Equal(1f, rootSkinning.M33, 3);
        Assert.InRange(MathF.Abs(rootSkinning.M14) + MathF.Abs(rootSkinning.M24) + MathF.Abs(rootSkinning.M34), 0f, 1e-3f);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void RootMotionDoesNotJumpWhenTheClipLoops()
    {
        (_, AnimationPlayer player, _) = Create();
        float largest = 0f;
        Vector3 accumulated = Vector3.Zero;
        List<float> deltas = [];
        for (int frame = 0; frame < 24; frame++)
        {
            player.Advance(1f / 6f);
            deltas.Add(player.RootMotionPositionDelta.Y);
            largest = MathF.Max(largest, player.RootMotionPositionDelta.Length);
            accumulated += player.RootMotionPositionDelta;
        }

        Assert.True(accumulated.Y > 1f, accumulated.ToString());
        Assert.True(largest < 1f, $"root motion wrapped: {largest} [{string.Join(", ", deltas)}]");
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void WithoutARootMotionBoneTheClipStaysInPlace()
    {
        (_, AnimationPlayer player, PoseTarget target) = Create();
        player.RootMotionTrack = string.Empty;
        for (int frame = 0; frame < 6; frame++)
            player.Advance(1f / 6f);

        Assert.Equal(Vector3.Zero, player.RootMotionPositionDelta);
        Assert.Equal(0f, target.Pose![0].M24, 3);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void RootMotionDeltaTracksThePlaybackSpeed()
    {
        (_, AnimationPlayer fast, _) = Create();
        fast.SpeedScale = 2f;
        fast.Advance(1f / 6f);
        fast.Advance(1f / 6f);
        float fastDelta = fast.RootMotionPositionDelta.Length;

        (_, AnimationPlayer slow, _) = Create();
        slow.SpeedScale = 0.5f;
        slow.Advance(1f / 6f);
        slow.Advance(1f / 6f);
        float slowDelta = slow.RootMotionPositionDelta.Length;

        Assert.True(fastDelta > 0f);
        Assert.True(fastDelta > slowDelta * 2f, $"{fastDelta} vs {slowDelta}");
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void RootMotionFollowsTheConfiguredBone()
    {
        (_, AnimationPlayer player, PoseTarget target) = Create(joint: 1);
        player.Advance(1f / 6f);
        player.Advance(1f / 6f);

        Assert.True(player.RootMotionPositionDelta.Length > 0f);
        Assert.Equal(0f, target.Pose![0].M24, 3);
        Assert.Equal(4f / 3f, player.RootMotionPosition.Y, 3);
        AnimationModelResolver.Reset();
    }
}
