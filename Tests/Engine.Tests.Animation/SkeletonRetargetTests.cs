using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class SkeletonRetargetTests
{
    private static Skeleton MotifectRig()
    {
        string[] names =
        [
            "Root", "Hips", "Spine1", "Spine2", "Chest", "Neck1", "Neck2", "Head",
            "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand", "LeftHandIndex1", "LeftHandIndex2", "LeftHandIndex3", "LeftHandIndex4", "LeftHandIndexEnd",
            "LeftLeg", "LeftShin", "LeftFoot", "LeftToeBase", "LeftToeEnd",
            "RightShoulder", "RightArm", "RightForeArm", "RightHand",
            "RightLeg", "RightShin", "RightFoot", "RightToeBase",
        ];
        int[] parents = [-1, 0, 1, 2, 3, 4, 5, 6, 4, 8, 9, 10, 11, 12, 13, 14, 15, 1, 17, 18, 19, 20, 4, 22, 23, 24, 1, 26, 27, 28];
        JointRestPose[] rest = new JointRestPose[names.Length];
        for (int index = 0; index < names.Length; index++)
            rest[index] = new JointRestPose(new Vector3(0f, index < 2 ? 0f : 0.2f, 0f), Quaternion.Identity, Vector3.One);
        rest[1] = new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        return new Skeleton("Motifect", names, parents, rest);
    }

    private static Skeleton UnrealRig()
    {
        string[] names =
        [
            "root", "pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "Head",
            "clavicle_l", "upperarm_l", "lowerarm_l", "hand_l", "index_01_l", "index_02_l", "index_03_l",
            "thigh_l", "calf_l", "foot_l", "ball_l",
            "clavicle_r", "upperarm_r", "lowerarm_r", "hand_r",
            "thigh_r", "calf_r", "foot_r", "ball_r",
        ];
        int[] parents = [-1, 0, 1, 2, 3, 4, 5, 3, 7, 8, 9, 10, 11, 12, 1, 14, 15, 16, 3, 18, 19, 20, 1, 22, 23, 24];
        JointRestPose[] rest = new JointRestPose[names.Length];
        for (int index = 0; index < names.Length; index++)
            rest[index] = new JointRestPose(new Vector3(0f, 0.25f, 0f), Quaternion.Identity, Vector3.One);
        rest[1] = new JointRestPose(new Vector3(0f, 1.5f, 0f), Quaternion.Identity, Vector3.One);
        rest[0] = new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One);
        return new Skeleton("Unreal", names, parents, rest);
    }

    [Fact]
    public void BuildMapMatchesHumanoidChainsAcrossNamingStyles()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();

        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);

        Assert.Equal("pelvis", map.Map("Hips"), StringComparer.Ordinal);
        Assert.Equal("spine_01", map.Map("Spine1"));
        Assert.Equal("spine_02", map.Map("Spine2"));
        Assert.Equal("spine_03", map.Map("Chest"));
        Assert.Equal("neck_01", map.Map("Neck1"));
        Assert.Equal("Head", map.Map("Head"));
        Assert.Equal("clavicle_l", map.Map("LeftShoulder"));
        Assert.Equal("upperarm_l", map.Map("LeftArm"));
        Assert.Equal("lowerarm_l", map.Map("LeftForeArm"));
        Assert.Equal("hand_l", map.Map("LeftHand"));
        Assert.Equal("index_01_l", map.Map("LeftHandIndex1"));
        Assert.Equal("index_02_l", map.Map("LeftHandIndex2"));
        Assert.Equal("index_03_l", map.Map("LeftHandIndex3"));
        Assert.Equal("thigh_l", map.Map("LeftLeg"));
        Assert.Equal("calf_l", map.Map("LeftShin"));
        Assert.Equal("foot_l", map.Map("LeftFoot"));
        Assert.Equal("ball_l", map.Map("LeftToeBase"));
        Assert.Equal("thigh_r", map.Map("RightLeg"));
        Assert.Equal("root", map.Map("Root"));
    }

    [Fact]
    public void BuildMapLeavesExtraSourceJointsUnmapped()
    {
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(MotifectRig(), UnrealRig());

        Assert.True(map.Unmapped.ContainsKey("Neck2"));
        Assert.True(map.Unmapped.ContainsKey("LeftHandIndex4"));
        Assert.True(map.Unmapped.ContainsKey("LeftToeEnd"));
        Assert.DoesNotContain("Head", map.Unmapped.Keys);
    }

    [Fact]
    public void PositionScaleUsesTheHipHeights()
    {
        float scale = SkeletonRetarget.PositionScale(MotifectRig(), UnrealRig());

        Assert.Equal(1.5f, scale, 3);
    }

    [Fact]
    public void ApplyPreservesTheTargetBindAndTransfersTheSourceMotionDelta()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = 1f;

        Quaternion sourceRest = Quaternion.FromYawPitchRoll(0f, 0f, 0.4f);
        Quaternion targetRest = Quaternion.FromYawPitchRoll(0f, 0f, -0.9f);
        source = WithRest(source, "LeftArm", sourceRest);
        target = WithRest(target, "upperarm_l", targetRest);
        Quaternion delta = Quaternion.FromYawPitchRoll(0.3f, 0f, 0f);

        int armIndex = source.IndexOf("LeftArm");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[armIndex] = new JointTrack(
            [new Vector3(0f, 0.2f, 0f), new Vector3(0f, 0.3f, 0f)],
            [sourceRest, delta * sourceRest],
            [Vector3.One, Vector3.One]);
        AnimationClip clip = new("Wave", [0f, 1f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        JointTrack arm = retargeted.Tracks[target.IndexOf("upperarm_l")]!;
        Assert.InRange(MathF.Abs(Quaternion.Dot(arm.Rotations[0], targetRest)), 0.99999f, 1.00001f);
        Assert.InRange(MathF.Abs(Quaternion.Dot(arm.Rotations[1], delta * targetRest)), 0.99999f, 1.00001f);
        Assert.Equal(0.25f, arm.Translations[0].Y, 3);
        Assert.Null(retargeted.Tracks[0]);
        Assert.Equal("Wave", retargeted.Name);
    }

    [Fact]
    public void ApplyStripsHorizontontalRootMotionAndKeepsTheVerticalOffset()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = 1f;

        int hips = source.IndexOf("Hips");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[hips] = new JointTrack(
            [new Vector3(0f, 1f, 0f), new Vector3(6f, 1.3f, -4f)],
            [Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One]);
        AnimationClip clip = new("Walk", [0f, 1f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        JointTrack pelvis = retargeted.Tracks[target.IndexOf("pelvis")]!;
        Assert.Equal(0f, pelvis.Translations[0].X, 3);
        Assert.Equal(1.5f, pelvis.Translations[0].Y, 3);
        Assert.Equal(0f, pelvis.Translations[0].Z, 3);
        Assert.Equal(0f, pelvis.Translations[1].X, 3);
        Assert.Equal(1.8f, pelvis.Translations[1].Y, 3);
        Assert.Equal(0f, pelvis.Translations[1].Z, 3);
    }

    [Fact]
    public void ApplyClampsTheBakedFallOfALandingClip()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = 1f;

        int hips = source.IndexOf("Hips");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[hips] = new JointTrack(
            [new Vector3(0f, 3f, 0f), new Vector3(0f, 0.9f, 0f)],
            [Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One]);
        AnimationClip clip = new("Land", [0f, 1f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        JointTrack pelvis = retargeted.Tracks[target.IndexOf("pelvis")]!;
        Assert.Equal(1.9f, pelvis.Translations[0].Y, 3);
        Assert.Equal(1.4f, pelvis.Translations[1].Y, 3);
    }

    [Fact]
    public void ApplyAnchorsTheClipOnTheFirstKeyWhenTheRootRestIsMissing()
    {
        Skeleton source = CentimetreRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = 0.01f;

        int hips = source.IndexOf("Hips");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[hips] = new JointTrack(
            [new Vector3(0f, 100f, 0f), new Vector3(0f, 105f, 0f)],
            [Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One]);
        AnimationClip clip = new("Walk", [0f, 1f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        JointTrack pelvis = retargeted.Tracks[target.IndexOf("pelvis")]!;
        Assert.Equal(1.5f, pelvis.Translations[0].Y, 3);
        Assert.Equal(1.55f, pelvis.Translations[1].Y, 3);
    }

    [Fact]
    public void PositionScaleFallsBackToThePoseExtentWhenTheHipsRestIsMissing()
    {
        Skeleton source = CentimetreRig();
        Skeleton target = UnrealRig();

        float scale = SkeletonRetarget.PositionScale(source, target);

        Skeleton metres = MotifectRig();
        float metreScale = SkeletonRetarget.PositionScale(metres, target);
        Assert.True(scale > 0f, "the centimetre rig produced no scale");
        Assert.True(MathF.Abs(scale * 100f - metreScale) < 0.1f, $"centimetre scale {scale} does not match the metre scale {metreScale}");
    }

    [Fact]
    public void ApplyScalesTranslationAndSkipsUnmappedJoints()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = 2f;

        int neckIndex = source.IndexOf("Neck2");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[neckIndex] = new JointTrack(
            [new Vector3(0f, 1f, 0f)],
            [Quaternion.Identity],
            [Vector3.One]);
        AnimationClip clip = new("Nod", [0f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        Assert.DoesNotContain(retargeted.Tracks, track => track is not null);
    }

    [Fact]
    public void ApplyTranslatesTheWholeClipIntoTheTargetRig()
    {
        Skeleton source = MotifectRig();
        Skeleton target = UnrealRig();
        AnimationRetargetMap map = SkeletonRetarget.BuildMap(source, target);
        map.Scale = SkeletonRetarget.PositionScale(source, target);

        int hips = source.IndexOf("Hips");
        JointTrack?[] tracks = new JointTrack?[source.JointCount];
        tracks[hips] = new JointTrack(
            [new Vector3(0f, 1f, 0f), new Vector3(0f, 1.4f, 0f)],
            [Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One]);
        AnimationClip clip = new("Walk", [0f, 1f], tracks);

        AnimationClip retargeted = SkeletonRetarget.Apply(clip, source, target, map);

        JointTrack pelvis = retargeted.Tracks[target.IndexOf("pelvis")]!;
        Assert.Equal(1.5f, pelvis.Translations[0].Y, 3);
        Assert.Equal(1.9f, pelvis.Translations[1].Y, 3);
    }

    private static Skeleton CentimetreRig()
    {
        Skeleton rig = MotifectRig();
        JointRestPose[] rest = new JointRestPose[rig.JointCount];
        for (int index = 0; index < rest.Length; index++)
        {
            Vector3 translation = rig.RestPose[index].Translation * 100f;
            rest[index] = new JointRestPose(index == rig.IndexOf("Hips") ? Vector3.Zero : translation, rig.RestPose[index].Rotation, Vector3.One);
        }
        return new Skeleton("Centimetre", [.. rig.JointNames], [.. rig.ParentIndices], rest);
    }

    private static Skeleton WithRest(Skeleton skeleton, string joint, Quaternion rotation)
    {
        JointRestPose[] rest = new JointRestPose[skeleton.JointCount];
        for (int index = 0; index < rest.Length; index++)
            rest[index] = skeleton.RestPose[index];
        int target = skeleton.IndexOf(joint);
        rest[target] = new JointRestPose(rest[target].Translation, rotation, rest[target].Scale);
        return new Skeleton(skeleton.Name, [.. skeleton.JointNames], [.. skeleton.ParentIndices], rest);
    }
}
