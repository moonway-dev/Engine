using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class AnimationSamplerTests
{
    [Fact]
    public void WrapsAndClampsTime()
    {
        Assert.Equal(0.5f, AnimationSampler.WrapTime(1.5f, 1f, loop: true), 4);
        Assert.Equal(0.5f, AnimationSampler.WrapTime(-0.5f, 1f, loop: true), 4);
        Assert.Equal(0.25f, AnimationSampler.WrapTime(2.25f, 1f, loop: true), 4);
        Assert.Equal(1f, AnimationSampler.WrapTime(1.5f, 1f, loop: false), 4);
        Assert.Equal(0f, AnimationSampler.WrapTime(-2f, 1f, loop: false), 4);
        Assert.Equal(0f, AnimationSampler.WrapTime(3f, 0f, loop: true), 4);
        Assert.Equal(0f, AnimationSampler.WrapTime(float.NaN, 1f, loop: true), 4);
    }

    [Fact]
    public void FindsTheSegmentAroundTheTime()
    {
        float[] times = [0f, 0.5f, 1f];

        AnimationSampler.FindSegment(times, -1f, out int before, out float beforeAlpha);
        Assert.Equal(0, before);
        Assert.Equal(0f, beforeAlpha);

        AnimationSampler.FindSegment(times, 0.25f, out int middle, out float middleAlpha);
        Assert.Equal(0, middle);
        Assert.Equal(0.5f, middleAlpha, 4);

        AnimationSampler.FindSegment(times, 0.5f, out int exact, out float exactAlpha);
        Assert.Equal(1, exact);
        Assert.Equal(0f, exactAlpha);

        AnimationSampler.FindSegment(times, 9f, out int after, out float afterAlpha);
        Assert.Equal(1, after);
        Assert.Equal(1f, afterAlpha);

        AnimationSampler.FindSegment([], 0f, out int empty, out float emptyAlpha);
        Assert.Equal(0, empty);
        Assert.Equal(0f, emptyAlpha);

        AnimationSampler.FindSegment([0.25f], 0.25f, out int single, out float singleAlpha);
        Assert.Equal(0, single);
        Assert.Equal(1f, singleAlpha);
    }

    [Fact]
    public void SamplesLinearTranslationBetweenKeys()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip clip = TestRig.LinearTranslationClip(skeleton, duration: 1f, keys: 3);
        AnimationPose pose = new(skeleton);

        AnimationSampler.Sample(clip, 0.25f, pose);

        Assert.Equal(0.5f, pose.Translations[0].Y, 4);
        Assert.Equal(new Vector3(0f, 1f, 0f), pose.Translations[1]);
        Assert.Equal(new Vector3(0f, 1f, 0f), pose.Translations[2]);
    }

    [Fact]
    public void SamplesLoopingClipAndClampsWhenNotLooping()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip clip = TestRig.LinearTranslationClip(skeleton, duration: 1f, keys: 3);
        AnimationPose pose = new(skeleton);

        AnimationSampler.Sample(clip, 1.25f, pose);
        Assert.Equal(0.5f, pose.Translations[0].Y, 4);

        AnimationSampler.Sample(clip, 1.25f, pose, loop: false);
        Assert.Equal(2f, pose.Translations[0].Y, 4);
    }

    [Fact]
    public void SamplesStepInterpolationByHoldingTheLeftKey()
    {
        Skeleton skeleton = TestRig.TwoBone();
        JointTrack track = new(
            [new Vector3(0f, 0f, 0f), new Vector3(0f, 5f, 0f)],
            [Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One],
            [(byte)KeyInterpolation.Step, (byte)KeyInterpolation.Step]);
        AnimationClip clip = new("Step", [0f, 1f], [track]);

        AnimationPose pose = new(skeleton);
        AnimationSampler.Sample(clip, 0.9f, pose);

        Assert.Equal(0f, pose.Translations[0].Y, 4);
    }

    [Fact]
    public void SamplesCubicInterpolationThroughEveryKey()
    {
        Skeleton skeleton = TestRig.TwoBone();
        int keys = 5;
        float[] times = new float[keys];
        Vector3[] translations = new Vector3[keys];
        Quaternion[] rotations = new Quaternion[keys];
        Vector3[] scales = new Vector3[keys];
        byte[] interpolation = new byte[keys];
        for (int index = 0; index < keys; index++)
        {
            times[index] = index;
            translations[index] = new Vector3(0f, index * index, 0f);
            rotations[index] = Quaternion.Identity;
            scales[index] = Vector3.One;
            interpolation[index] = (byte)KeyInterpolation.Cubic;
        }
        JointTrack track = new(translations, rotations, scales, interpolation);
        AnimationClip clip = new("Cubic", times, [track]);
        AnimationPose pose = new(skeleton);

        foreach (float time in new[] { 0f, 1f, 2f, 3f, 4f })
        {
            AnimationSampler.Sample(clip, time, pose, loop: false);
            Assert.Equal(time * time, pose.Translations[0].Y, 3);
        }

        AnimationSampler.Sample(clip, 1.5f, pose, loop: false);
        Assert.InRange(pose.Translations[0].Y, 1f, 4f);
        Assert.NotEqual(2.5f, pose.Translations[0].Y, 3);
    }

    [Fact]
    public void SampleDeltaReportsZeroForAReferencePose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip clip = TestRig.LinearTranslationClip(skeleton);
        AnimationPose reference = new(skeleton);
        AnimationPose destination = new(skeleton);
        AnimationSampler.Sample(clip, 0.5f, reference, loop: false);

        AnimationSampler.SampleDelta(clip, 0.5f, reference, destination, loop: false);

        Assert.Equal(Vector3.Zero, destination.Translations[0]);
        Assert.Equal(Quaternion.Identity.X, destination.Rotations[0].X, 5);
        Assert.Equal(Quaternion.Identity.W, destination.Rotations[0].W, 5);
        Assert.Equal(Vector3.Zero, destination.Scales[0]);
    }

    [Fact]
    public void RejectsClipWithMoreJointsThanPose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        JointTrack track = new([Vector3.Zero], [Quaternion.Identity], [Vector3.One]);
        AnimationClip clip = new("Wide", [0f], [track, track, track, track]);
        AnimationPose pose = new(skeleton);

        Assert.Throws<ArgumentException>(() => AnimationSampler.Sample(clip, 0f, pose));
    }

    [Fact]
    public void EmptyClipKeepsTheRestPose()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose pose = new(skeleton);
        pose.SetLocalTRS(0, new Vector3(9f, 9f, 9f), Quaternion.Identity, Vector3.One);

        AnimationSampler.Sample(AnimationClip.Empty, 1f, pose);

        Assert.Equal(Vector3.Zero, pose.Translations[0]);
        Assert.Equal(0, AnimationClip.Empty.AnimatedJointCount);
    }

    [Fact]
    public void ClipValidatesInputs()
    {
        JointTrack track = new([Vector3.Zero, Vector3.One], [Quaternion.Identity, Quaternion.Identity], [Vector3.One, Vector3.One]);
        Assert.Throws<ArgumentException>(() => new AnimationClip("dup", [0f, 0f], [track]));
        Assert.Throws<ArgumentException>(() => new AnimationClip("down", [1f, 0.5f], [track]));
        Assert.Throws<ArgumentException>(() => new JointTrack([Vector3.Zero], [Quaternion.Identity, Quaternion.Identity], [Vector3.One]));
        Assert.Throws<ArgumentException>(() => new JointTrack([], [], []));
        Assert.Throws<ArgumentException>(() => new JointTrack([Vector3.Zero, Vector3.One], [Quaternion.Identity, Quaternion.Identity], [Vector3.One, Vector3.One], [0]));
        AnimationClip clip = new("tracks", [0f, 1f], [track, null]);
        Assert.Equal(1, clip.AnimatedJointCount);
        Assert.Equal(1f, clip.Duration, 4);
        Assert.Equal(30f, clip.FrameRate, 4);
    }
}
