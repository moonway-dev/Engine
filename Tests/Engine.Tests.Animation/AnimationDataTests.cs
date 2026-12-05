using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class AnimationDataTests
{
    private static AnimationTrack PositionTrack(float[] times, Vector3[] values) => new()
    {
        Type = AnimationTrackType.Position,
        Path = "bones/Root/position",
        Times = times,
        Vectors = values,
    };

    [Fact]
    public void FromClipAnimationKeepsInterpolationTangentsAndEvents()
    {
        float[] times = [0f, 0.5f, 1f];
        JointTrack joint = new(
            [Vector3.Zero, new Vector3(0f, 1f, 0f), Vector3.Zero],
            [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One, Vector3.One],
            interpolation: [(byte)KeyInterpolation.Cubic, (byte)KeyInterpolation.Step, (byte)KeyInterpolation.Cubic],
            tangentIn: [new Vector3(0f, 2f, 0f), new Vector3(0f, -2f, 0f), Vector3.Zero],
            tangentOut: [new Vector3(0f, 2f, 0f), new Vector3(0f, -2f, 0f), Vector3.Zero]);
        AnimationClip clip = new("Move", times, [joint])
        {
            Events = [new AnimationEvent("Footstep", 0.5f)],
            Loops = false,
        };

        AnimationData data = AnimationLibrary.FromClipAnimation(clip, TestRig.TwoBone());

        Assert.Equal("bones/Root/position", data.Tracks[0].Path);
        Assert.Equal(AnimationInterpolationType.Cubic, data.Tracks[0].InterpolationAt(0));
        Assert.Equal(AnimationInterpolationType.Nearest, data.Tracks[0].InterpolationAt(1));
        Assert.True(data.Tracks[0].HasTangents);
        Assert.Equal(AnimationLoopMode.None, data.LoopMode);
        Assert.Equal("Footstep", Assert.Single(data.Events).Name);
    }

    [Fact]
    public void ClipConversionRoundTripsCubicSampling()
    {
        float[] times = [0f, 0.5f, 1f];
        Vector3[] translations = [Vector3.Zero, new Vector3(0f, 1f, 0f), Vector3.Zero];
        JointTrack joint = new(
            translations,
            [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One, Vector3.One],
            interpolation: [(byte)KeyInterpolation.Cubic, (byte)KeyInterpolation.Cubic, (byte)KeyInterpolation.Cubic],
            tangentIn: [new Vector3(0f, 2f, 0f), new Vector3(0f, -2f, 0f), Vector3.Zero],
            tangentOut: [new Vector3(0f, 2f, 0f), new Vector3(0f, -2f, 0f), Vector3.Zero]);
        AnimationClip clip = new("Move", times, [joint]);
        Skeleton skeleton = TestRig.TwoBone();

        AnimationData data = AnimationLibrary.FromClipAnimation(clip, skeleton);
        AnimationClip roundTripped = AnimationLibrary.FromClip(clip, skeleton).ToClip(skeleton);

        joint.Sample(0, 0.5f, out Vector3 expectedTranslation, out Quaternion expectedRotation, out Vector3 expectedScale);
        roundTripped.Tracks[0]!.Sample(0, 0.5f, out Vector3 translation, out Quaternion rotation, out Vector3 scale);

        Assert.Equal(expectedTranslation.Y, translation.Y, 3);
        Assert.Equal(expectedRotation, rotation);
        Assert.Equal(expectedScale, scale);
        Assert.Equal(3, data.Tracks.Length);
    }

    [Fact]
    public void ToClipResamplesTracksWithDifferentTimelines()
    {
        Quaternion turn = Quaternion.FromYawPitchRoll(MathUtil.DegToRad * 90f, 0f, 0f);
        AnimationData data = new()
        {
            Tracks =
            [
                PositionTrack([0f, 1f], [Vector3.Zero, new Vector3(1f, 0f, 0f)]),
                new AnimationTrack
                {
                    Type = AnimationTrackType.Rotation,
                    Path = "bones/Root/rotation",
                    Times = [0f, 0.5f, 1f],
                    Quaternions = [Quaternion.Identity, turn, Quaternion.Identity],
                },
            ],
        };
        AnimationLibrary library = new();
        Assert.True(library.AddAnimation("Mixed", data));

        AnimationClip clip = library.ToClip(TestRig.TwoBone());

        Assert.Equal(new float[] { 0f, 0.5f, 1f }, clip.Times);
        JointTrack joint = clip.Tracks[0]!;
        Assert.Equal(3, joint.KeyCount);
        Assert.Equal(0.5f, joint.Translations[1].X, 4);
        Assert.Equal(turn, joint.Rotations[1]);
    }

    [Fact]
    public void OptimizeRemovesCollinearKeysAndKeepsTheSampledShape()
    {
        AnimationTrack track = PositionTrack([0f, 0.5f, 1f], [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f)]);
        AnimationData data = new() { Tracks = [track] };
        Vector3 before = data.SampleVector(track, 0.25f, Vector3.Zero);

        data.Optimize();

        Assert.Equal(2, track.KeyCount);
        Assert.True(Vector3.Distance(before, data.SampleVector(track, 0.25f, Vector3.Zero)) < 1e-3f);
    }

    [Fact]
    public void OptimizeKeepsKeysThatCarryTheCurve()
    {
        AnimationTrack track = PositionTrack([0f, 0.5f, 1f], [Vector3.Zero, new Vector3(0f, 2f, 0f), Vector3.Zero]);
        AnimationData data = new() { Tracks = [track] };

        data.Optimize();

        Assert.Equal(3, track.KeyCount);
        Assert.Equal(2f, data.SampleVector(track, 0.5f, Vector3.Zero).Y, 4);
    }

    [Fact]
    public void OptimizeHandlesTracksWithoutExtraArrays()
    {
        AnimationTrack track = new()
        {
            Type = AnimationTrackType.Value,
            Path = "value/weight",
            Times = [0f, 0.25f, 0.5f, 0.75f, 1f],
            Floats = [0f, 1f, 2f, 3f, 4f],
        };
        AnimationData data = new() { Tracks = [track] };

        data.Optimize();

        Assert.Equal(2, track.KeyCount);
        Assert.Equal(4f, track.Floats[^1], 4);
    }

    [Fact]
    public void RenameAnimationRejectsTakenNamesWithoutLosingTheSource()
    {
        AnimationLibrary library = new();
        Assert.True(library.AddAnimation("Walk", new AnimationData()));
        Assert.True(library.AddAnimation("Run", new AnimationData()));

        Assert.False(library.RenameAnimation("Walk", "Run"));
        Assert.True(library.HasAnimation("Walk"));
        Assert.True(library.HasAnimation("Run"));
        Assert.Equal("Walk", library.GetAnimation("Walk")!.Name);

        Assert.True(library.RenameAnimation("Walk", "Sprint"));
        Assert.False(library.HasAnimation("Walk"));
        Assert.Equal("Sprint", library.GetAnimation("Sprint")!.Name);
    }

    [Fact]
    public void AddAnimationRejectsDuplicateAndEmptyNames()
    {
        AnimationLibrary library = new();

        Assert.False(library.AddAnimation(string.Empty, new AnimationData()));
        Assert.True(library.AddAnimation("Walk", new AnimationData()));
        Assert.False(library.AddAnimation("Walk", new AnimationData()));
        Assert.Single(library.AnimationNames);
    }

    [Fact]
    public void NearestInterpolationHoldsThePreviousKey()
    {
        AnimationTrack track = new()
        {
            Type = AnimationTrackType.Position,
            Path = "bones/Root/position",
            Times = [0f, 1f],
            Vectors = [Vector3.Zero, new Vector3(0f, 4f, 0f)],
            Interpolations = [AnimationInterpolationType.Nearest],
        };
        AnimationData data = new() { Tracks = [track] };

        Assert.Equal(Vector3.Zero, data.SampleVector(track, 0.9f, Vector3.Zero));
        Assert.Equal(4f, data.SampleVector(track, 1f, Vector3.Zero).Y, 4);
    }

    [Fact]
    public void WrapTimeHandlesLoopModes()
    {
        AnimationData data = new() { Length = 2f, LoopMode = AnimationLoopMode.Linear };
        Assert.Equal(0.5f, data.WrapTime(2.5f), 4);
        Assert.Equal(1.5f, data.WrapTime(-0.5f), 4);

        data.LoopMode = AnimationLoopMode.None;
        Assert.Equal(2f, data.WrapTime(5f), 4);
        Assert.Equal(0f, data.WrapTime(-1f), 4);

        data.LoopMode = AnimationLoopMode.PingPong;
        Assert.Equal(1f, data.WrapTime(3f), 4);
        Assert.Equal(1.5f, data.WrapTime(2.5f), 4);
    }
}