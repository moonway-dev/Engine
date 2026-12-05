using System.Text.Json;
using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class AnimationClipAssetTests
{
    private static Skeleton Rig()
    {
        return new Skeleton(
            "Rig",
            ["Root", "Middle", "Tip"],
            [-1, 0, 1],
            [
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
            ]);
    }

    private static AnimationClipAsset SampleAsset()
    {
        return new AnimationClipAsset
        {
            Name = "Walk",
            FrameRate = 30f,
            Loop = true,
            Times = [0f, 0.5f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    JointName = "Root",
                    Translations = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.FromYawPitchRoll(0.5f, 0f, 0f), Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One, Vector3.One],
                },
                new AnimationTrackAsset
                {
                    Joint = 2,
                    JointName = "Tip",
                    Translations = [Vector3.Zero, Vector3.Zero, Vector3.Zero],
                    Rotations = [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, new Vector3(2f, 2f, 2f), Vector3.One],
                    Interpolation = [(byte)KeyInterpolation.Step, (byte)KeyInterpolation.Linear, (byte)KeyInterpolation.Linear],
                },
            ],
            Events = [new AnimationEvent("Footstep", 0.25f, 1f)],
        };
    }

    [Fact]
    public void JsonRoundTripPreservesTimesTracksAndEvents()
    {
        AnimationClipAsset asset = SampleAsset();

        string json = JsonSerializer.Serialize(asset, AnimationClipAsset.JsonOptions);
        AnimationClipAsset loaded = JsonSerializer.Deserialize<AnimationClipAsset>(json, AnimationClipAsset.JsonOptions)!;

        loaded.Validate();
        Assert.Equal(asset.Name, loaded.Name);
        Assert.Equal(asset.FrameRate, loaded.FrameRate);
        Assert.Equal(asset.Loop, loaded.Loop);
        Assert.Equal(asset.Times.Length, loaded.Times.Length);
        for (int index = 0; index < asset.Times.Length; index++)
            Assert.Equal(asset.Times[index], loaded.Times[index], 5);
        Assert.Equal(asset.Tracks.Length, loaded.Tracks.Length);
        for (int index = 0; index < asset.Tracks.Length; index++)
        {
            Assert.Equal(asset.Tracks[index].Joint, loaded.Tracks[index].Joint);
            Assert.Equal(asset.Tracks[index].JointName, loaded.Tracks[index].JointName);
            for (int key = 0; key < asset.Times.Length; key++)
            {
                Assert.Equal(asset.Tracks[index].Translations[key].X, loaded.Tracks[index].Translations[key].X, 5);
                Assert.Equal(asset.Tracks[index].Translations[key].Y, loaded.Tracks[index].Translations[key].Y, 5);
                Assert.Equal(asset.Tracks[index].Translations[key].Z, loaded.Tracks[index].Translations[key].Z, 5);
                Assert.Equal(asset.Tracks[index].Rotations[key].W, loaded.Tracks[index].Rotations[key].W, 5);
                Assert.Equal(asset.Tracks[index].Rotations[key].Y, loaded.Tracks[index].Rotations[key].Y, 5);
                Assert.Equal(asset.Tracks[index].Scales[key].X, loaded.Tracks[index].Scales[key].X, 5);
            }
            Assert.Equal(asset.Tracks[index].Interpolation, loaded.Tracks[index].Interpolation);
        }
        Assert.Equal(asset.Events, loaded.Events);
    }

    [Fact]
    public void ToClipSamplesTheSamePoseAsTheAsset()
    {
        Skeleton skeleton = Rig();
        AnimationClipAsset asset = SampleAsset();

        AnimationClip clip = asset.ToClip(skeleton);

        Assert.Equal("Walk", clip.Name);
        Assert.Equal(asset.Duration, clip.Duration);
        Assert.Equal(3, clip.JointCount);
        Assert.Null(clip.Tracks[1]);
        Assert.NotNull(clip.Tracks[0]);
        Assert.NotNull(clip.Tracks[2]);
        Assert.Equal(KeyInterpolation.Step, clip.Tracks[2]!.InterpolationAt(0));
        AnimationPose pose = new(skeleton);
        AnimationSampler.Sample(clip, 0.25f, pose);
        Assert.Equal(0.5f, pose.Translations[0].Y, 4);
        Assert.Equal(1f, pose.Scales[2].X, 4);
        AnimationSampler.Sample(clip, 0.75f, pose);
        Assert.Equal(1.5f, pose.Scales[2].X, 4);
    }

    [Fact]
    public void FromClipKeepsJointNamesAndInterpolation()
    {
        Skeleton skeleton = Rig();
        AnimationClipAsset asset = SampleAsset();
        AnimationClip clip = asset.ToClip(skeleton);

        AnimationClipAsset rebuilt = AnimationClipAsset.FromClip(clip, skeleton);

        Assert.Equal(asset.Tracks.Length, rebuilt.Tracks.Length);
        Assert.Equal("Root", rebuilt.Tracks[0].JointName);
        Assert.Equal("Tip", rebuilt.Tracks[1].JointName);
        Assert.Equal(2, rebuilt.Tracks[1].Joint);
        Assert.Equal((byte)KeyInterpolation.Step, rebuilt.Tracks[1].Interpolation[0]);
    }

    [Fact]
    public void ToClipRemapsTracksByJointName()
    {
        AnimationClipAsset asset = SampleAsset();
        Skeleton reordered = new(
            "Reordered",
            ["Middle", "Tip", "Root"],
            [-1, -1, -1],
            [
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
            ]);

        AnimationClip clip = asset.ToClip(reordered);

        Assert.NotNull(clip.Tracks[2]);
        Assert.NotNull(clip.Tracks[1]);
        Assert.Null(clip.Tracks[0]);
        AnimationPose pose = new(reordered);
        AnimationSampler.Sample(clip, 0.25f, pose);
        Assert.Equal(0.5f, pose.Translations[2].Y, 4);
    }

    [Fact]
    public void ValidateRejectsBrokenClips()
    {
        AnimationClipAsset asset = SampleAsset();
        asset.Times = [0f, 0.5f, 0.25f];
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.Tracks[0].Joint = -1;
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.Tracks = [asset.Tracks[0], asset.Tracks[0].Clone()];
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.Tracks[0].Translations = [Vector3.Zero];
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.Tracks[0].Interpolation = [0];
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.Tracks[0].Interpolation = [0, 0, 9];
        Assert.Throws<InvalidDataException>(asset.Validate);

        asset = SampleAsset();
        asset.FrameRate = 0f;
        Assert.Throws<InvalidDataException>(asset.Validate);
    }

    [Fact]
    public void EditingHelpersKeepTimesAndTracksAligned()
    {
        AnimationClipAsset asset = SampleAsset();
        int index = asset.InsertTime(0.25f);

        Assert.Equal(1, index);
        Assert.Equal([0f, 0.25f, 0.5f, 1f], asset.Times);
        foreach (AnimationTrackAsset track in asset.Tracks)
            Assert.Equal(asset.Times.Length, track.KeyCount);
        Assert.Equal(asset.Tracks[0].Translations[index], asset.Tracks[0].Translations[0]);

        Assert.True(asset.MoveTime(1, 0.4f));
        Assert.Equal(0.4f, asset.Times[1], 4);
        Assert.True(asset.MoveTime(1, 10f));
        Assert.True(asset.Times[1] < asset.Times[2]);
        Assert.True(asset.Times[1] > asset.Times[0]);

        Assert.True(asset.SetInterpolation(0, 1, KeyInterpolation.Cubic));
        Assert.Equal(KeyInterpolation.Cubic, asset.Tracks[0].InterpolationAt(1));

        Assert.True(asset.SetKey(0, 1, new Vector3(1f, 2f, 3f), Quaternion.Identity, Vector3.One));
        Assert.Equal(new Vector3(1f, 2f, 3f), asset.Tracks[0].Translations[1]);
        Assert.False(asset.SetKey(0, 1, new Vector3(1f, 2f, 3f), Quaternion.Identity, Vector3.One));

        Assert.True(asset.RemoveTime(1));
        Assert.Equal([0f, 0.5f, 1f], asset.Times);
        foreach (AnimationTrackAsset track in asset.Tracks)
            Assert.Equal(asset.Times.Length, track.KeyCount);
    }

    [Fact]
    public void TrackHelpersAddAndRemoveJoints()
    {
        AnimationClipAsset asset = SampleAsset();

        AnimationTrackAsset added = asset.EnsureTrack(1, "Middle");

        Assert.Equal(3, asset.Tracks.Length);
        Assert.Equal(asset.Times.Length, added.KeyCount);
        Assert.All(added.Rotations, rotation => Assert.Equal(Quaternion.Identity, rotation));
        Assert.Same(added, asset.EnsureTrack(1, "Middle"));
        Assert.True(asset.RemoveTrack(1));
        Assert.False(asset.RemoveTrack(1));
        Assert.Equal(2, asset.Tracks.Length);
        Assert.Null(asset.TrackFor(1));
    }

    [Fact]
    public void CloneIsIndependent()
    {
        AnimationClipAsset asset = SampleAsset();

        AnimationClipAsset clone = asset.Clone();
        clone.Times[0] = 5f;
        clone.Tracks[0].Translations[0] = new Vector3(9f, 9f, 9f);
        clone.RemoveTrack(2);

        Assert.Equal(0f, asset.Times[0]);
        Assert.Equal(Vector3.Zero, asset.Tracks[0].Translations[0]);
        Assert.Equal(2, asset.Tracks.Length);
    }

    [Fact]
    public void RemoveRedundantKeysDropsLinearInteriorKeys()
    {
        AnimationClipAsset asset = new()
        {
            Name = "Line",
            Times = [0f, 0.25f, 0.5f, 0.75f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    Translations = [Vector3.Zero, new Vector3(0f, 0.5f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1.5f, 0f), new Vector3(0f, 2f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One, Vector3.One, Vector3.One, Vector3.One],
                },
            ],
        };

        int removed = asset.RemoveRedundantKeys();

        Assert.Equal(3, removed);
        Assert.Equal([0f, 1f], asset.Times);
        Assert.Equal(2, asset.Tracks[0].KeyCount);
        asset.Validate();
    }

    [Fact]
    public void RemoveRedundantKeysKeepsBentKeysAndTangentTracks()
    {
        AnimationClipAsset asset = new()
        {
            Name = "Bent",
            Times = [0f, 0.5f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    Translations = [Vector3.Zero, new Vector3(0f, 3f, 0f), new Vector3(0f, 2f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One, Vector3.One],
                },
            ],
        };

        Assert.Equal(0, asset.RemoveRedundantKeys());
        Assert.Equal(3, asset.Times.Length);

        asset.Tracks[0].Interpolation = [2, 2, 2];
        asset.Tracks[0].EnsureTangents();
        Assert.Equal(0, asset.RemoveRedundantKeys());
        Assert.Equal(3, asset.Times.Length);
    }

    [Fact]
    public void ExplicitTangentsReshapeCubicSegments()
    {
        Vector3[] values = [Vector3.Zero, new Vector3(0f, 1f, 0f)];
        JointTrack automatic = new(values, [Quaternion.Identity, Quaternion.Identity], [Vector3.One, Vector3.One], [2, 2]);
        JointTrack shaped = new(values, [Quaternion.Identity, Quaternion.Identity], [Vector3.One, Vector3.One], [2, 2],
            [Vector3.Zero, Vector3.Zero], [new Vector3(0f, 4f, 0f), Vector3.Zero]);

        automatic.Sample(0, 0.25f, out Vector3 automaticValue, out _, out _);
        shaped.Sample(0, 0.25f, out Vector3 shapedValue, out _, out _);

        Assert.True(shapedValue.Y > automaticValue.Y, $"{shapedValue} vs {automaticValue}");
        Assert.Equal(4f, shaped.TangentOut![0].Y);
    }

    [Fact]
    public void TangentArraysSurviveSerializationAndKeyEdits()
    {
        AnimationClipAsset asset = new()
        {
            Name = "Tangents",
            Times = [0f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    Translations = [Vector3.Zero, new Vector3(0f, 1f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One],
                },
            ],
        };
        asset.Tracks[0].EnsureTangents();
        asset.Tracks[0].SetTangent(0, outgoing: true, new Vector3(0f, 2f, 0f));
        asset.InsertTime(0.5f);

        Assert.Equal(3, asset.Tracks[0].TangentOut!.Length);
        Assert.Equal(2f, asset.Tracks[0].TangentOut[0].Y);

        string json = JsonSerializer.Serialize(asset, AnimationClipAsset.JsonOptions);
        AnimationClipAsset loaded = JsonSerializer.Deserialize<AnimationClipAsset>(json, AnimationClipAsset.JsonOptions)!;
        Assert.True(loaded.Tracks[0].HasTangents);
        Assert.Equal(2f, loaded.Tracks[0].TangentOut![0].Y);
        loaded.Validate();

        loaded.RemoveTime(1);
        Assert.Equal(2, loaded.Tracks[0].TangentOut!.Length);
        loaded.Validate();
    }

    [Fact]
    public void FloatRoundingKeepsAssetFilesSmall()
    {
        AnimationClipAsset asset = new()
        {
            Name = "Round",
            Times = [0f, 0.033333335f, 0.06666667f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    Translations = [new Vector3(1.0000001f, 2.1234567f, 3f), Vector3.Zero, Vector3.One],
                    Rotations = [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One, Vector3.One],
                },
            ],
        };

        string json = JsonSerializer.Serialize(asset, AnimationClipAsset.JsonOptions);
        AnimationClipAsset loaded = JsonSerializer.Deserialize<AnimationClipAsset>(json, AnimationClipAsset.JsonOptions)!;

        Assert.Contains("0.03333", json);
        Assert.DoesNotContain("0.033333335", json);
        Assert.DoesNotContain("2.1234567", json);
        Assert.Equal(0.03333f, loaded.Times[1], 5);
        Assert.Equal(2.12346f, loaded.Tracks[0].Translations[0].Y, 5);
    }
}
