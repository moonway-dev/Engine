global using BodyHandle = RecursiveAI.OnePhysics.Physics3D.Body;
global using StaticHandle = RecursiveAI.OnePhysics.Physics3D.Body;
global using ConstraintHandle = RecursiveAI.OnePhysics.Physics3D.Joint;
using Engine.Mathematics;
using RecursiveAI.OnePhysics.Physics3D;

namespace Engine.Physics;

internal sealed class PhysicsBodyState(Body body, bool compound)
{
    public bool Compound { get; } = compound;
    public bool DetectCollisions = true;
    public RigidbodySettings Settings = RigidbodySettings.Default;
    private Func<Shape, bool>? _exceptSelf;
    private Func<Shape, bool>? _exceptDynamic;

    public Func<Shape, bool> QueryPredicate(bool includeDynamic) => includeDynamic
        ? _exceptSelf ??= shape => shape.Body != body
        : _exceptDynamic ??= shape => shape.Body != body && shape.Body.Type != RecursiveAI.OnePhysics.BodyType.Dynamic;

    public Vector3 FilterLinear(Vector3 value) => new(
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezePositionX) ? 0f : value.X,
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezePositionY) ? 0f : value.Y,
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezePositionZ) ? 0f : value.Z);

    public Vector3 FilterAngular(Vector3 value) => new(
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezeRotationX) ? 0f : value.X,
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezeRotationY) ? 0f : value.Y,
        Settings.Constraints.HasFlag(RigidbodyConstraints.FreezeRotationZ) ? 0f : value.Z);

    public Vector3 FilterAngularWorld(Vector3 value, Quaternion rotation)
    {
        if ((Settings.Constraints & RigidbodyConstraints.FreezeRotation) == 0)
            return value;
        Vector3 local = rotation.Inverse.Rotate(value);
        return rotation.Rotate(FilterAngular(local));
    }
}
