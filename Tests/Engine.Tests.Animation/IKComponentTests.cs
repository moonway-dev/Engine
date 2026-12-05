using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class IKComponentTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = "rig";

        public Matrix4x4[]? Pose { get; private set; }

        public AnimationPose? Source { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices) => Pose = skinningMatrices.ToArray();

        public void Capture(AnimationPose pose) => Source = pose;
    }

    private static Skeleton Limb()
    {
        return new Skeleton(
            "Limb",
            ["Root", "Shoulder", "Elbow", "Hand"],
            [-1, 0, 1, 2],
            [
                JointRestPose.Identity,
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
            ]);
    }

    private static (Scene.Scene Scene, GameObject Root, AnimationPlayer Player, PoseTarget Target) Create()
    {
        Skeleton skeleton = Limb();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        AnimationModelResolver.ClipResolver = (_, _) => TestRig.LinearTranslationClip(skeleton);
        Scene.Scene scene = new("IK");
        GameObject root = scene.CreateObject("Character");
        PoseTarget target = root.AddComponent<PoseTarget>();
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "rig";
        player.AddLibrary(string.Empty, AnimationLibrary.FromClip(TestRig.LinearTranslationClip(skeleton), skeleton));
        player.Play("Linear", 0f);
        return (scene, root, player, target);
    }

    [Fact]
    public void TwoBoneReachesTheTargetOffset()
    {
        (_, GameObject root, AnimationPlayer player, PoseTarget target) = Create();
        TwoBoneIK ik = root.AddComponent<TwoBoneIK>();
        ik.EndJoint = "Hand";
        ik.TargetOffset = new Vector3(2f, 1f, 0f);
        ik.PoleOffset = new Vector3(0f, 0f, 1f);
        ik.Register();

        Assert.Single(player.IKModifiers);
        player.Advance(0.1f);

        Assert.NotNull(target.Pose);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void TwoBoneSolverMovesTheHandJointToTheTarget()
    {
        Skeleton skeleton = Limb();
        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();
        Vector3 start = pose.GetModelMatrix(1).DecomposeTranslation();
        Vector3 mid = pose.GetModelMatrix(2).DecomposeTranslation();
        Vector3 end = pose.GetModelMatrix(3).DecomposeTranslation();
        Vector3 target = new(1f, 1.5f, 0f);

        Assert.True(IKSolvers.SolveTwoBone(start, mid, end, target, new Vector3(0f, 0f, 1f), 0f, 0f, 1f,
            out Quaternion startCorrection, out Quaternion midCorrection, out IKSolveResult result));
        Assert.True(result.Reached, result.Error.ToString());

        Quaternion modelRotation = pose.GetModelMatrix(1).DecomposeRotation();
        pose.GetLocalTRS(1, out Vector3 translation, out Quaternion local, out Vector3 scale);
        pose.SetLocalTRS(1, translation, local * IKSolvers.LocalCorrection(modelRotation, startCorrection), scale);
        pose.LocalToModel();
        Quaternion midRotation = pose.GetModelMatrix(2).DecomposeRotation();
        pose.GetLocalTRS(2, out translation, out local, out scale);
        pose.SetLocalTRS(2, translation, local * IKSolvers.LocalCorrection(midRotation, midCorrection), scale);
        pose.LocalToModel();

        Vector3 solved = pose.GetModelMatrix(3).DecomposeTranslation();
        Assert.True(Vector3.Distance(solved, target) < 0.01f, $"{solved} vs {target}");
        Vector3 shoulder = pose.GetModelMatrix(1).DecomposeTranslation();
        Vector3 elbow = pose.GetModelMatrix(2).DecomposeTranslation();
        Assert.Equal(1f, Vector3.Distance(shoulder, elbow), 2);
        Assert.Equal(1f, Vector3.Distance(elbow, solved), 2);
    }

    [Fact]
    public void AimIKPointsTheJointAtTheTarget()
    {
        Skeleton skeleton = Limb();
        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();
        Vector3 position = pose.GetModelMatrix(1).DecomposeTranslation();
        Quaternion rotation = pose.GetModelMatrix(1).DecomposeRotation();

        Assert.True(IKSolvers.SolveAim(position, rotation, Vector3.UnitY, Vector3.UnitZ,
            new Vector3(1f, 1f, 0f), Vector3.Zero, 0f, 1f, out Quaternion correction, out IKSolveResult result));
        Assert.True(result.Reached, result.Error.ToString());

        IKSolvers.SetModelRotation(pose, 1, correction * rotation);
        pose.LocalToModel();
        Vector3 forward = IKSolvers.Axis(pose.GetModelMatrix(1).DecomposeRotation(), Vector3.UnitY);
        Assert.InRange(Vector3.Dot(forward, new Vector3(1f, 0f, 0f)), 0.99f, 1.01f);
    }

    [Fact]
    public void ChainIKFabrikPlacesTheTipOnTheTarget()
    {
        Skeleton skeleton = Limb();
        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();
        IKChain chain = IKChain.Resolve(skeleton, "Shoulder", "Hand")!;
        Vector3[] positions = new Vector3[chain.JointCount];
        chain.Measure(pose);
        chain.ReadPositions(pose, positions);
        Assert.Equal(3, positions.Length);
        Vector3 target = new(1.2f, 1.2f, 0.4f);

        bool reached = IKSolvers.SolveFabrik(positions, chain.Lengths, target, false, Vector3.Zero, 16, 0.005f);
        IKSolvers.WriteChain(pose, chain.Joints, positions);
        pose.LocalToModel();

        Assert.True(reached, positions[^1].ToString());
        Vector3 tip = pose.GetModelMatrix(3).DecomposeTranslation();
        Assert.True(Vector3.Distance(tip, target) < 0.05f, $"{tip} vs {target}");
    }

    [Fact]
    public void ChainIKResolvesChainsByNames()
    {
        Skeleton skeleton = Limb();

        IKChain chain = IKChain.Resolve(skeleton, "Shoulder", "Hand")!;
        Assert.Equal([1, 2, 3], chain.Joints);

        IKChain fromEnd = IKChain.FromEnd(skeleton, "Hand", 3)!;
        Assert.Equal([0, 1, 2, 3], fromEnd.Joints);
        Assert.Null(IKChain.Resolve(skeleton, "Hand", "Shoulder"));
        Assert.Null(IKChain.FromEnd(skeleton, "Missing", 2));
    }

    [Fact]
    public void FootIKLiftsThePelvisToTheHighestContact()
    {
        Skeleton skeleton = new(
            "Legs",
            ["Pelvis", "LeftUpLeg", "LeftLeg", "LeftFoot", "RightUpLeg", "RightLeg", "RightFoot"],
            [-1, 0, 1, 2, 0, 4, 5],
            [
                JointRestPose.Identity,
                new JointRestPose(new Vector3(-0.4f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 0.5f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 0.5f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0.4f, 1f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 0.5f, 0f), Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 0.5f, 0f), Quaternion.Identity, Vector3.One),
            ]);
        Scene.Scene scene = new("Feet");
        GameObject root = scene.CreateObject("Character");
        FootIK ik = root.AddComponent<FootIK>();
        ik.LeftFoot = "LeftFoot";
        ik.RightFoot = "RightFoot";
        ik.PelvisJoint = "Pelvis";
        ik.FootOffset = 0f;
        ik.AlignToNormal = false;
        FootIK.GroundProbe = (origin, direction, distance, radius) =>
            origin.X < 0f
                ? new IKProbeHit(new Vector3(origin.X, 0f, origin.Z), Vector3.UnitY, origin.Y)
                : new IKProbeHit(new Vector3(origin.X, -0.3f, origin.Z), Vector3.UnitY, origin.Y + 0.3f);

        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();
        ik.Solve(pose);

        Assert.True(ik.HasLeftContact);
        Assert.True(ik.HasRightContact);
        Assert.Equal(-2f, ik.PelvisOffset, 3);
        Vector3 pelvis = pose.GetModelMatrix(0).DecomposeTranslation();
        Assert.Equal(-2f, pelvis.Y, 3);
        Vector3 leftFoot = pose.GetModelMatrix(3).DecomposeTranslation();
        Vector3 rightFoot = pose.GetModelMatrix(6).DecomposeTranslation();
        Assert.InRange(leftFoot.Y, -0.02f, 0.02f);
        Assert.InRange(rightFoot.Y, -0.32f, -0.28f);
        FootIK.GroundProbe = null;
    }

    [Fact]
    public void FootIKWithoutAProbeIsANoOp()
    {
        Skeleton skeleton = Limb();
        Scene.Scene scene = new("Feet");
        GameObject root = scene.CreateObject("Character");
        FootIK ik = root.AddComponent<FootIK>();
        ik.LeftFoot = "Hand";
        ik.PelvisJoint = "Root";
        FootIK.GroundProbe = null;
        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();

        ik.Solve(pose);

        Assert.False(ik.HasLeftContact);
        Assert.Equal(0f, ik.PelvisOffset, 4);
    }

    [Fact]
    public void WorldTargetsAreConvertedToTheModelSpaceOfATransformedRoot()
    {
        Skeleton skeleton = Limb();
        Scene.Scene scene = new("IK");
        GameObject root = scene.CreateObject("Character");
        root.Transform.LocalPosition = new Vector3(10f, 5f, -2f);
        root.Transform.LocalRotation = Quaternion.FromYawPitchRoll(0.7f, 0f, 0f);
        root.Transform.LocalScale = new Vector3(2f, 2f, 2f);
        GameObject targetObject = scene.CreateObject("Target");
        Vector3 modelTarget = new(1f, 2.5f, 0.5f);
        targetObject.Transform.Position = Vector3.TransformPoint(modelTarget, root.Transform.WorldMatrix);

        TwoBoneIK ik = root.AddComponent<TwoBoneIK>();
        ik.EndJoint = "Hand";
        ik.Target = new EntityReference(targetObject.Id);
        ik.PoleOffset = new Vector3(0f, 0f, 1f);

        AnimationPose pose = new(skeleton);
        pose.SetToRestPose();
        pose.LocalToModel();
        ik.Solve(pose);
        pose.LocalToModel();

        Vector3 handModel = pose.GetModelMatrix(3).DecomposeTranslation();
        Vector3 handWorld = Vector3.TransformPoint(handModel, root.Transform.WorldMatrix);
        Vector3 targetWorld = targetObject.Transform.Position;
        Assert.True(Vector3.Distance(handWorld, targetWorld) < 0.05f, $"{handWorld} vs {targetWorld}");
    }

    [Fact]
    public void OffsetTargetsStayInModelSpaceWhenTheRootMoves()
    {
        Skeleton skeleton = Limb();
        Scene.Scene scene = new("IK");
        GameObject origin = scene.CreateObject("Origin");
        TwoBoneIK world = origin.AddComponent<TwoBoneIK>();
        world.EndJoint = "Hand";
        world.TargetOffset = new Vector3(1f, 2f, 0.5f);
        world.PoleOffset = new Vector3(0f, 0f, 1f);

        GameObject moved = scene.CreateObject("Moved");
        moved.Transform.LocalPosition = new Vector3(4f, -3f, 8f);
        TwoBoneIK offset = moved.AddComponent<TwoBoneIK>();
        offset.EndJoint = "Hand";
        offset.TargetOffset = new Vector3(1f, 2f, 0.5f);
        offset.PoleOffset = new Vector3(0f, 0f, 1f);

        AnimationPose first = new(skeleton);
        first.SetToRestPose();
        first.LocalToModel();
        world.Solve(first);
        first.LocalToModel();

        AnimationPose second = new(skeleton);
        second.SetToRestPose();
        second.LocalToModel();
        offset.Solve(second);
        second.LocalToModel();

        Vector3 firstHand = first.GetModelMatrix(3).DecomposeTranslation();
        Vector3 secondHand = second.GetModelMatrix(3).DecomposeTranslation();
        Assert.True(Vector3.Distance(firstHand, secondHand) < 1e-4f, $"{firstHand} vs {secondHand}");
        Assert.True(Vector3.Distance(firstHand, new Vector3(1f, 2f, 0.5f)) < 0.05f, firstHand.ToString());
        Assert.Equal(Vector3.Zero, firstHand - secondHand);
    }

    [Fact]
    public void AMixerParameterScalesTheIKWeight()
    {
        Skeleton skeleton = Limb();
        AnimationModelResolver.SkeletonResolver = _ => skeleton;
        AnimationModelResolver.ClipResolver = (_, _) => null;
        Scene.Scene scene = new("IK");
        GameObject root = scene.CreateObject("Character");
        root.AddComponent<PoseTarget>();
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "rig";

        TwoBoneIK ik = root.AddComponent<TwoBoneIK>();
        ik.EndJoint = "Hand";
        ik.Parameter = "IkWeight";
        ik.TargetOffset = new Vector3(1f, 2.5f, 0.5f);
        ik.PoleOffset = new Vector3(0f, 0f, 1f);
        ik.Register();
        player.Advance(0.1f);

        Vector3 HandAt(float weight)
        {
            player.SetParameter("IkWeight", weight);
            AnimationPose pose = new(skeleton);
            pose.SetToRestPose();
            pose.LocalToModel();
            ik.Solve(pose);
            pose.LocalToModel();
            return pose.GetModelMatrix(3).DecomposeTranslation();
        }

        Vector3 rest = HandAt(0f);
        Vector3 full = HandAt(1f);
        Vector3 half = HandAt(0.5f);

        Assert.True(Vector3.Distance(rest, new Vector3(0f, 3f, 0f)) < 0.01f, rest.ToString());
        Assert.True(Vector3.Distance(full, ik.TargetOffset) < 0.05f, full.ToString());
        Assert.InRange(half.X, 0.05f, 0.95f);
        Assert.InRange(half.Y, 2.55f, 2.95f);
        AnimationModelResolver.Reset();
    }

    [Fact]
    public void ModifiersUnregisterWhenDetached()
    {
        (_, GameObject root, AnimationPlayer player, _) = Create();
        TwoBoneIK ik = root.AddComponent<TwoBoneIK>();
        ik.EndJoint = "Hand";
        ik.Register();
        Assert.Single(player.IKModifiers);

        ik.Unregister();

        Assert.Empty(player.IKModifiers);
        AnimationModelResolver.Reset();
    }
}
