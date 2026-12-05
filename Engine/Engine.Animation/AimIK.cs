using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

[InspectorCategory("IK", Order = 20)]
public sealed class AimIK : IKModifier
{
    [InspectorGroup("IK")]
    [InspectorTooltip("Joint that aims at the target (head, chest, ...).")]
    public string Joint { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Local axis that points at the target.")]
    public Vector3 ForwardAxis { get; set; } = new(0f, 0f, 1f);

    [InspectorGroup("IK")]
    [InspectorTooltip("Local axis used as the up reference.")]
    public Vector3 UpAxis { get; set; } = new(0f, 1f, 0f);

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that provides the target position.")]
    public EntityReference Target { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that defines the up direction of the rotated joint.")]
    public EntityReference PoleTarget { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Target position in animator space when no target object is assigned.")]
    public Vector3 TargetOffset { get; set; } = new(0f, 0f, 1f);

    [InspectorGroup("IK")]
    [InspectorTooltip("Rotation around the aim axis, in degrees.")]
    public float TwistDegrees { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Clamp applied to the aim angle, in degrees. Zero disables the cone.")]
    public float ConeDegrees { get; set; }

    public override void Solve(AnimationPose pose)
    {
        if (EffectiveWeight <= 0f || string.IsNullOrEmpty(Joint))
            return;
        Skeleton? skeleton = ResolveSkeleton(pose);
        if (skeleton is null || !ReferenceEquals(skeleton, pose.Skeleton))
            return;
        int joint = skeleton.IndexOf(Joint);
        if (joint < 0)
            return;
        Vector3 position = pose.GetModelMatrix(joint).DecomposeTranslation();
        Vector3 target = Target.Resolve(Scene) is { } targetObject ? ToModel(targetObject.Transform.Position) : TargetOffset;
        Vector3 desired = target - position;
        if (desired.LengthSquared <= 1e-10f)
            return;
        Quaternion modelRotation = pose.GetModelMatrix(joint).DecomposeRotation();
        Vector3 forward = IKSolvers.Axis(modelRotation, ForwardAxis);
        if (ConeDegrees > 0f)
        {
            float limit = Math.Clamp(ConeDegrees, 0f, 180f) * MathUtil.DegToRad;
            Vector3 forwardDirection = forward.Normalized;
            Vector3 desiredDirection = desired.Normalized;
            float angle = MathF.Acos(Math.Clamp(Vector3.Dot(forwardDirection, desiredDirection), -1f, 1f));
            if (angle > limit && angle > 1e-5f)
            {
                Vector3 axis = Vector3.Cross(desiredDirection, forwardDirection);
                if (axis.LengthSquared <= 1e-10f)
                    axis = Vector3.Cross(desiredDirection, MathF.Abs(desiredDirection.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
                if (axis.LengthSquared > 1e-10f)
                {
                    Quaternion clamp = Quaternion.FromAxisAngle(axis.Normalized, angle - limit);
                    desired = IKSolvers.Axis(clamp, desiredDirection).Normalized * desired.Length;
                }
            }
        }
        Vector3 pole = PoleTarget.Resolve(Scene) is { } poleObject ? ToModel(poleObject.Transform.Position) : Vector3.Zero;
        if (!IKSolvers.SolveAim(position, modelRotation, ForwardAxis, UpAxis, position + desired, pole,
            TwistDegrees * MathUtil.DegToRad, EffectiveWeight, out Quaternion correction, out _))
            return;
        Quaternion correctedModel = correction * modelRotation;
        IKSolvers.SetModelRotation(pose, joint, correctedModel);
        pose.LocalToModel();
    }
}
