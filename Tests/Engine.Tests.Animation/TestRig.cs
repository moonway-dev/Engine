using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

internal static class TestRig
{
    public static Skeleton TwoBone()
    {
        return new Skeleton(
            "TwoBone",
            ["Root", "Middle", "Tip"],
            [-1, 0, 1],
            [
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
            ]);
    }

    public static Skeleton WithRotatedParent()
    {
        return new Skeleton(
            "Rotated",
            ["Root", "Child"],
            [-1, 0],
            [
                new JointRestPose(Vector3.Zero, Quaternion.FromYawPitchRoll(0.5f, 0f, 0f), Vector3.One),
                new JointRestPose(new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.One),
            ]);
    }

    public static AnimationClip LinearTranslationClip(Skeleton skeleton, float duration = 1f, int keys = 3)
    {
        float[] times = new float[keys];
        Vector3[] translations = new Vector3[keys];
        Quaternion[] rotations = new Quaternion[keys];
        Vector3[] scales = new Vector3[keys];
        for (int index = 0; index < keys; index++)
        {
            float t = duration * index / (keys - 1);
            times[index] = t;
            translations[index] = new Vector3(0f, index, 0f);
            rotations[index] = Quaternion.Identity;
            scales[index] = Vector3.One;
        }
        JointTrack?[] tracks = new JointTrack?[skeleton.JointCount];
        tracks[0] = new JointTrack(translations, rotations, scales);
        return new AnimationClip("Linear", times, tracks);
    }

    public static AnimationClip TranslationClip(Skeleton skeleton, int joint, float distance, float duration = 1f)
    {
        float[] times = [0f, duration * 0.5f, duration];
        Vector3[] translations = [Vector3.Zero, new Vector3(0f, distance * 0.5f, 0f), new Vector3(0f, distance, 0f)];
        JointTrack?[] tracks = new JointTrack?[skeleton.JointCount];
        tracks[joint] = new JointTrack(
            translations,
            [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
            [Vector3.One, Vector3.One, Vector3.One]);
        return new AnimationClip("Translation", times, tracks);
    }
}
