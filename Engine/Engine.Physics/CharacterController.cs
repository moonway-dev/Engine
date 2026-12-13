using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Physics;

[Flags]
public enum CharacterCollisionFlags
{
    None = 0,
    Sides = 1,
    Above = 2,
    Below = 4,
}

internal readonly record struct CharacterControllerRollbackState(Vector3 Position, Quaternion Rotation, float Radius, float Height,
    Vector3 Center, float SlopeLimit, float StepOffset, float SkinWidth, float MinMoveDistance, int CollisionMask,
    bool DetectCollisions, bool Enabled, bool IsGrounded, Vector3 GroundNormal, CharacterCollisionFlags CollisionFlags, Vector3 StepDirection);

[InspectorTooltip("Swept capsule mover. Call Move from code each frame; resolves walls, steps, slopes and ceilings against the physics world.")]
[InspectorCategory("Physics", Order = 40)]
public sealed class CharacterController : Component
{
    [InspectorGroup("Capsule")]
    [InspectorTooltip("Capsule radius in world units.")]
    [InspectorRange(0.01f, 10f)]
    public float Radius { get; set; } = 0.35f;

    [InspectorGroup("Capsule")]
    [InspectorTooltip("Total capsule height including the two caps.")]
    [InspectorRange(0.01f, 10f)]
    public float Height { get; set; } = 1.8f;

    [InspectorGroup("Capsule")]
    [InspectorTooltip("Capsule centre offset from the object origin in local space.")]
    public Vector3 Center { get; set; } = new(0f, 0.9f, 0f);

    [InspectorGroup("Movement")]
    [InspectorTooltip("Maximum walkable slope angle in degrees.")]
    [InspectorRange(0f, 89f)]
    public float SlopeLimit { get; set; } = 45f;

    [InspectorGroup("Movement")]
    [InspectorTooltip("Maximum ledge height the capsule climbs automatically.")]
    [InspectorRange(0f, 2f)]
    public float StepOffset { get; set; } = 0.35f;

    [InspectorGroup("Movement")]
    [InspectorTooltip("Distance the capsule keeps from surfaces.")]
    [InspectorRange(0f, 0.2f)]
    public float SkinWidth { get; set; } = 0.02f;

    [InspectorGroup("Movement")]
    [InspectorTooltip("Motions shorter than this are ignored.")]
    [InspectorRange(0f, 0.2f)]
    public float MinMoveDistance { get; set; }

    [InspectorGroup("Collision")]
    [InspectorLayer]
    [InspectorTooltip("Physics layers the capsule collides with.")]
    public int CollisionMask { get; set; } = -1;

    [InspectorGroup("Collision")]
    [InspectorTooltip("Resolve collisions against the physics world. Disable to move through everything.")]
    public bool DetectCollisions { get; set; } = true;

    [SceneIgnore]
    public bool IsGrounded { get; private set; }

    [SceneIgnore]
    public Vector3 GroundNormal { get; private set; } = Vector3.UnitY;

    [SceneIgnore]
    public CharacterCollisionFlags CollisionFlags { get; private set; }

    public float EffectiveRadius => MathF.Max(MathUtil.Epsilon, MathF.Abs(Radius));

    public float CylinderLength => MathF.Max(0f, MathF.Abs(Height) - EffectiveRadius * 2f);

    internal PhysicsWorld? World { get; set; }

    private Vector3 _stepDirection;

    internal CharacterControllerRollbackState CaptureRollbackState() => new(Transform.Position, Transform.Rotation, Radius, Height,
        Center, SlopeLimit, StepOffset, SkinWidth, MinMoveDistance, CollisionMask, DetectCollisions, Enabled,
        IsGrounded, GroundNormal, CollisionFlags, _stepDirection);

    internal void RestoreRollbackState(CharacterControllerRollbackState state)
    {
        Transform.Position = state.Position;
        Transform.Rotation = state.Rotation;
        Radius = state.Radius;
        Height = state.Height;
        Center = state.Center;
        SlopeLimit = state.SlopeLimit;
        StepOffset = state.StepOffset;
        SkinWidth = state.SkinWidth;
        MinMoveDistance = state.MinMoveDistance;
        CollisionMask = state.CollisionMask;
        DetectCollisions = state.DetectCollisions;
        Enabled = state.Enabled;
        IsGrounded = state.IsGrounded;
        GroundNormal = state.GroundNormal;
        CollisionFlags = state.CollisionFlags;
        _stepDirection = state.StepDirection;
    }

    private float GroundCos => MathF.Cos(Math.Clamp(SlopeLimit, 0f, 89f) * MathUtil.DegToRad);

    private float Skin => MathF.Max(0.001f, SkinWidth);

    public void Teleport(Vector3 position)
    {
        Transform.Position = position;
        _stepDirection = Vector3.Zero;
        SetGrounded(false, Vector3.UnitY);
        CollisionFlags = CharacterCollisionFlags.None;
    }

