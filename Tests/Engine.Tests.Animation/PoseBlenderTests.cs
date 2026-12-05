using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class PoseBlenderTests
{
    private static AnimationPose Pose(Skeleton skeleton, Vector3 translation, Quaternion rotation)
    {
        AnimationPose pose = new(skeleton);
        pose.SetLocalTRS(0, translation, rotation, Vector3.One);
        return pose;
    }

    [Fact]
    public void SingleLayerAtFullWeightIsCopiedVerbatim()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose source = Pose(skeleton, new Vector3(1f, 2f, 3f), Quaternion.FromYawPitchRoll(0.4f, 0f, 0f));
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination, [new PoseLayer(source)]);

        Assert.Equal(new Vector3(1f, 2f, 3f), destination.Translations[0]);
        Assert.InRange(Quaternion.Angle(source.Rotations[0], destination.Rotations[0]), 0f, 1e-3f);
    }

    [Fact]
    public void TwoLayersBlendHalfAndHalf()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose left = Pose(skeleton, new Vector3(0f, 0f, 0f), Quaternion.Identity);
        AnimationPose right = Pose(skeleton, new Vector3(4f, 0f, 0f), Quaternion.FromYawPitchRoll(2f * MathF.PI / 3f, 0f, 0f));
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination,
        [
            new PoseLayer(left) { Weight = 0.5f },
            new PoseLayer(right) { Weight = 0.5f },
        ]);

        Assert.Equal(new Vector3(2f, 0f, 0f), destination.Translations[0]);
        Assert.InRange(Quaternion.Angle(destination.Rotations[0], Quaternion.FromYawPitchRoll(MathF.PI / 3f, 0f, 0f)), 0f, 1e-2f);
    }

    [Fact]
    public void WeightsAreNormalizedAcrossLayers()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose left = Pose(skeleton, new Vector3(1f, 0f, 0f), Quaternion.Identity);
        AnimationPose right = Pose(skeleton, new Vector3(3f, 0f, 0f), Quaternion.Identity);
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination,
        [
            new PoseLayer(left) { Weight = 1f },
            new PoseLayer(right) { Weight = 3f },
        ]);

        Assert.Equal(new Vector3(2.5f, 0f, 0f), destination.Translations[0]);
    }

    [Fact]
    public void MaskedJointsFallBackToTheRestPose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose source = Pose(skeleton, new Vector3(5f, 0f, 0f), Quaternion.Identity);
        source.SetLocalTRS(1, new Vector3(0f, 0f, 9f), Quaternion.Identity, Vector3.One);
        float[] mask = [1f, 0f, 0f];
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination, [new PoseLayer(source) { JointWeights = mask }]);

        Assert.Equal(new Vector3(5f, 0f, 0f), destination.Translations[0]);
        Assert.Equal(new Vector3(0f, 1f, 0f), destination.Translations[1]);
    }

    [Fact]
    public void WeightBelowThresholdUsesTheRestPose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose source = Pose(skeleton, new Vector3(5f, 0f, 0f), Quaternion.Identity);
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination, [new PoseLayer(source) { Weight = 0.05f }]);

        Assert.Equal(Vector3.Zero, destination.Translations[0]);
    }

    [Fact]
    public void ZeroAndInvalidWeightsAreIgnored()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose source = Pose(skeleton, new Vector3(5f, 0f, 0f), Quaternion.Identity);
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination,
        [
            new PoseLayer(source) { Weight = 0f },
            new PoseLayer(source) { Weight = float.NaN },
            new PoseLayer(source) { Weight = float.PositiveInfinity },
        ]);

        Assert.Equal(Vector3.Zero, destination.Translations[0]);

        blender.Blend(destination, []);

        Assert.Equal(Vector3.Zero, destination.Translations[0]);
    }

    [Fact]
    public void AdditiveLayerOffsetsTheResult()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose baseline = Pose(skeleton, new Vector3(1f, 0f, 0f), Quaternion.Identity);
        AnimationPose delta = Pose(skeleton, new Vector3(0f, 2f, 0f), Quaternion.FromYawPitchRoll(MathF.PI / 2f, 0f, 0f));
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination,
        [
            new PoseLayer(baseline),
            new PoseLayer(delta) { Additive = true },
        ]);

        Assert.Equal(new Vector3(1f, 2f, 0f), destination.Translations[0]);
        Assert.InRange(Quaternion.Angle(destination.Rotations[0], Quaternion.FromYawPitchRoll(MathF.PI / 2f, 0f, 0f)), 0f, 1e-2f);
    }

    [Fact]
    public void AdditiveWeightScalesTheDelta()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose baseline = Pose(skeleton, new Vector3(1f, 0f, 0f), Quaternion.Identity);
        AnimationPose delta = Pose(skeleton, new Vector3(0f, 4f, 0f), Quaternion.FromYawPitchRoll(MathF.PI / 2f, 0f, 0f));
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination,
        [
            new PoseLayer(baseline),
            new PoseLayer(delta) { Additive = true, Weight = 0.5f },
        ]);

        Assert.Equal(new Vector3(1f, 2f, 0f), destination.Translations[0]);
        Assert.InRange(Quaternion.Angle(destination.Rotations[0], Quaternion.FromYawPitchRoll(MathF.PI / 4f, 0f, 0f)), 0f, 1e-2f);
    }

    [Fact]
    public void AdditiveLayerWithoutBaseStillAppliesToTheRestPose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose delta = Pose(skeleton, new Vector3(0f, 3f, 0f), Quaternion.Identity);
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination, [new PoseLayer(delta) { Additive = true }]);

        Assert.Equal(new Vector3(0f, 3f, 0f), destination.Translations[0]);
    }

    [Fact]
    public void BlendedPoseDrivesSkinning()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose source = Pose(skeleton, Vector3.Zero, Quaternion.Identity);
        source.SetLocalTRS(1, new Vector3(0f, 1f, 0f), Quaternion.FromYawPitchRoll(0f, 0f, MathF.PI / 2f), Vector3.One);
        source.LocalToModel();
        AnimationPose destination = new(skeleton);
        PoseBlender blender = new(skeleton.JointCount);

        blender.Blend(destination, [new PoseLayer(source)]);
        destination.UpdateModelAndSkinning();

        Vector3 tip = new(destination.ModelMatrices[2].M14, destination.ModelMatrices[2].M24, destination.ModelMatrices[2].M34);
        Assert.InRange(Vector3.Distance(new Vector3(-1f, 1f, 0f), tip), 0f, 1e-3f);
    }

    [Fact]
    public void MaskHelpersToggleBranches()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AvatarMask mask = AvatarMask.All(skeleton);
        Assert.Equal([1f, 1f, 1f], mask.GetJointWeights());

        mask.SetBranch(skeleton, 1, false);

        Assert.True(mask[0]);
        Assert.False(mask[1]);
        Assert.False(mask[2]);
        Assert.Equal([1f, 0f, 0f], mask.GetJointWeights());

        mask.SetAll(false);
        Assert.Equal([0f, 0f, 0f], mask.GetJointWeights());

        mask[0] = true;
        Assert.Equal([1f, 0f, 0f], mask.GetJointWeights());
        Assert.Same(mask.GetJointWeights(), mask.GetJointWeights());
        Assert.True(mask.Clone()[0]);
        Assert.False(mask.Clone()[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => mask[9] = true);
        Assert.Throws<ArgumentException>(() => AvatarMask.All(Skeleton.Empty).SetBranch(skeleton, 0, false));
    }
}
