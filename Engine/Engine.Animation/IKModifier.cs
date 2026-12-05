using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

public abstract class IKModifier : Component, IIKModifier
{
    private AnimationMixer? _animator;

    [InspectorGroup("IK")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Blend factor of the solver result. Zero leaves the animated pose untouched.")]
    public float Weight { get; set; } = 1f;

    [InspectorGroup("IK")]
    [InspectorTooltip("Order in which pose modifiers run. Lower values run first.")]
    public int Order { get; set; } = 100;

    [InspectorGroup("IK")]
    [InspectorTooltip("Skinned model that provides the skeleton. Leave empty to use the animator of this object.")]
    public string Model { get; set; } = string.Empty;

    [InspectorGroup("IK")]
    [InspectorTooltip("Animator parameter that scales the blend weight. Leave empty to use the weight above.")]
    public string Parameter { get; set; } = string.Empty;

    protected float EffectiveWeight
    {
        get
        {
            if (!string.IsNullOrEmpty(Parameter) && OwnerAnimator is { } animator)
                return Math.Clamp(animator.GetParameter(Parameter), 0f, 1f);
            return Math.Clamp(Weight, 0f, 1f);
        }
    }

    [SceneIgnore]
    [InspectorHidden]
    public AnimationMixer? OwnerAnimator { get; private set; }

    protected override void OnAttach()
    {
        base.OnAttach();
        Register();
    }

    protected override void OnDetach()
    {
        Unregister();
        base.OnDetach();
    }

    public void Register()
    {
        if (Owner is null)
            return;
        AnimationMixer? animator = Owner.GetComponent<AnimationMixer>();
        if (animator is null)
        {
            foreach (AnimationMixer candidate in Owner.GetComponentsInChildren<AnimationMixer>())
            {
                animator = candidate;
                break;
            }
        }
        if (ReferenceEquals(animator, _animator))
            return;
        Unregister();
        _animator = animator;
        OwnerAnimator = animator;
        _animator?.AddIKModifier(this);
    }

    public void Unregister()
    {
        _animator?.RemoveIKModifier(this);
        _animator = null;
        OwnerAnimator = null;
    }

    public abstract void Solve(AnimationPose pose);

    public void Modify(AnimationPose pose) => Solve(pose);

    protected Skeleton? ResolveSkeleton(AnimationPose pose)
    {
        string key = Model;
        if (string.IsNullOrEmpty(key))
            return pose.Skeleton;
        return AnimationModelResolver.SkeletonResolver?.Invoke(key) ?? pose.Skeleton;
    }

    protected Matrix4x4 ModelToWorld => Owner is null ? Matrix4x4.Identity : Owner.Transform.WorldMatrix;

    protected Matrix4x4 WorldToModel => Owner is null ? Matrix4x4.Identity : Owner.Transform.WorldMatrix.Invert();

    protected Vector3 ToModel(Vector3 worldPosition) => Vector3.TransformPoint(worldPosition, WorldToModel);

    protected Vector3 ToWorld(Vector3 modelPosition) => Vector3.TransformPoint(modelPosition, ModelToWorld);

    protected Vector3 DirectionToModel(Vector3 worldDirection) =>
        Vector3.TransformDirection(worldDirection, WorldToModel);

    protected Vector3 DirectionToWorld(Vector3 modelDirection) =>
        Vector3.TransformDirection(modelDirection, ModelToWorld);
}
