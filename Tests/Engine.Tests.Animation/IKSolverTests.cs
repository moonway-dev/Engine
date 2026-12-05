using Engine.Animation;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Animation;

public sealed class IKSolverTests
{
    private static Skeleton Chain(int joints = 3)
    {
        string[] names = new string[joints];
        int[] parents = new int[joints];
        JointRestPose[] rest = new JointRestPose[joints];
        for (int index = 0; index < joints; index++)
        {
            names[index] = "J" + index;
            parents[index] = index == 0 ? -1 : index - 1;
            rest[index] = index == 0
                ? JointRestPose.Identity
                : new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        }
        return new Skeleton("Chain", names, parents, rest);
    }

    private static AnimationPose RestPose(Skeleton skeleton)
    {
        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.UpdateModelAndSkinning();
        return pose;
    }

    [Fact]
    public void TwoBoneReachesATargetInTheSamePlane()
    {
        Vector3 start = Vector3.Zero;
        Vector3 mid = new(0f, 1f, 0f);
        Vector3 end = new(0f, 2f, 0f);
        Vector3 target = new(1f, 1f, 0f);

        bool solved = IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(-1f, 0f, 0f),
            twist: 0f, soften: 0f, weight: 1f, out Quaternion startCorrection, out Quaternion midCorrection, out IKSolveResult result);

