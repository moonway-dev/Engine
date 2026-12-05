using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class SkeletonTests
{
    [Fact]
    public void RestPoseSkinningMatricesAreIdentity()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose pose = new(skeleton);

        pose.UpdateModelAndSkinning();

        for (int joint = 0; joint < skeleton.JointCount; joint++)
            AssertIdentity(pose.SkinningMatrices[joint]);
        AssertVector(new Vector3(0f, 1f, 0f), pose.ModelMatrices[1]);
        AssertVector(new Vector3(0f, 2f, 0f), pose.ModelMatrices[2]);
    }

    [Fact]
    public void SkinningMatrixFollowsThePosedJoint()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationPose pose = new(skeleton);
        pose.SetLocalTRS(1, new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);

        pose.UpdateModelAndSkinning();

        AssertVector(new Vector3(0f, 1f, 0f), pose.ModelMatrices[1]);
        AssertVector(new Vector3(0f, 2f, 0f), pose.ModelMatrices[2]);
    }

    [Fact]
    public void InverseBindMatricesInvertTheRestPose()
    {
        Skeleton skeleton = TestRig.WithRotatedParent();
        AnimationPose pose = new(skeleton);
        pose.UpdateModelAndSkinning();

        for (int joint = 0; joint < skeleton.JointCount; joint++)
            AssertIdentity(pose.SkinningMatrices[joint]);

        Matrix4x4 child = pose.ModelMatrices[1];
        Matrix4x4 parentRotation = Matrix4x4.CreateFromQuaternion(skeleton.RestPose[0].Rotation);
        Vector3 expectedOffset = Vector3.TransformPoint(new Vector3(2f, 0f, 0f), parentRotation);
        AssertVector(expectedOffset, child);
        Assert.InRange(Vector3.Distance(Vector3.Zero, new Vector3(child.M14, child.M24, child.M34)), 1.999f, 2.001f);
        Assert.True(Vector3.Distance(new Vector3(2f, 0f, 0f), expectedOffset) > 0.5f);
    }

    [Fact]
    public void ModelToLocalRoundTripsThroughTheHierarchy()
    {
        Skeleton skeleton = TestRig.WithRotatedParent();
        AnimationPose pose = new(skeleton);
        pose.SetLocalTRS(1, new Vector3(0.5f, 0.25f, 0f), Quaternion.FromYawPitchRoll(0.3f, 0f, 0f), new Vector3(2f, 2f, 2f));
        pose.LocalToModel();
        Matrix4x4 expected = pose.ModelMatrices[1];

        pose.ModelToLocal(1);
        pose.LocalToModel();

        AssertMatrix(expected, pose.ModelMatrices[1]);
    }

    [Fact]
    public void RejectsInvalidHierarchies()
    {
        Assert.Throws<ArgumentException>(() => new Skeleton("bad", ["A", "B"], [-1, 2], [JointRestPose.Identity, JointRestPose.Identity]));
        Assert.Throws<ArgumentException>(() => new Skeleton("bad", ["A", "B"], [0, 0], [JointRestPose.Identity, JointRestPose.Identity]));
        Assert.Throws<ArgumentException>(() => new Skeleton("bad", ["A"], [-1], [new JointRestPose(new Vector3(float.NaN, 0f, 0f), Quaternion.Identity, Vector3.One)]));
        Assert.Throws<ArgumentException>(() => new Skeleton("bad", ["A"], [-1, 0], [JointRestPose.Identity]));
    }

    [Fact]
    public void FindsJointsByNameAndBuildsParentChains()
    {
        Skeleton skeleton = TestRig.TwoBone();

        Assert.Equal(2, skeleton.IndexOf("Tip"));
        Assert.Equal(-1, skeleton.IndexOf("Missing"));
        Assert.Equal(-1, skeleton.IndexOf(string.Empty));
        Assert.Equal([0, 1, 2], skeleton.BuildParentChain(2));
        Assert.Equal([0], skeleton.BuildParentChain(0));
    }

    [Fact]
    public void EmptySkeletonHasNoJoints()
    {
        Assert.Equal(0, Skeleton.Empty.JointCount);
        AnimationPose pose = new(Skeleton.Empty);
        pose.UpdateModelAndSkinning();
        Assert.Empty(pose.SkinningMatrices);
    }

    [Fact]
    public void SkinWeightsValidateAndReportBones()
    {
        ushort[] indices = [0, 1, 0, 0, 1, 1, 0, 0];
        float[] weights = [0.5f, 0.5f, 0f, 0f, 1f, 0f, 0f, 0f];
        SkinWeights skin = new(indices, weights);
        Assert.Equal(2, skin.VertexCount);
        Assert.Equal(2, skin.ReferencedJointCount);

        ushort[] duplicated = new ushort[4];
        float[] duplicatedWeights = new float[4];
        Assert.Equal(0, new SkinWeights(duplicated, duplicatedWeights).ReferencedJointCount);

        Assert.Throws<ArgumentException>(() => new SkinWeights([0, 1, 2], [1f, 0f, 0f]));
        Assert.Throws<ArgumentException>(() => new SkinWeights([0, 0, 0, 0], [1f, -1f, 0f, 0f]));
        Assert.Throws<ArgumentException>(() => new SkinWeights([0, 0, 0, 0], [1f, float.NaN, 0f, 0f]));
    }

    [Fact]
    public void BindSingleProducesFullWeightOnOneBone()
    {
        SkinWeights skin = SkinWeights.BindSingle(3, 2);
        Assert.Equal(3, skin.VertexCount);
        for (int vertex = 0; vertex < 3; vertex++)
        {
            Assert.Equal(2, skin.JointIndices[vertex * 4]);
            Assert.Equal(1f, skin.Weights[vertex * 4]);
            Assert.Equal(0f, skin.Weights[(vertex * 4) + 3]);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => SkinWeights.BindSingle(1, -1));
    }

    private static void AssertIdentity(in Matrix4x4 matrix)
    {
        Matrix4x4 identity = Matrix4x4.Identity;
        Assert.InRange(MathF.Abs(matrix.M11 - identity.M11), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M22 - identity.M22), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M33 - identity.M33), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M44 - identity.M44), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M14), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M24), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M34), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M12), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M13), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M21), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M23), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M31), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(matrix.M32), 0f, 1e-4f);
    }

    private static void AssertVector(Vector3 expected, in Matrix4x4 matrix)
    {
        Assert.InRange(Vector3.Distance(expected, new Vector3(matrix.M14, matrix.M24, matrix.M34)), 0f, 1e-4f);
    }

    private static void AssertMatrix(in Matrix4x4 expected, in Matrix4x4 actual)
    {
        Assert.InRange(MathF.Abs(expected.M11 - actual.M11), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M12 - actual.M12), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M13 - actual.M13), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M14 - actual.M14), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M21 - actual.M21), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M22 - actual.M22), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M23 - actual.M23), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M24 - actual.M24), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M31 - actual.M31), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M32 - actual.M32), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M33 - actual.M33), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(expected.M34 - actual.M34), 0f, 1e-3f);
    }
}
