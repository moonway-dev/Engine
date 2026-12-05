using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

[InspectorCategory("IK", Order = 20)]
public sealed class FootIK : IKModifier
{
    [InspectorGroup("IK")]
    [InspectorTooltip("Left foot joint of the skeleton.")]
    public string LeftFoot { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Right foot joint of the skeleton.")]
    public string RightFoot { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Joint that is raised or lowered to keep both feet on the ground (pelvis or hips).")]
    public string PelvisJoint { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Distance from the foot joint to the sole, in animator units.")]
    public float FootOffset { get; set; } = 0.05f;

    [InspectorGroup("IK")]
    [InspectorTooltip("Radius used by the ground probe.")]
    public float ProbeRadius { get; set; } = 0.05f;

    [InspectorGroup("IK")]
    [InspectorTooltip("How far down the probe looks for ground.")]
    public float ProbeDistance { get; set; } = 1.5f;

    [InspectorGroup("IK")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("How much of the pelvis correction is applied.")]
    public float PelvisWeight { get; set; } = 1f;

    [InspectorGroup("IK")]
    [InspectorTooltip("Aligns the foot rotation with the ground normal.")]
    public bool AlignToNormal { get; set; } = true;

    public static Func<Vector3, Vector3, float, float, IKProbeHit?>? GroundProbe { get; set; }

    public bool HasLeftContact { get; private set; }

    public bool HasRightContact { get; private set; }

    public float PelvisOffset { get; private set; }

    public override void Solve(AnimationPose pose)
    {
        HasLeftContact = false;
        HasRightContact = false;
        PelvisOffset = 0f;
        if (EffectiveWeight <= 0f || GroundProbe is null)
            return;
        Skeleton? skeleton = ResolveSkeleton(pose);
        if (skeleton is null || !ReferenceEquals(skeleton, pose.Skeleton) || string.IsNullOrEmpty(PelvisJoint))
            return;
        int left = skeleton.IndexOf(LeftFoot);
        int right = skeleton.IndexOf(RightFoot);
        if (left < 0 && right < 0)
            return;
        Span<bool> contact = stackalloc bool[2];
        Span<Vector3> target = stackalloc Vector3[2];
        Span<Vector3> normal = stackalloc Vector3[2];
        Span<float> adjustment = stackalloc float[2];
        for (int side = 0; side < 2; side++)
        {
            int foot = side == 0 ? left : right;
            if (foot < 0)
                continue;
            Vector3 modelPosition = pose.GetModelMatrix(foot).DecomposeTranslation();
            Vector3 worldPosition = ToWorld(modelPosition);
            IKProbeHit? hit = GroundProbe(worldPosition + Vector3.UnitY * ProbeDistance * 0.5f
                , -Vector3.UnitY, ProbeDistance, ProbeRadius);
            if (hit is not { } probe)
                continue;
            Vector3 desiredWorld = probe.Position + Vector3.UnitY * FootOffset;
            contact[side] = true;
            target[side] = ToModel(desiredWorld);
            normal[side] = probe.Normal;
            adjustment[side] = desiredWorld.Y - worldPosition.Y;
        }
        if (contact[0])
            HasLeftContact = true;
        if (contact[1])
            HasRightContact = true;
        if (!contact[0] && !contact[1])
            return;
        float raise = contact[0] && contact[1] ? MathF.Max(adjustment[0], adjustment[1]) : contact[0] ? adjustment[0] : adjustment[1];
        float blend = EffectiveWeight;
        PelvisOffset = raise * blend * Math.Clamp(PelvisWeight, 0f, 1f);
        int pelvis = skeleton.IndexOf(PelvisJoint);
        if (pelvis >= 0 && MathF.Abs(PelvisOffset) > 1e-5f)
        {
            IKSolvers.TranslateJoint(pose, pelvis, DirectionToModel(new Vector3(0f, PelvisOffset, 0f)));
            pose.LocalToModel();
        }
        Vector3 pole = Owner is null
            ? new Vector3(0f, 0f, 1f)
            : DirectionToModel(Owner.Transform.Forward).Normalized;
        for (int side = 0; side < 2; side++)
        {
            if (!contact[side])
                continue;
            PlantFoot(pose, skeleton, side == 0 ? left : right, target[side], pole, blend);
        }
        if (AlignToNormal)
        {
            if (contact[0])
                AlignFoot(pose, left, DirectionToModel(normal[0]).Normalized, blend);
            if (contact[1])
                AlignFoot(pose, right, DirectionToModel(normal[1]).Normalized, blend);
        }
    }

    private static void PlantFoot(AnimationPose pose, Skeleton skeleton, int foot, Vector3 target, Vector3 pole, float weight)
    {
        IKChain? chain = IKChain.FromEnd(skeleton, skeleton.JointNames[foot], 2);
        if (chain is null || chain.JointCount != 3)
            return;
        chain.Measure(pose);
        Vector3 start = pose.GetModelMatrix(chain.Joints[0]).DecomposeTranslation();
        Vector3 mid = pose.GetModelMatrix(chain.Joints[1]).DecomposeTranslation();
        Vector3 end = pose.GetModelMatrix(chain.Joints[2]).DecomposeTranslation();
        if (!IKSolvers.SolveTwoBone(start, mid, end, target, start + pole, 0f, 0f, weight,
            out Quaternion startCorrection, out Quaternion midCorrection, out _))
            return;
        Quaternion startRotation = pose.GetModelMatrix(chain.Joints[0]).DecomposeRotation();
        pose.GetLocalTRS(chain.Joints[0], out Vector3 translation, out Quaternion local, out Vector3 scale);
        pose.SetLocalTRS(chain.Joints[0], translation, local * IKSolvers.LocalCorrection(startRotation, startCorrection), scale);
        pose.LocalToModel();
        Quaternion midRotation = pose.GetModelMatrix(chain.Joints[1]).DecomposeRotation();
        pose.GetLocalTRS(chain.Joints[1], out translation, out local, out scale);
        pose.SetLocalTRS(chain.Joints[1], translation, local * IKSolvers.LocalCorrection(midRotation, midCorrection), scale);
        pose.LocalToModel();
    }

    private static void AlignFoot(AnimationPose pose, int foot, Vector3 modelNormal, float weight)
    {
        if (foot < 0 || modelNormal.LengthSquared <= 1e-8f)
            return;
        Quaternion model = pose.GetModelMatrix(foot).DecomposeRotation();
        Vector3 up = IKSolvers.Axis(model, Vector3.UnitY);
        Quaternion correction = Quaternion.FromToRotation(up.Normalized, modelNormal);
        Quaternion partial = Quaternion.Slerp(Quaternion.Identity, correction, Math.Clamp(weight, 0f, 1f));
        IKSolvers.SetModelRotation(pose, foot, partial * model);
        pose.LocalToModel();
    }
}