    public bool TrySetHeight(float height)
    {
        float minimum = 2f * EffectiveRadius;
        height = MathF.Max(minimum, height);
        float change = height - MathF.Max(minimum, MathF.Abs(Height));
        if (MathF.Abs(change) <= 1e-5f)
            return true;

        Vector3 adjustment = Transform.Rotation.Inverse.Rotate(Vector3.UnitY * (0.5f * change));
        if (change > 0f && DetectCollisions)
        {
            if (World is null || World.SweepCapsule(CapsuleCenter(Transform.Position), Quaternion.Identity, Vector3.UnitY,
                change + Skin, EffectiveRadius, CylinderLength, out _, layerMask: CollisionMask))
                return false;
        }
        Center += adjustment;
        Height = height;
        return true;
    }

    public CharacterCollisionFlags Move(Vector3 motion)
    {
        CollisionFlags = CharacterCollisionFlags.None;
        if (!IsActiveInHierarchy || World is null)
        {
            _stepDirection = Vector3.Zero;
            SetGrounded(false, Vector3.UnitY);
            return CollisionFlags;
        }

        float minimum = MathF.Max(0.00001f, MinMoveDistance);
        if (motion.LengthSquared < minimum * minimum)
            motion = Vector3.Zero;
        Vector3 position = Transform.Position;
        if (!DetectCollisions)
        {
            Transform.Position = position + motion;
            _stepDirection = Vector3.Zero;
            SetGrounded(false, Vector3.UnitY);
            return CollisionFlags;
        }

        Vector3 start = position;
        bool supported = motion.Y <= 0f && ProbeGround(start, out _, out _);
        Vector3 horizontal = new(motion.X, 0f, motion.Z);
        Vector3 remaining = motion;
        bool hitSide = false;
        bool hitCeiling = false;
        bool hitGround = false;
        for (int iteration = 0; iteration < 5 && remaining.LengthSquared > 1e-10f; iteration++)
        {
            float distance = remaining.Length;
            Vector3 direction = remaining / distance;
            if (!Sweep(position, direction, distance + Skin, out PhysicsSweepHit sweep))
            {
                position += remaining;
                break;
            }
            if (sweep.StartedIntersecting && sweep.Normal.LengthSquared <= 0.25f)
            {
                position += remaining;
                break;
            }

            float travel = Math.Clamp(sweep.Distance - Skin, 0f, distance);
            position += direction * travel;
            float up = sweep.Normal.Y;
            if (up >= GroundCos)
                hitGround = true;
            else if (up <= -0.5f && direction.Y > 0f)
                hitCeiling = true;
            else
                hitSide = true;

            if (sweep.StartedIntersecting)
            {
                remaining = Vector3.Zero;
                break;
            }

            remaining = direction * (distance - travel);
            remaining -= sweep.Normal * MathF.Min(0f, Vector3.Dot(remaining, sweep.Normal));
            if (up > 0f && up < GroundCos && remaining.Y > 0f)
                remaining.Y = 0f;
        }

        Vector3 stepNormal = Vector3.Zero;
        if (supported && hitSide && StepOffset > 0f && horizontal.LengthSquared > 1e-8f &&
            TryStep(start, horizontal, out Vector3 stepped, out Vector3 normal) &&
            Vector3.Dot(stepped - position, horizontal / horizontal.Length) > 0.001f)
        {
            position = stepped;
            stepNormal = normal;
            _stepDirection = horizontal.Normalized;
            hitGround = true;
            hitSide = false;
        }

        if (stepNormal.LengthSquared > 0f)
        {
            SetGrounded(true, stepNormal);
        }
        else if (motion.Y <= 0f && ProbeGround(position, out PhysicsSweepHit ground, out bool onEdge))
        {
            float correction = GroundProbeLift + Skin - ground.Distance;
            if (correction > 0f || supported)
                position += Vector3.UnitY * correction;
            if (!onEdge)
                _stepDirection = Vector3.Zero;
            SetGrounded(true, ground.Normal);
            hitGround = true;
        }
        else
        {
            _stepDirection = Vector3.Zero;
            SetGrounded(false, Vector3.UnitY);
        }

        Transform.Position = position;
        if (hitGround)
            CollisionFlags |= CharacterCollisionFlags.Below;
        if (hitCeiling)
            CollisionFlags |= CharacterCollisionFlags.Above;
        if (hitSide)
            CollisionFlags |= CharacterCollisionFlags.Sides;
        return CollisionFlags;
    }

