using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

public enum ChainSolverKind
{
    Fabrik,
    Ccd,
}

[InspectorCategory("IK", Order = 20)]
public sealed class ChainIK : IKModifier
{
    [InspectorGroup("IK")]
    [InspectorTooltip("Root joint of the chain.")]
    public string RootJoint { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("End joint of the chain (tail, tentacle tip, ...).")]
    public string EndJoint { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    public ChainSolverKind Solver { get; set; } = ChainSolverKind.Fabrik;

    [InspectorGroup("IK")]
    [InspectorRange(1, 64)]
    public int Iterations { get; set; } = 12;

    [InspectorGroup("IK")]
    public float Tolerance { get; set; } = 0.005f;

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that provides the target position.")]
    public EntityReference Target { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Object that pins the middle of the chain (magnet). Only used by FABRIK.")]
    public EntityReference Magnet { get; set; }

    [InspectorGroup("IK")]
    [InspectorTooltip("Target position in animator space when no target object is assigned.")]
    public Vector3 TargetOffset { get; set; }

    private Vector3[] _positions = [];

    public override void Solve(AnimationPose pose)
    {
        if (EffectiveWeight <= 0f || string.IsNullOrEmpty(RootJoint) || string.IsNullOrEmpty(EndJoint))
            return;
        Skeleton? skeleton = ResolveSkeleton(pose);
        if (skeleton is null || !ReferenceEquals(skeleton, pose.Skeleton))
            return;
        IKChain? chain = IKChain.Resolve(skeleton, RootJoint, EndJoint);
        if (chain is null)
            return;
        if (_positions.Length != chain.JointCount)
            _positions = new Vector3[chain.JointCount];
        chain.Measure(pose);
        chain.ReadPositions(pose, _positions);
        GameObject? targetObject = Target.Resolve(Scene);
        GameObject? magnetObject = Magnet.Resolve(Scene);
        Vector3 target = targetObject is null ? TargetOffset : ToModel(targetObject.Transform.Position);
        Vector3 magnet = magnetObject is null ? Vector3.Zero : ToModel(magnetObject.Transform.Position);
        bool useMagnet = magnetObject is not null;
        if (Solver == ChainSolverKind.Fabrik)
            IKSolvers.SolveFabrik(_positions, chain.Lengths, target, useMagnet, magnet, Math.Max(1, Iterations), Math.Max(1e-4f, Tolerance));
        else
            IKSolvers.SolveCcd(_positions, target, Math.Max(1, Iterations), Math.Max(1e-4f, Tolerance));
        IKSolvers.WriteChain(pose, chain.Joints, _positions, EffectiveWeight);
    }
}