        Assert.True(solved);
        Assert.True(result.Reached, $"error {result.Error}");
        Vector3 correctedMid = start + IKSolvers.Axis(startCorrection, mid - start);
        Vector3 correctedEnd = correctedMid + IKSolvers.Axis(midCorrection, IKSolvers.Axis(startCorrection, end - mid));
        Assert.True(Vector3.Distance(correctedEnd, target) < 0.01f, $"{correctedEnd} vs {target}");
        Assert.Equal(1f, Vector3.Distance(correctedMid, start), 3);
    }

    [Fact]
    public void TwoBonePolAimKeepsTheElbowOnThePoleSide()
    {
        Vector3 start = Vector3.Zero;
        Vector3 mid = new(0f, 1f, 0f);
        Vector3 end = new(0f, 2f, 0f);
        Vector3 target = new(0f, 1.4f, 0f);

        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(-2f, 0f, 0f),
            0f, 0f, 1f, out Quaternion startCorrection, out _, out _);

        Vector3 correctedMid = start + IKSolvers.Axis(startCorrection, mid - start);
        Assert.True(correctedMid.X < -0.1f, $"elbow pushed to {correctedMid}");
    }

    [Fact]
    public void TwoBoneFlipsTheElbowWithTheOppositePole()
    {
        Vector3 start = Vector3.Zero;
        Vector3 mid = new(0f, 1f, 0f);
        Vector3 end = new(0f, 2f, 0f);
        Vector3 target = new(0f, 1.4f, 0f);

        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(2f, 0f, 0f),
            0f, 0f, 1f, out Quaternion positive, out _, out _);
        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(-2f, 0f, 0f),
            0f, 0f, 1f, out Quaternion negative, out _, out _);

        Assert.True(IKSolvers.Axis(positive, mid - start).X > 0.1f);
        Assert.True(IKSolvers.Axis(negative, mid - start).X < -0.1f);
    }

    [Fact]
    public void TwoBoneSoftensAnUnreachableTarget()
    {
        Vector3 start = Vector3.Zero;
        Vector3 mid = new(0f, 1f, 0f);
        Vector3 end = new(0f, 2f, 0f);
        Vector3 target = new(0f, 10f, 0f);

        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(1f, 0f, 0f), 0f, 0f, 1f,
            out Quaternion startCorrection, out Quaternion midCorrection, out IKSolveResult full);
        Vector3 fullEnd = start + IKSolvers.Axis(startCorrection, mid - start)
            + IKSolvers.Axis(midCorrection, IKSolvers.Axis(startCorrection, end - mid));

        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(1f, 0f, 0f), 0f, 0.5f, 1f,
            out Quaternion softStart, out Quaternion softMid, out _);
        Vector3 softEnd = start + IKSolvers.Axis(softStart, mid - start)
            + IKSolvers.Axis(softMid, IKSolvers.Axis(softStart, end - mid));

        Assert.False(full.Reached);
        Assert.Equal(2f, Vector3.Distance(start, fullEnd), 2);
        Assert.InRange(Vector3.Distance(start, softEnd), 0.9f, 1.1f);
    }

    [Fact]
    public void TwoBoneWithZeroWeightIsANoOp()
    {
        IKSolvers.SolveTwoBone(Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f), new Vector3(1f, 1f, 0f),
            new Vector3(-1f, 0f, 0f), 0f, 0f, 0f, out Quaternion startCorrection, out Quaternion midCorrection, out _);

        Assert.Equal(Quaternion.Identity, startCorrection);
        Assert.Equal(Quaternion.Identity, midCorrection);
    }

    [Fact]
    public void TwoBoneTwistKeepsTheEndPoint()
    {
        Vector3 start = Vector3.Zero;
        Vector3 mid = new(0f, 1f, 0f);
        Vector3 end = new(0f, 2f, 0f);
        Vector3 target = new(0f, 1.5f, 0f);

        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(1f, 0f, 0f), 0f, 0f, 1f,
            out Quaternion startCorrection, out Quaternion midCorrection, out _);
        IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(1f, 0f, 0f), 1.2f, 0f, 1f,
            out Quaternion twistStart, out Quaternion twistMid, out _);

        Vector3 plainMid = start + IKSolvers.Axis(startCorrection, mid - start);
        Vector3 plainEnd = plainMid + IKSolvers.Axis(midCorrection, IKSolvers.Axis(startCorrection, end - mid));
        Vector3 twistedMid = start + IKSolvers.Axis(twistStart, mid - start);
        Vector3 twistedEnd = twistedMid + IKSolvers.Axis(twistMid, IKSolvers.Axis(twistStart, end - mid));

        Assert.True(Vector3.Distance(plainEnd, target) < 0.01f, $"{plainEnd} vs {target}");
        Assert.True(Vector3.Distance(twistedEnd, target) < 0.01f, $"{twistedEnd} vs {target}");
        Assert.True(Vector3.Distance(plainMid, twistedMid) > 0.1f, $"twist did not rotate the elbow: {plainMid} vs {twistedMid}");
        Assert.Equal(1f, IKSolvers.Axis(twistStart * Quaternion.Identity, Vector3.UnitY).Length, 3);
    }

    [Fact]
    public void AimPointsTheForwardAxisAtTheTarget()
    {
        Quaternion rotation = Quaternion.Identity;

        bool solved = IKSolvers.SolveAim(Vector3.Zero, rotation, Vector3.Forward, Vector3.Up,
            new Vector3(1f, 0f, 0f), Vector3.Zero, 0f, 1f, out Quaternion correction, out IKSolveResult result);

        Assert.True(solved);
        Assert.True(result.Reached);
        Vector3 forward = IKSolvers.Axis(correction * rotation, Vector3.Forward);
        Assert.InRange(Vector3.Dot(forward, new Vector3(1f, 0f, 0f)), 0.999f, 1.001f);
    }

    [Fact]
    public void AimHonoursThePoleAndWeight()
    {
        IKSolvers.SolveAim(Vector3.Zero, Quaternion.Identity, Vector3.Forward, Vector3.Up,
            new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f), 0f, 1f, out Quaternion poleCorrection, out _);
        Vector3 up = IKSolvers.Axis(poleCorrection, Vector3.Up);
        Assert.True(Vector3.Dot(up, new Vector3(0f, 0f, 1f)) > 0.9f, up.ToString());

        IKSolvers.SolveAim(Vector3.Zero, Quaternion.Identity, Vector3.Forward, Vector3.Up,
            new Vector3(1f, 0f, 0f), Vector3.Zero, 0f, 0.5f, out Quaternion half, out _);
        float halfAngle = MathF.Acos(Math.Clamp(half.W, -1f, 1f)) * 2f;
        Assert.InRange(halfAngle, 0.7f, 0.9f);
    }

    [Fact]
    public void FabrikConvergesOnAReachableTarget()
    {
        Span<Vector3> positions = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f), new Vector3(0f, 3f, 0f)];
        float[] lengths = [1f, 1f, 1f];
        Vector3 target = new(1.5f, 1.5f, 0.5f);

        bool reached = IKSolvers.SolveFabrik(positions, lengths, target, false, Vector3.Zero, 16, 0.01f);

        Assert.True(reached, positions[^1].ToString());
        Assert.True(Vector3.Distance(positions[^1], target) <= 0.01f);
        for (int index = 1; index < positions.Length; index++)
            Assert.Equal(1f, Vector3.Distance(positions[index - 1], positions[index]), 3);
        Assert.Equal(Vector3.Zero, positions[0]);
    }

    [Fact]
    public void FabrikStretchesTowardsAnUnreachableTarget()
    {
        Span<Vector3> positions = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f)];
        float[] lengths = [1f, 1f];

        bool reached = IKSolvers.SolveFabrik(positions, lengths, new Vector3(0f, 10f, 0f), false, Vector3.Zero, 8, 0.01f);

        Assert.False(reached);
        Assert.Equal(2f, Vector3.Distance(positions[0], positions[^1]), 3);
        Assert.Equal(0f, positions[1].X, 4);
        Assert.Equal(1f, positions[1].Y, 4);
    }

    [Fact]
    public void FabrikMagnetConstrainsTheMiddleJoint()
    {
        Span<Vector3> positions = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f)];
        float[] lengths = [1f, 1f];

        IKSolvers.SolveFabrik(positions, lengths, new Vector3(1f, 1f, 0f), true, new Vector3(0f, 0.5f, 3f), 16, 0.001f);

        Vector3 root = positions[0];
        Vector3 magnet = new(0f, 0.5f, 3f);
        Vector3 axis = magnet - root;
        float t = Math.Clamp(Vector3.Dot(positions[1] - root, axis) / axis.LengthSquared, 0f, 1f);
        Vector3 expected = root + axis * t;
        Assert.True(Vector3.Distance(positions[1], expected) < 1e-3f, $"{positions[1]} vs {expected}");
    }

    [Fact]
    public void CcdConvergesAndKeepsSegmentLengths()
    {
        Span<Vector3> positions = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 2f, 0f)];
        Vector3 target = new(0.8f, 1.2f, 0f);

        bool reached = IKSolvers.SolveCcd(positions, target, 32, 0.01f);

        Assert.True(reached, positions[^1].ToString());
        Assert.Equal(Vector3.Zero, positions[0]);
        Assert.Equal(1f, Vector3.Distance(positions[0], positions[1]), 3);
        Assert.Equal(1f, Vector3.Distance(positions[1], positions[2]), 3);
    }

    [Fact]
    public void WriteChainAppliesCorrectionsToThePose()
    {
        Skeleton skeleton = Chain(3);
        AnimationPose pose = RestPose(skeleton);
        int[] joints = [0, 1, 2];
        Vector3[] positions =
        [
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(1f, 1f, 0f),
        ];

        IKSolvers.WriteChain(pose, joints, positions);
        pose.UpdateModelAndSkinning();

        Vector3 root = pose.GetModelMatrix(0).DecomposeTranslation();
        Vector3 middle = pose.GetModelMatrix(1).DecomposeTranslation();
        Vector3 tip = pose.GetModelMatrix(2).DecomposeTranslation();
        Assert.Equal(1f, Vector3.Distance(root, middle), 3);
        Assert.Equal(1f, Vector3.Distance(middle, tip), 3);
        Assert.InRange(Vector3.Dot((middle - root).Normalized, Vector3.UnitX), 0.99f, 1.01f);
        Assert.InRange(Vector3.Dot((tip - middle).Normalized, Vector3.UnitY), 0.99f, 1.01f);
    }

    [Fact]
    public void SetModelRotationWritesThroughTheParentChain()
    {
        Skeleton skeleton = Chain(3);
        AnimationPose pose = RestPose(skeleton);

        IKSolvers.SetModelRotation(pose, 2, Quaternion.FromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));
        pose.UpdateModelAndSkinning();

        Quaternion model = pose.GetModelMatrix(2).DecomposeRotation();
        Vector3 up = IKSolvers.Axis(model, Vector3.UnitY);
        Assert.InRange(Vector3.Dot(up, Vector3.UnitX), -1.01f, -0.99f);
    }
}