    private bool TryStep(Vector3 start, Vector3 horizontal, out Vector3 result, out Vector3 groundNormal)
    {
        result = start;
        groundNormal = Vector3.UnitY;
        float distance = horizontal.Length;
        Vector3 direction = horizontal / distance;
        float lift = StepOffset;
        if (Sweep(start, Vector3.UnitY, lift + Skin, out PhysicsSweepHit up))
            lift = up.Distance - Skin;
        if (lift <= 0.001f)
            return false;

        Vector3 lifted = start + Vector3.UnitY * lift;
        if (Sweep(lifted, direction, distance + Skin, out PhysicsSweepHit ahead))
            distance = Math.Clamp(ahead.Distance - Skin, 0f, distance);
        if (distance <= 0.001f)
            return false;

        Vector3 forward = lifted + direction * distance;
        Vector3 feet = CapsuleCenter(forward) - Vector3.UnitY * (CylinderLength * 0.5f + EffectiveRadius);
        Vector3 lead = feet + direction * (EffectiveRadius + Skin);
        if (!World!.RayCast(lead, -Vector3.UnitY, lift + Skin, out PhysicsRayHit down, layerMask: CollisionMask) ||
            down.Normal.Y < GroundCos)
            return false;
        Vector3 across = Vector3.Cross(Vector3.UnitY, direction) * (EffectiveRadius * 0.4f);
        if (!HasStepSupport(lead + across, down.Distance) || !HasStepSupport(lead - across, down.Distance))
            return false;

        float drop = MathF.Max(0f, down.Distance - Skin);
        if (Sweep(forward, -Vector3.UnitY, drop + Skin, out PhysicsSweepHit obstruction))
            drop = MathF.Min(drop, MathF.Max(0f, obstruction.Distance - Skin));
        result = forward - Vector3.UnitY * drop;
        groundNormal = down.Normal;
        return result.Y > start.Y + 0.001f;
    }

    private bool HasStepSupport(Vector3 origin, float distance) =>
        World!.RayCast(origin, -Vector3.UnitY, distance + 0.025f, out PhysicsRayHit hit, layerMask: CollisionMask) &&
        hit.Normal.Y >= GroundCos && MathF.Abs(hit.Distance - distance) <= 0.025f;

    private const float GroundProbeLift = 0.08f;
    private const float GroundSnap = 0.05f;

    private bool ProbeGround(Vector3 position, out PhysicsSweepHit hit, out bool onEdge)
    {
        bool grounded = ProbeCapsuleGround(position, out hit);
        onEdge = false;
        if (_stepDirection.LengthSquared <= 1e-8f)
            return grounded;

        float lift = GroundProbeLift + Skin + GroundSnap;
        Vector3 feet = CapsuleCenter(position) - Vector3.UnitY * (CylinderLength * 0.5f + EffectiveRadius);
        Vector3 lead = feet + _stepDirection * (EffectiveRadius + Skin) + Vector3.UnitY * GroundProbeLift;
        if (!World!.RayCast(lead, -Vector3.UnitY, lift, out PhysicsRayHit ray, layerMask: CollisionMask) ||
            ray.Normal.Y < GroundCos || GroundProbeLift + Skin - ray.Distance > GroundSnap ||
            grounded && hit.Distance <= ray.Distance + 0.004f)
            return grounded;

        Vector3 across = Vector3.Cross(Vector3.UnitY, _stepDirection) * (EffectiveRadius * 0.4f);
        if (!HasStepSupport(lead + across, ray.Distance) || !HasStepSupport(lead - across, ray.Distance))
            return grounded;

        hit = new PhysicsSweepHit(ray.Distance, ray.Normal, lead - Vector3.UnitY * ray.Distance);
        onEdge = true;
        return true;
    }

    private bool ProbeCapsuleGround(Vector3 position, out PhysicsSweepHit hit)
    {
        Vector3 bottom = CapsuleCenter(position) - Vector3.UnitY * (CylinderLength * 0.5f - GroundProbeLift);
        float lift = GroundProbeLift + Skin + GroundSnap;
        if (World!.SweepSphereForSupport(bottom, -Vector3.UnitY, lift + 0.15f, EffectiveRadius,
            Vector3.UnitY, GroundCos, out hit, layerMask: CollisionMask) && !hit.StartedIntersecting && hit.Distance <= lift)
            return true;

        if (!World.RayCast(bottom, -Vector3.UnitY, lift + EffectiveRadius / GroundCos, out PhysicsRayHit ray, layerMask: CollisionMask) ||
            ray.Normal.Y < GroundCos)
            return false;
        float distance = ray.Distance - EffectiveRadius / ray.Normal.Y;
        if (distance > lift)
            return false;
        hit = new PhysicsSweepHit(MathF.Max(0f, distance), ray.Normal, bottom - Vector3.UnitY * ray.Distance);
        return true;
    }

    private void SetGrounded(bool grounded, Vector3 normal)
    {
        IsGrounded = grounded;
        GroundNormal = normal;
    }

    private Vector3 CapsuleCenter(Vector3 position) => position + Vector3.Rotate(Center, Transform.Rotation);

    private bool Sweep(Vector3 position, Vector3 direction, float distance, out PhysicsSweepHit hit) =>
        World!.SweepCapsule(CapsuleCenter(position), Quaternion.Identity, direction, distance,
            EffectiveRadius, CylinderLength, out hit, layerMask: CollisionMask);

    public override void OnDrawGizmos() =>
        DebugDraw.DrawWireCapsule(CapsuleCenter(Transform.Position), Quaternion.Identity, EffectiveRadius, CylinderLength);
}
