using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class AnimationMixerTargetTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = string.Empty;

        public Matrix4x4[]? Pose { get; private set; }

        public int PoseCount { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices)
        {
            Pose = skinningMatrices.ToArray();
            PoseCount++;
        }
    }

    private static (Scene.Scene Scene, GameObject Root, AnimationPlayer Player) CreateRig()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip clip = TestRig.LinearTranslationClip(skeleton);
        AnimationModelResolver.SkeletonResolver = name => name == "rig" ? skeleton : null;
        Scene.Scene scene = new("Mixer");
        GameObject root = scene.CreateObject("Character");
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "rig";
        player.AddLibrary(string.Empty, AnimationLibrary.FromClip(clip, skeleton));
        player.Play("Linear", 0f);
        return (scene, root, player);
    }

    [Fact]
    public void DrivesRenderersOnChildObjectsAndIgnoresUnrelatedTrees()
    {
        (Scene.Scene scene, GameObject root, AnimationPlayer player) = CreateRig();
        GameObject body = scene.CreateObject("Body", root);
        PoseTarget outer = body.AddComponent<PoseTarget>();
        PoseTarget inner = scene.CreateObject("Head", body).AddComponent<PoseTarget>();
        PoseTarget other = scene.CreateObject("Other", scene.CreateObject("Unrelated")).AddComponent<PoseTarget>();

        player.Advance(0.5f);

        Assert.NotNull(outer.Skeleton);
        Assert.Same(outer.Skeleton, inner.Skeleton);
        Assert.Equal(3, outer.Pose!.Length);
        Assert.NotNull(inner.Pose);
        Assert.Null(other.Skeleton);
        Assert.Null(other.Pose);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void DrivesTargetsOnTheMixerObject()
    {
        (Scene.Scene _, GameObject root, AnimationPlayer player) = CreateRig();
        PoseTarget self = root.AddComponent<PoseTarget>();

        player.Advance(0.5f);

        Assert.NotNull(self.Skeleton);
        Assert.Equal(3, self.Pose!.Length);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void AppliesTheSamePoseToEveryTargetAndKeepsAdvancing()
    {
        (Scene.Scene scene, GameObject root, AnimationPlayer player) = CreateRig();
        PoseTarget first = scene.CreateObject("First", root).AddComponent<PoseTarget>();
        PoseTarget second = scene.CreateObject("Second", root).AddComponent<PoseTarget>();

        player.Advance(0.2f);

        Assert.Equal(first.Pose, second.Pose);
        Assert.Equal(1, first.PoseCount);

        player.Advance(0.2f);

        Assert.Equal(first.Pose, second.Pose);
        Assert.Equal(2, first.PoseCount);
        Assert.Equal(2, second.PoseCount);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void WeighsPosesTowardsTheRestPose()
    {
        (Scene.Scene scene, GameObject root, AnimationPlayer full) = CreateRig();
        PoseTarget fullTarget = scene.CreateObject("Full", root).AddComponent<PoseTarget>();
        full.Advance(0.1f);

        (Scene.Scene halfScene, GameObject halfRoot, AnimationPlayer half) = CreateRig();
        PoseTarget halfTarget = halfScene.CreateObject("Half", halfRoot).AddComponent<PoseTarget>();
        half.Weight = 0.5f;
        half.Advance(0.1f);

        Assert.NotEqual(0f, fullTarget.Pose![0].M24);
        Assert.Equal(fullTarget.Pose[0].M24 * 0.5f, halfTarget.Pose![0].M24, 4);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void StopsDrivingWhenInactive()
    {
        (Scene.Scene scene, GameObject root, AnimationPlayer player) = CreateRig();
        PoseTarget target = scene.CreateObject("Body", root).AddComponent<PoseTarget>();

        player.Active = false;
        player.Advance(0.5f);

        Assert.Null(target.Pose);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void DrivesEveryTargetWithoutAModelKeyWhenTheModelIsAssigned()
    {
        (Scene.Scene scene, GameObject root, AnimationPlayer player) = CreateRig();
        PoseTarget first = scene.CreateObject("First", root).AddComponent<PoseTarget>();
        PoseTarget second = scene.CreateObject("Second", root).AddComponent<PoseTarget>();
        first.ModelKey = string.Empty;

        player.Advance(0.5f);

        Assert.NotNull(first.Pose);
        Assert.NotNull(second.Pose);
        AnimationModelResolver.Reset();
    }
}
