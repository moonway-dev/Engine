using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

[InspectorCategory("IK", Order = 20)]
public sealed class TwoBoneIK : IKModifier
{
    [InspectorGroup("IK")]
    [InspectorTooltip("End joint of the chain (hand, foot, ...). The mid joint and the root are taken from the skeleton hierarchy.")]
    public string EndJoint { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that provides the target position. When empty the target offset below is used in animator space.")]
    public EntityReference Target { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that defines the elbow/knee direction. When empty the pole offset below is used.")]
    public EntityReference PoleTarget { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Target position in animator space when no target object is assigned.")]
    public Vector3 TargetOffset { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Pole direction in animator space when no pole object is assigned.")]
    public Vector3 PoleOffset { get; set; } = new(0f, 0f, 1f);

    [InspectorGroup("IK")]
    [InspectorTooltip("Rotation of the end effector around the chain axis, in degrees.")]
    public float TwistDegrees { get; set; }

    [InspectorGroup("IK")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Keeps the chain away from full extension so unreachable targets do not snap. 0 keeps it fully extended.")]
    public float Soften { get; set; }

    internal IKChain? Chain { get; private set; }

    private Skeleton? _chainSkeleton;

    public override void Solve(AnimationPose pose)
    {
        if (EffectiveWeight <= 0f || string.IsNullOrEmpty(EndJoint))
            return;
        Skeleton? skeleton = ResolveSkeleton(pose);
        if (skeleton is null || !ReferenceEquals(skeleton, pose.Skeleton))
            return;
        if (Chain is null || !ReferenceEquals(_chainSkeleton, skeleton))
        {
            Chain = IKChain.FromEnd(skeleton, EndJoint, 2);
            _chainSkeleton = skeleton;
        }
        if (Chain is null || Chain.JointCount != 3)
            return;
        Chain.Measure(pose);
        int start = Chain.Joints[0];
        int mid = Chain.Joints[1];
        int end = Chain.Joints[2];
        Vector3 startPosition = pose.GetModelMatrix(start).DecomposeTranslation();
        Vector3 midPosition = pose.GetModelMatrix(mid).DecomposeTranslation();
        Vector3 endPosition = pose.GetModelMatrix(end).DecomposeTranslation();
        Vector3 target = ResolveTarget(Target, TargetOffset);
        Vector3 pole = ResolveTarget(PoleTarget, PoleOffset);
        if (!IKSolvers.SolveTwoBone(startPosition, midPosition, endPosition, target, pole,
            TwistDegrees * MathUtil.DegToRad, Soften, EffectiveWeight,
            out Quaternion startCorrection, out Quaternion midCorrection, out _))
            return;
        ApplyCorrection(pose, start, startCorrection);
        ApplyCorrection(pose, mid, midCorrection);
    }

    private static void ApplyCorrection(AnimationPose pose, int joint, Quaternion modelCorrection)
    {
        Quaternion modelRotation = pose.GetModelMatrix(joint).DecomposeRotation();
        pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion local, out Vector3 scale);
        pose.SetLocalTRS(joint, translation, local * IKSolvers.LocalCorrection(modelRotation, modelCorrection), scale);
        pose.LocalToModel();
    }

    private Vector3 ResolveTarget(EntityReference reference, Vector3 offset)
    {
        GameObject? target = reference.Resolve(Scene);
        return target is null ? offset : ToModel(target.Transform.Position);
    }
}
