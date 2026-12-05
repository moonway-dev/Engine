using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities.Memory;
using Engine.Mathematics;
using Engine.Scene;
using NVector3 = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;

namespace Engine.Physics;

public enum RigidBodyKind
{
    Static,
    Dynamic,
    Kinematic,
}

public readonly record struct PhysicsRayHit(float Distance, Vector3 Normal);

    public readonly record struct PhysicsSweepHit(float Distance, Vector3 Normal, Vector3 Position, bool StartedIntersecting = false);

public sealed class PhysicsWorld : IDisposable
{
    private const float Epsilon = MathUtil.Epsilon;

    private readonly BufferPool _bufferPool;
    private readonly Simulation _simulation;
    private readonly BepuUtilities.ThreadDispatcher _dispatcher = new(Environment.ProcessorCount);
    private readonly PhysicsBodySettings _settings;
    private readonly Dictionary<(PhysicsMeshData Mesh, Vector3 Scale), ConvexShapeEntry> _convexShapes = [];
    private bool _disposed;

    private readonly record struct ConvexShapeEntry(TypedIndex Index, NVector3 Center, ConvexHull Hull);

    public PhysicsWorld(Vector3 gravity)
    {
        _bufferPool = new BufferPool();
        _settings = new PhysicsBodySettings { Gravity = ToSystem(gravity) };
        _simulation = Simulation.Create(
            _bufferPool,
            new NarrowPhaseCallbacks(_settings),
            new PoseIntegratorCallbacks(_settings),
            new SolveDescription(8, 2));
    }

    public Vector3 Gravity
    {
        get => ToEngine(_settings.Gravity);
        set => _settings.Gravity = ToSystem(value);
    }

    public Simulation Simulation => _simulation;

    public BodyHandle AddDynamic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders, float mass) =>
        AddDynamic(position, rotation, colliders, mass, out _);

    public BodyHandle AddDynamic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders, float mass, out Vector3 centerOfMassOffset)
    {
        centerOfMassOffset = Vector3.Zero;
        if (colliders.Count == 0)
            throw new ArgumentException("At least one collider is required.", nameof(colliders));
        RigidPose pose = new(ToSystem(position), ToSystemQuaternion(rotation));
        BodyDescription description;
        List<int> childLayers = [];
        if (TryGetSingleShape(colliders, out PhysicsColliderSpec? single))
        {
            PhysicsColliderSpec spec = single!;
            description = spec.Kind switch
            {
                PhysicsColliderKind.Sphere => BodyDescription.CreateConvexDynamic(pose, MathF.Max(mass, Epsilon), _simulation.Shapes, new Sphere(MathF.Max(spec.Radius, Epsilon))),
                PhysicsColliderKind.Capsule => BodyDescription.CreateConvexDynamic(pose, MathF.Max(mass, Epsilon), _simulation.Shapes, CreateCapsule(spec)),
                PhysicsColliderKind.Cylinder => BodyDescription.CreateConvexDynamic(ApplySpecToPose(pose, spec), MathF.Max(mass, Epsilon), _simulation.Shapes, CreateCylinder(spec)),
                _ => BodyDescription.CreateConvexDynamic(pose, MathF.Max(mass, Epsilon), _simulation.Shapes, CreateBox(spec)),
            };
        }
        else
        {
            Buffer<CompoundChild> children = BuildCompound(colliders, RigidBodyKind.Dynamic, mass, out BodyInertia inertia, out Vector3 centerOfMass, out childLayers);
            TypedIndex compoundIndex = _simulation.Shapes.Add(new Compound(children));
            centerOfMassOffset = centerOfMass;
            pose.Position += ToSystem(rotation.Rotate(centerOfMass));
            description = BodyDescription.CreateDynamic(pose, inertia, new CollidableDescription(compoundIndex, 0.1f), new BodyActivityDescription(0.01f));
        }
        BodyHandle handle = _simulation.Bodies.Add(description);
        _settings.Bodies.Add(handle, new PhysicsBodyState(description.LocalInertia, ToEngine(description.Pose.Position), ToEngine(description.Pose.Orientation)));
        _settings.SetBodyChildLayers(handle, childLayers);
        return handle;
    }

    public BodyHandle AddKinematic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders)
    {
        if (colliders.Count == 0)
            throw new ArgumentException("At least one collider is required.", nameof(colliders));
        RigidPose pose = new(ToSystem(position), ToSystemQuaternion(rotation));
        BodyDescription description;
        if (colliders.Count == 1 && colliders[0].Kind == PhysicsColliderKind.Mesh)
        {
            PhysicsColliderSpec spec = colliders[0];
            pose.Position += ToSystem(rotation.Rotate(spec.Center));
            pose.Orientation = ToSystemQuaternion(rotation * spec.Rotation);
            if (TryCreateConvexShape(spec, out TypedIndex convexIndex, out NVector3 convexCenter, out _))
            {
                pose.Position += NVector3.Transform(convexCenter, pose.Orientation);
                description = CreateKinematic(pose, convexIndex);
            }
            else
            {
                description = CreateKinematic(pose, CreateMeshShape(spec, out _));
            }
        }
        else if (TryGetSingleShape(colliders, out PhysicsColliderSpec? single))
        {
            PhysicsColliderSpec spec = single!;
            description = spec.Kind switch
            {
                PhysicsColliderKind.Sphere => BodyDescription.CreateConvexKinematic(pose, _simulation.Shapes, new Sphere(MathF.Max(spec.Radius, Epsilon))),
                PhysicsColliderKind.Capsule => BodyDescription.CreateConvexKinematic(pose, _simulation.Shapes, CreateCapsule(spec)),
                PhysicsColliderKind.Cylinder => BodyDescription.CreateConvexKinematic(ApplySpecToPose(pose, spec), _simulation.Shapes, CreateCylinder(spec)),
                _ => BodyDescription.CreateConvexKinematic(pose, _simulation.Shapes, CreateBox(spec)),
            };
        }
        else
        {
            Buffer<CompoundChild> children = BuildCompound(colliders, RigidBodyKind.Kinematic, 1f, out _, out _, out _);
            TypedIndex compoundIndex = _simulation.Shapes.Add(new Compound(children));
            description = BodyDescription.CreateKinematic(pose, new CollidableDescription(compoundIndex, 0.1f), new BodyActivityDescription(0.01f));
        }
        BodyHandle handle = _simulation.Bodies.Add(description);
        _settings.Bodies.Add(handle, new PhysicsBodyState(description.LocalInertia, ToEngine(description.Pose.Position), ToEngine(description.Pose.Orientation)));
        return handle;
    }

    public StaticHandle AddStatic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders)
    {
        if (colliders.Count == 0)
            throw new ArgumentException("At least one collider is required.", nameof(colliders));
        RigidPose pose = new(ToSystem(position), ToSystemQuaternion(rotation));
        TypedIndex shapeIndex;
        if (colliders.Count == 1 && colliders[0].Kind == PhysicsColliderKind.Mesh)
        {
            PhysicsColliderSpec spec = colliders[0];
            pose.Position += ToSystem(rotation.Rotate(spec.Center));
            pose.Orientation = ToSystemQuaternion(rotation * spec.Rotation);
            if (TryCreateConvexShape(spec, out TypedIndex convexIndex, out NVector3 convexCenter, out _))
            {
                pose.Position += NVector3.Transform(convexCenter, pose.Orientation);
                shapeIndex = convexIndex;
            }
            else
            {
                shapeIndex = CreateMeshShape(spec, out _);
            }
        }
        else if (TryGetSingleShape(colliders, out PhysicsColliderSpec? single))
        {
            PhysicsColliderSpec spec = single!;
            shapeIndex = spec.Kind switch
            {
                PhysicsColliderKind.Sphere => _simulation.Shapes.Add(new Sphere(MathF.Max(spec.Radius, Epsilon))),
                PhysicsColliderKind.Capsule => _simulation.Shapes.Add(CreateCapsule(spec)),
                _ => _simulation.Shapes.Add(CreateBox(spec)),
            };
        }
        else
        {
            Buffer<CompoundChild> children = BuildCompound(colliders, RigidBodyKind.Static, 1f, out _, out Vector3 centerOfMass, out _);
            shapeIndex = _simulation.Shapes.Add(new Compound(children));
            pose.Position += ToSystem(rotation.Rotate(centerOfMass));
        }
        StaticDescription description = new(pose, shapeIndex);
        return _simulation.Statics.Add(description);
    }

    private static BodyDescription CreateKinematic(RigidPose pose, TypedIndex shapeIndex) =>
        BodyDescription.CreateKinematic(pose, new CollidableDescription(shapeIndex, 0.1f), new BodyActivityDescription(0.01f));

    private static Box CreateBox(PhysicsColliderSpec spec) => new(
        MathF.Max(spec.Size.X, Epsilon),
        MathF.Max(spec.Size.Y, Epsilon),
        MathF.Max(spec.Size.Z, Epsilon));

    private static Cylinder CreateCylinder(PhysicsColliderSpec spec) =>
        new(MathF.Max(spec.Radius, Epsilon), MathF.Max(spec.Length, Epsilon));

    private static RigidPose ApplySpecToPose(RigidPose pose, PhysicsColliderSpec spec)
    {
        RigidPose result = pose;
        result.Position += NVector3.Transform(ToSystem(spec.Center), pose.Orientation);
        result.Orientation = pose.Orientation * ToSystemQuaternion(spec.Rotation);
        return result;
    }

    private static Capsule CreateCapsule(PhysicsColliderSpec spec)
    {
        float radius = MathF.Min(MathF.Max(spec.Radius, Epsilon), MathF.Max(spec.Size.Y * 0.5f, Epsilon));
        float length = MathF.Max(0f, spec.Size.Y - radius * 2f);
        return new Capsule(radius, length);
    }

    private static bool TryGetSingleShape(IReadOnlyList<PhysicsColliderSpec> colliders, out PhysicsColliderSpec? single)
    {
        single = null;
        if (colliders.Count != 1)
            return false;
        PhysicsColliderSpec spec = colliders[0];
        if (spec.Kind == PhysicsColliderKind.Mesh || spec.Center != Vector3.Zero || spec.Rotation != Quaternion.Identity)
            return false;
        single = spec;
        return true;
    }

    private Buffer<CompoundChild> BuildCompound(IReadOnlyList<PhysicsColliderSpec> colliders, RigidBodyKind kind, float mass, out BodyInertia inertia, out Vector3 centerOfMass, out List<int> childLayers)
    {
        List<(PhysicsColliderSpec Spec, RigidPose Pose)> children = [];
        List<int> layers = [];
        foreach (PhysicsColliderSpec spec in colliders)
        {
            if (spec.Kind == PhysicsColliderKind.Mesh && (spec.Mesh is null || spec.Mesh.Indices.Length < 3))
                continue;
            children.Add((spec, new RigidPose(ToSystem(spec.Center), ToSystemQuaternion(spec.Rotation))));
            layers.Add(spec.Layer);
        }
        childLayers = layers;

        CompoundBuilder builder = new(_bufferPool, _simulation.Shapes, Math.Max(children.Count, 1));
        try
        {
            if (children.Count == 0)
                throw new ArgumentException("At least one valid collider is required.", nameof(colliders));

            float totalWeightScale = 0f;
            if (kind == RigidBodyKind.Dynamic)
            {
                foreach ((PhysicsColliderSpec spec, _) in children)
                    totalWeightScale += MathF.Max(spec.WeightScale, 0f);
                totalWeightScale = MathF.Max(totalWeightScale, Epsilon);
            }
            float weight = kind == RigidBodyKind.Dynamic ? MathF.Max(mass, Epsilon) : 1f;
            foreach ((PhysicsColliderSpec spec, RigidPose pose) in children)
            {
                float childWeight = kind == RigidBodyKind.Dynamic
                    ? MathF.Max(weight * MathF.Max(spec.WeightScale, 0f) / totalWeightScale, Epsilon)
                    : 1f;
                switch (spec.Kind)
                {
                    case PhysicsColliderKind.Sphere:
                        builder.Add(new Sphere(MathF.Max(spec.Radius, Epsilon)), pose, childWeight);
                        break;
                    case PhysicsColliderKind.Capsule:
                        builder.Add(CreateCapsule(spec), pose, childWeight);
                        break;
                    case PhysicsColliderKind.Cylinder:
                        builder.Add(CreateCylinder(spec), pose, childWeight);
                        break;
                    case PhysicsColliderKind.Mesh:
                        if (TryCreateConvexShape(spec, out TypedIndex convexIndex, out NVector3 convexCenter, out BepuPhysics.Collidables.ConvexHull convexShape))
                        {
                            RigidPose convexPose = new(pose.Position + NVector3.Transform(convexCenter, pose.Orientation), pose.Orientation);
                            if (kind == RigidBodyKind.Dynamic)
                            {
                                BodyInertia convexInertia = convexShape.ComputeInertia(childWeight);
                                BepuUtilities.Matrix3x3.CreateFromQuaternion(convexPose.Orientation, out BepuUtilities.Matrix3x3 convexRotation);
                                BepuUtilities.Symmetric3x3.RotationSandwich(convexRotation, convexInertia.InverseInertiaTensor, out BepuUtilities.Symmetric3x3 rotatedInertia);
                                builder.Add(convexIndex, convexPose, rotatedInertia, 1f / convexInertia.InverseMass);
                            }
                            else
                            {
                                builder.AddForKinematic(convexIndex, convexPose, childWeight);
                            }
                            break;
                        }
                        TypedIndex meshIndex = CreateMeshShape(spec, out BepuPhysics.Collidables.Mesh meshShape);
                        if (kind == RigidBodyKind.Dynamic)
                        {
                            BodyInertia meshInertia = meshShape.ComputeClosedInertia(childWeight);
                            builder.Add(meshIndex, pose, meshInertia.InverseInertiaTensor, 1f / meshInertia.InverseMass);
                        }
                        else
                        {
                            builder.AddForKinematic(meshIndex, pose, childWeight);
                        }
                        break;
                    default:
                        builder.Add(CreateBox(spec), pose, childWeight);
                        break;
                }
            }

            if (kind == RigidBodyKind.Dynamic)
            {
                builder.BuildDynamicCompound(out Buffer<CompoundChild> dynamicChildren, out inertia, out NVector3 center);
                centerOfMass = ToEngine(center);
                return dynamicChildren;
            }
            inertia = default;
            builder.BuildKinematicCompound(out Buffer<CompoundChild> kinematicChildren);
            centerOfMass = Vector3.Zero;
            return kinematicChildren;
        }
        finally
        {
            builder.Dispose();
        }
    }

    private bool TryCreateConvexShape(PhysicsColliderSpec spec, out TypedIndex index, out NVector3 center, out ConvexHull hull)
    {
        index = default;
        center = default;
        hull = default;
        PhysicsMeshData? mesh = spec.Mesh;
        if (!spec.Convex || mesh is null || mesh.Vertices.Length < 4)
            return false;
        if (_convexShapes.TryGetValue((mesh, spec.Size), out ConvexShapeEntry cached))
        {
            index = cached.Index;
            center = cached.Center;
            hull = cached.Hull;
            return true;
        }
        NVector3 scale = ToSystem(spec.Size);
        System.Numerics.Vector3[] points = new System.Numerics.Vector3[mesh.Vertices.Length];
        for (int index2 = 0; index2 < points.Length; index2++)
            points[index2] = ToSystem(mesh.Vertices[index2]) * scale;
        System.Numerics.Vector3[] reduced = ConvexHullPreview.ReducePoints(points);
        try
        {
            ConvexHullHelper.CreateShape(reduced.AsSpan(), _bufferPool, out center, out hull);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
        index = _simulation.Shapes.Add(hull);
        _convexShapes[(mesh, spec.Size)] = new ConvexShapeEntry(index, center, hull);
        return true;
    }

    private TypedIndex CreateMeshShape(PhysicsColliderSpec spec, out BepuPhysics.Collidables.Mesh shape)
    {
        PhysicsMeshData mesh = spec.Mesh!;
        int triangleCount = mesh.Indices.Length / 3;
        for (int index = 0; index < triangleCount * 3; index++)
            if (mesh.Indices[index] >= mesh.Vertices.Length)
                throw new ArgumentException("Mesh collider contains an out-of-range vertex index.", nameof(spec));
        _bufferPool.Take<Triangle>(triangleCount, out Buffer<Triangle> triangles);
        NVector3 scale = ToSystem(spec.Size);
        for (int i = 0; i < triangleCount; i++)
        {
            int index = i * 3;
            triangles[i] = new Triangle(
                ToSystem(mesh.Vertices[mesh.Indices[index]]),
                ToSystem(mesh.Vertices[mesh.Indices[index + 1]]),
                ToSystem(mesh.Vertices[mesh.Indices[index + 2]]));
        }
        shape = new BepuPhysics.Collidables.Mesh(triangles, scale, _bufferPool);
        return _simulation.Shapes.Add(shape);
    }

    public void RemoveBody(BodyHandle handle)
    {
        TypedIndex shape = _simulation.Bodies[handle].Collidable.Shape;
        _simulation.Bodies.Remove(handle);
        _settings.Bodies.Remove(handle);
        _settings.ForgetBodyLayer(handle);
        _simulation.Shapes.RecursivelyRemoveAndDispose(shape, _bufferPool);
    }

    public void SetBodyLayer(BodyHandle handle, int layer) => _settings.SetBodyLayer(handle, layer);

    public void SetStaticLayer(StaticHandle handle, int layer) => _settings.SetStaticLayer(handle, layer);

    public void SetLayerMask(int layer, long mask) => _settings.SetLayerMask(layer, mask);

    public const float LinearConstraintFrequency = 60f;
    public const float AngularConstraintFrequency = 10f;

    public void RemoveJoint(ConstraintHandle handle)
    {
        if (!_simulation.Solver.ConstraintExists(handle))
            return;
        _simulation.Solver.Remove(handle);
    }

    private NVector3 ToLocalOffset(BodyHandle body, Vector3 worldPoint)
    {
        RigidPose pose = _simulation.Bodies[body].Pose;
        return ToSystem(ToEngine(pose.Orientation).Inverse.Rotate(worldPoint - ToEngine(pose.Position)));
    }

    private NVector3 ToLocalAxis(BodyHandle body, Vector3 worldDirection)
    {
        NQuaternion rotation = _simulation.Bodies[body].Pose.Orientation;
        return ToSystem(ToEngine(rotation).Inverse.Rotate(worldDirection));
    }

    private NQuaternion ToLocalBasis(BodyHandle body, NVector3 localAxis)
    {
        Vector3 axis = ToEngine(localAxis);
        if (axis.LengthSquared <= Epsilon * Epsilon)
            axis = Vector3.Up;
        else
            axis = axis.Normalized;
        Vector3 helper = MathF.Abs(axis.Y) < 0.999f ? Vector3.Up : Vector3.Right;
        Vector3 perpendicular = Vector3.Cross(axis, helper);
        perpendicular = perpendicular.LengthSquared > Epsilon * Epsilon ? perpendicular.Normalized : Vector3.Right;
        return ToSystemQuaternion(Quaternion.LookRotation(axis, perpendicular));
    }

    private ConstraintHandle Add<TDescription>(BodyHandle a, BodyHandle b, TDescription description)
        where TDescription : unmanaged, ITwoBodyConstraintDescription<TDescription>
    {
        if (a.Value == b.Value)
            throw new ArgumentException("A joint cannot connect a body to itself.");
        return _simulation.Solver.Add(a, b, description);
    }

    public ConstraintHandle[] AddFixedJoint(BodyHandle a, BodyHandle b)
    {
        RigidPose poseA = _simulation.Bodies[a].Pose;
        RigidPose poseB = _simulation.Bodies[b].Pose;
        Weld weld = new()
        {
            LocalOffset = ToLocalOffset(a, ToEngine(poseB.Position)),
            LocalOrientation = ToSystemQuaternion(ToEngine(poseA.Orientation).Inverse * ToEngine(poseB.Orientation)),
            SpringSettings = new SpringSettings(60f, 1f),
        };
        return [Add(a, b, weld)];
    }

    public ConstraintHandle[] AddBallJoint(BodyHandle a, BodyHandle b, Vector3 anchorA, Vector3 anchorB)
    {
        BallSocket socket = new()
        {
            LocalOffsetA = ToLocalOffset(a, anchorA),
            LocalOffsetB = ToLocalOffset(b, anchorB),
            SpringSettings = new SpringSettings(60f, 1f),
        };
        return [Add(a, b, socket)];
    }

    public ConstraintHandle[] AddHingeJoint(BodyHandle a, BodyHandle b, Vector3 anchorA, Vector3 anchorB, Vector3 worldAxis)
    {
        Vector3 axis = worldAxis.LengthSquared > Epsilon * Epsilon ? worldAxis.Normalized : Vector3.Up;
        BallSocket socket = new()
        {
            LocalOffsetA = ToLocalOffset(a, anchorA),
            LocalOffsetB = ToLocalOffset(b, anchorB),
            SpringSettings = new SpringSettings(LinearConstraintFrequency, 1f),
        };
        AngularHinge hinge = new()
        {
            LocalHingeAxisA = ToLocalAxis(a, axis),
            LocalHingeAxisB = ToLocalAxis(b, axis),
            SpringSettings = new SpringSettings(AngularConstraintFrequency, 1f),
        };
        return [Add(a, b, socket), Add(a, b, hinge)];
    }

    public ConstraintHandle[] AddSpringJoint(BodyHandle a, BodyHandle b, Vector3 anchorA, Vector3 anchorB, float targetDistance, float frequency, float dampingRatio)
    {
        Vector3 delta = anchorB - anchorA;
        Vector3 axis = delta.LengthSquared > Epsilon * Epsilon ? delta.Normalized : Vector3.Up;
        LinearAxisServo servo = new()
        {
            LocalOffsetA = ToLocalOffset(a, anchorA),
            LocalOffsetB = ToLocalOffset(b, anchorB),
            LocalPlaneNormal = ToLocalAxis(a, axis),
            TargetOffset = MathF.Max(0f, targetDistance),
            ServoSettings = new ServoSettings(float.MaxValue, 0f, float.MaxValue),
            SpringSettings = new SpringSettings(frequency, Math.Clamp(dampingRatio, 0f, 1f)),
        };
        return [Add(a, b, servo)];
    }

    public ConstraintHandle[] AddCharacterJoint(BodyHandle a, BodyHandle b, Vector3 anchorA, Vector3 anchorB, Vector3 twistAxis, float swingLimitDegrees, float twistLimitDegrees)
    {
        Vector3 axis = twistAxis.LengthSquared > Epsilon * Epsilon ? twistAxis.Normalized : Vector3.Up;
        List<ConstraintHandle> handles = [];
        BallSocket socket = new()
        {
            LocalOffsetA = ToLocalOffset(a, anchorA),
            LocalOffsetB = ToLocalOffset(b, anchorB),
            SpringSettings = new SpringSettings(LinearConstraintFrequency, 1f),
        };
        handles.Add(Add(a, b, socket));
        if (swingLimitDegrees > 0f && swingLimitDegrees < 179.9f)
        {
            SwingLimit swing = new()
            {
                AxisLocalA = ToLocalAxis(a, axis),
                AxisLocalB = ToLocalAxis(b, axis),
                MinimumDot = MathUtil.Clamp(MathF.Cos(swingLimitDegrees * MathF.PI / 180f), -1f, 1f),
                SpringSettings = new SpringSettings(AngularConstraintFrequency, 1f),
            };
            handles.Add(Add(a, b, swing));
        }
        if (twistLimitDegrees > 0f && twistLimitDegrees < 179.9f)
        {
            TwistLimit twist = new()
            {
                LocalBasisA = ToLocalBasis(a, ToLocalAxis(a, axis)),
                LocalBasisB = ToLocalBasis(b, ToLocalAxis(b, axis)),
                MinimumAngle = -twistLimitDegrees * MathF.PI / 180f,
                MaximumAngle = twistLimitDegrees * MathF.PI / 180f,
                SpringSettings = new SpringSettings(AngularConstraintFrequency, 1f),
            };
            handles.Add(Add(a, b, twist));
        }
        return [.. handles];
    }

    public ConstraintHandle[] AddLinearLimit(BodyHandle a, BodyHandle b, Vector3 worldAxis, Vector3 anchorA, Vector3 anchorB, float minimumOffset, float maximumOffset)
    {
        Vector3 axis = worldAxis.LengthSquared > Epsilon * Epsilon ? worldAxis.Normalized : Vector3.Up;
        LinearAxisLimit limit = new()
        {
            LocalOffsetA = ToLocalOffset(a, anchorA),
            LocalOffsetB = ToLocalOffset(b, anchorB),
            LocalAxis = ToLocalAxis(a, axis),
            MinimumOffset = minimumOffset,
            MaximumOffset = maximumOffset,
            SpringSettings = new SpringSettings(60f, 1f),
        };
        return [Add(a, b, limit)];
    }

    public void RemoveStatic(StaticHandle handle)
    {
        TypedIndex shape = _simulation.Statics[handle].Shape;
        _simulation.Statics.Remove(handle);
        _settings.StaticCollisions.Remove(handle);
        _settings.ForgetStaticLayer(handle);
        _simulation.Shapes.RecursivelyRemoveAndDispose(shape, _bufferPool);
    }

    public void SetStaticPose(StaticHandle handle, Vector3 position, Quaternion rotation)
    {
        _simulation.Statics.GetDescription(handle, out StaticDescription description);
        description.Pose = new RigidPose(ToSystem(position), ToSystemQuaternion(rotation));
        _simulation.Statics.ApplyDescription(handle, description);
    }

    public void SetBodyPose(BodyHandle handle, Vector3 position, Quaternion rotation)
    {
        BodyReference body = _simulation.Bodies[handle];
        body.Awake = true;
        body.Pose = new RigidPose(ToSystem(position), ToSystemQuaternion(rotation));
        if (_settings.Bodies.TryGetValue(handle, out PhysicsBodyState? state))
        {
            state.PositionAnchor = position;
            state.RotationAnchor = rotation;
        }
        body.Velocity = default;
        body.UpdateBounds();
    }

    public void SetBodyPosePreservingVelocity(BodyHandle handle, Vector3 position, Quaternion rotation)
    {
        BodyReference body = _simulation.Bodies[handle];
        body.Awake = true;
        body.Pose = new RigidPose(ToSystem(position), ToSystemQuaternion(rotation));
        if (_settings.Bodies.TryGetValue(handle, out PhysicsBodyState? state))
        {
            state.PositionAnchor = position;
            state.RotationAnchor = rotation;
        }
        body.UpdateBounds();
    }

    public void SetBodyAwake(BodyHandle handle, bool awake)
    {
        BodyReference body = _simulation.Bodies[handle];
        body.Awake = awake;
    }

    public bool IsBodyAwake(BodyHandle handle) => _simulation.Bodies[handle].Awake;

    public Vector3 GetBodyPosition(BodyHandle handle) => ToEngine(_simulation.Bodies[handle].Pose.Position);

    public Quaternion GetBodyRotation(BodyHandle handle) => ToEngine(_simulation.Bodies[handle].Pose.Orientation);

    public Vector3 GetBodyLinearVelocity(BodyHandle handle) => ToEngine(_simulation.Bodies[handle].Velocity.Linear);

    public Vector3 GetBodyVelocityAtPoint(BodyHandle handle, Vector3 point)
    {
        BodyReference body = _simulation.Bodies[handle];
        Vector3 position = ToEngine(body.Pose.Position);
        Vector3 angular = ToEngine(body.Velocity.Angular);
        return ToEngine(body.Velocity.Linear) + Vector3.Cross(angular, point - position);
    }

    public Vector3 GetBodyAngularVelocity(BodyHandle handle) => ToEngine(_simulation.Bodies[handle].Velocity.Angular);

    public void SetBodyPosition(BodyHandle handle, Vector3 position)
    {
        SetBodyPose(handle, position, GetBodyRotation(handle));
    }

    public void SetBodyRotation(BodyHandle handle, Quaternion rotation)
    {
        SetBodyPose(handle, GetBodyPosition(handle), rotation);
    }

    public void SetBodyVelocity(BodyHandle handle, Vector3 linearVelocity)
    {
        SetBodyVelocity(handle, linearVelocity, GetBodyAngularVelocity(handle));
    }

    public void SetBodyVelocity(BodyHandle handle, Vector3 linearVelocity, Vector3 angularVelocity)
    {
        BodyReference body = _simulation.Bodies[handle];
        if (_settings.Bodies.TryGetValue(handle, out PhysicsBodyState? state))
        {
            linearVelocity = state.FilterLinear(linearVelocity);
            angularVelocity = state.FilterAngularWorld(angularVelocity, ToEngine(body.Pose.Orientation));
        }
        if (linearVelocity.LengthSquared > 0f || angularVelocity.LengthSquared > 0f)
            body.Awake = true;
        body.Velocity = new BodyVelocity(ToSystem(linearVelocity), ToSystem(angularVelocity));
    }

    public void ApplyImpulse(BodyHandle handle, Vector3 impulse)
    {
        BodyReference body = _simulation.Bodies[handle];
        if (body.LocalInertia.InverseMass <= 0f)
            return;
        body.Awake = true;
        body.ApplyImpulse(ToSystem(impulse), NVector3.Zero);
        EnforceConstraints(handle, _settings.Bodies[handle]);
    }

    public void ApplyImpulseAtPoint(BodyHandle handle, Vector3 impulse, Vector3 point)
    {
        BodyReference body = _simulation.Bodies[handle];
        if (body.LocalInertia.InverseMass <= 0f)
            return;
        body.Awake = true;
        body.ApplyImpulse(ToSystem(impulse), ToSystem(point - GetBodyPosition(handle)));
        EnforceConstraints(handle, _settings.Bodies[handle]);
    }

    public void ApplyAngularImpulse(BodyHandle handle, Vector3 impulse)
    {
        BodyReference body = _simulation.Bodies[handle];
        if (body.LocalInertia.InverseMass <= 0f)
            return;
        body.Awake = true;
        body.ApplyAngularImpulse(ToSystem(impulse));
        EnforceConstraints(handle, _settings.Bodies[handle]);
    }

    public float GetBodyMass(BodyHandle handle)
    {
        float inverseMass = _simulation.Bodies[handle].LocalInertia.InverseMass;
        return inverseMass > 0f ? 1f / inverseMass : 0f;
    }

    public bool RayCast(Vector3 origin, Vector3 direction, float maximumDistance, out PhysicsRayHit hit, BodyHandle? ignore = null, int layerMask = -1)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0f)
            return false;
        NVector3 normalized = ToSystem(direction);
        float length = normalized.Length();
        if (length < Epsilon)
            return false;
        normalized /= length;
        ClosestRayHitHandler handler = new(ignore, _settings, layerMask);
        _simulation.RayCast(ToSystem(origin), normalized, maximumDistance, ref handler);
        if (!handler.Hit)
            return false;
        hit = new PhysicsRayHit(handler.T, ToEngine(handler.Normal));
        return true;
    }

    public bool SweepSphere(Vector3 origin, Vector3 direction, float maximumDistance, float radius, out PhysicsSweepHit hit, BodyHandle? ignore = null, int layerMask = -1, bool includeDynamic = true)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0f || radius <= 0f)
            return false;
        NVector3 normalized = ToSystem(direction);
        float length = normalized.Length();
        if (length < Epsilon)
            return false;
        normalized /= length;
        ClosestSweepHitHandler handler = new(ignore, _settings, layerMask, includeDynamic);
        var pose = new RigidPose(ToSystem(origin), System.Numerics.Quaternion.Identity);
        var velocity = new BodyVelocity(normalized, System.Numerics.Vector3.Zero);
        _simulation.Sweep(new Sphere(radius), in pose, in velocity, maximumDistance, _bufferPool, ref handler);
        if (!handler.Hit)
            return false;
        hit = new PhysicsSweepHit(handler.T, ToEngine(handler.Normal), ToEngine(handler.Position), handler.StartedIntersecting);
        return true;
    }

    public bool SweepCapsule(
        Vector3 origin,
        Quaternion rotation,
        Vector3 direction,
        float maximumDistance,
        float radius,
        float length,
        out PhysicsSweepHit hit,
        BodyHandle? ignore = null,
        int layerMask = -1,
        bool includeDynamic = true)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0f || radius <= 0f)
            return false;
        NVector3 normalized = ToSystem(direction);
        float directionLength = normalized.Length();
        if (directionLength < Epsilon)
            return false;
        normalized /= directionLength;
        ClosestSweepHitHandler handler = new(ignore, _settings, layerMask, includeDynamic);
        var pose = new RigidPose(ToSystem(origin), ToSystemQuaternion(rotation));
        var velocity = new BodyVelocity(normalized, System.Numerics.Vector3.Zero);
        _simulation.Sweep(new Capsule(radius, MathF.Max(0f, length)), in pose, in velocity, maximumDistance, _bufferPool, ref handler, 0.0001f, 0.0001f, 32);
        if (!handler.Hit)
            return false;
        hit = new PhysicsSweepHit(handler.T, ToEngine(handler.Normal), ToEngine(handler.Position), handler.StartedIntersecting);
        return true;
    }

    public bool SweepSphereForSupport(
        Vector3 origin,
        Vector3 direction,
        float maximumDistance,
        float radius,
        Vector3 supportDirection,
        float minimumSupportDot,
        out PhysicsSweepHit hit,
        BodyHandle? ignore = null,
        int layerMask = -1,
        bool includeDynamic = true)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0f || radius <= 0f)
            return false;

        NVector3 normalized = ToSystem(direction);
        float directionLength = normalized.Length();
        NVector3 support = ToSystem(supportDirection);
        float supportLength = support.Length();
        if (directionLength < Epsilon || supportLength < Epsilon)
            return false;

        normalized /= directionLength;
        support /= supportLength;

        SupportSweepHitHandler handler = new(ignore, _settings, layerMask, includeDynamic, support, minimumSupportDot);
        var pose = new RigidPose(ToSystem(origin), System.Numerics.Quaternion.Identity);
        var velocity = new BodyVelocity(normalized, System.Numerics.Vector3.Zero);
        _simulation.Sweep(new Sphere(radius), in pose, in velocity, maximumDistance, _bufferPool, ref handler);

        if (handler.Hit)
        {
            hit = new PhysicsSweepHit(handler.T, ToEngine(handler.Normal), ToEngine(handler.Position));
            return true;
        }

        if (handler.StartedIntersecting)
        {
            hit = new PhysicsSweepHit(0f, Vector3.Zero, Vector3.Zero, StartedIntersecting: true);
            return true;
        }

        return false;
    }

    public RigidbodySettings GetBodySettings(BodyHandle handle) => _settings.Bodies[handle].Settings;

    public void ConfigureBody(BodyHandle handle, RigidbodySettings settings, bool force = false)
    {
        settings.Validate();
        PhysicsBodyState state = _settings.Bodies[handle];
        if (!force && state.Settings == settings)
            return;
        BodyReference body = _simulation.Bodies[handle];
        if (state.Settings.Constraints != settings.Constraints)
        {
            state.PositionAnchor = ToEngine(body.Pose.Position);
            state.RotationAnchor = ToEngine(body.Pose.Orientation);
        }
        state.Settings = settings;
        BodyInertia inertia = state.Inertia;
        if ((settings.Constraints & RigidbodyConstraints.FreezeRotationX) != 0)
        {
            inertia.InverseInertiaTensor.XX = 0f;
            inertia.InverseInertiaTensor.YX = 0f;
            inertia.InverseInertiaTensor.ZX = 0f;
        }
        if ((settings.Constraints & RigidbodyConstraints.FreezeRotationY) != 0)
        {
            inertia.InverseInertiaTensor.YY = 0f;
            inertia.InverseInertiaTensor.YX = 0f;
            inertia.InverseInertiaTensor.ZY = 0f;
        }
        if ((settings.Constraints & RigidbodyConstraints.FreezeRotationZ) != 0)
        {
            inertia.InverseInertiaTensor.ZZ = 0f;
            inertia.InverseInertiaTensor.ZX = 0f;
            inertia.InverseInertiaTensor.ZY = 0f;
        }
        body.SetLocalInertia(inertia);
        body.GetDescription(out BodyDescription description);
        description.Collidable.Continuity = settings.CollisionDetection switch
        {
            RigidbodyCollisionDetection.Continuous => ContinuousDetection.Continuous(1e-3f, 1e-2f),
            RigidbodyCollisionDetection.Discrete => ContinuousDetection.Discrete,
            _ => ContinuousDetection.Passive,
        };
        description.Collidable.MaximumSpeculativeMargin = settings.CollisionDetection == RigidbodyCollisionDetection.Continuous
            ? 0.1f
            : float.MaxValue;
        body.ApplyDescription(description);
        body.Awake = true;
        EnforceConstraints(handle, state);
    }

    public void SetBodyMass(BodyHandle handle, float mass)
    {
        if (!float.IsFinite(mass) || mass <= 0f)
            throw new ArgumentOutOfRangeException(nameof(mass));
        PhysicsBodyState state = _settings.Bodies[handle];
        if (state.Inertia.InverseMass <= 0f)
            return;
        float scale = (1f / mass) / state.Inertia.InverseMass;
        state.Inertia.InverseMass = 1f / mass;
        state.Inertia.InverseInertiaTensor.XX *= scale;
        state.Inertia.InverseInertiaTensor.YX *= scale;
        state.Inertia.InverseInertiaTensor.YY *= scale;
        state.Inertia.InverseInertiaTensor.ZX *= scale;
        state.Inertia.InverseInertiaTensor.ZY *= scale;
        state.Inertia.InverseInertiaTensor.ZZ *= scale;
        ConfigureBody(handle, state.Settings, true);
    }

    public void SetStaticCollisionEnabled(StaticHandle handle, bool enabled)
    {
        bool wasEnabled = !_settings.StaticCollisions.TryGetValue(handle, out bool previous) || previous;
        if (wasEnabled == enabled)
            return;
        _settings.StaticCollisions[handle] = enabled;
        _simulation.Statics.GetDescription(handle, out StaticDescription description);
        _simulation.Statics.ApplyDescription(handle, description);
    }

    public void Step(float deltaTime)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0f)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        foreach ((BodyHandle handle, PhysicsBodyState state) in _settings.Bodies)
            if (state.Settings.Constraints != RigidbodyConstraints.None)
                EnforceConstraints(handle, state);
        _simulation.Timestep(deltaTime);
        foreach ((BodyHandle handle, PhysicsBodyState state) in _settings.Bodies)
            if (state.Settings.Constraints != RigidbodyConstraints.None)
                EnforceConstraints(handle, state);
    }

    private void EnforceConstraints(BodyHandle handle, PhysicsBodyState state)
    {
        BodyReference body = _simulation.Bodies[handle];
        RigidbodyConstraints constraints = state.Settings.Constraints;
        Vector3 position = ToEngine(body.Pose.Position);
        Quaternion rotation = ToEngine(body.Pose.Orientation);
        if ((constraints & RigidbodyConstraints.FreezePositionX) != 0)
            position.X = state.PositionAnchor.X;
        if ((constraints & RigidbodyConstraints.FreezePositionY) != 0)
            position.Y = state.PositionAnchor.Y;
        if ((constraints & RigidbodyConstraints.FreezePositionZ) != 0)
            position.Z = state.PositionAnchor.Z;
        if ((constraints & RigidbodyConstraints.FreezeRotation) == RigidbodyConstraints.FreezeRotation)
            rotation = state.RotationAnchor;
        else if ((constraints & RigidbodyConstraints.FreezeRotation) != 0)
        {
            Quaternion delta = state.RotationAnchor.Inverse * rotation;
            if (delta.W < 0f)
                delta = -delta;
            Vector3 vector = state.FilterAngular(new Vector3(delta.X, delta.Y, delta.Z));
            delta = new Quaternion(vector.X, vector.Y, vector.Z, delta.W).Normalized;
            rotation = state.RotationAnchor * delta;
        }
        bool poseChanged = position != ToEngine(body.Pose.Position) || rotation != ToEngine(body.Pose.Orientation);
        body.Pose = new RigidPose(ToSystem(position), ToSystemQuaternion(rotation));
        body.Velocity.Linear = ToSystem(state.FilterLinear(ToEngine(body.Velocity.Linear)));
        body.Velocity.Angular = ToSystem(state.FilterAngularWorld(ToEngine(body.Velocity.Angular), rotation));
        if (poseChanged)
            body.UpdateBounds();
    }

    private sealed class ClosestRayHitHandler(BodyHandle? ignore, PhysicsBodySettings settings, int layerMask) : IRayHitHandler
    {
        public bool Hit;
        public float T = float.MaxValue;
        public NVector3 Normal;

        public bool AllowTest(CollidableReference collidable) =>
            settings.AllowsCollision(collidable) && (!ignore.HasValue || !(collidable.Mobility != CollidableMobility.Static && collidable.BodyHandle == ignore.Value));

        public bool AllowTest(CollidableReference collidable, int child) =>
            layerMask == -1 || (layerMask & (1 << settings.LayerOfCollidable(collidable, child))) != 0;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in NVector3 normal, CollidableReference collidable, int childIndex)
        {
            if (t >= T || !AllowTest(collidable, childIndex))
                return;
            T = t;
            Normal = normal;
            Hit = true;
            maximumT = t;
        }
    }

    private sealed class SupportSweepHitHandler(
        BodyHandle? ignore,
        PhysicsBodySettings settings,
        int layerMask,
        bool includeDynamic,
        NVector3 supportDirection,
        float minimumSupportDot) : ISweepHitHandler
    {
        public bool Hit;
        public bool StartedIntersecting;
        public float T = float.MaxValue;
        public NVector3 Normal;
        public NVector3 Position;

        public bool AllowTest(CollidableReference collidable) =>
            settings.AllowsCollision(collidable)
            && (includeDynamic || collidable.Mobility == CollidableMobility.Static)
            && (layerMask == -1 || (layerMask & (1 << settings.LayerOfCollidable(collidable))) != 0)
            && (!ignore.HasValue || !(collidable.Mobility != CollidableMobility.Static && collidable.BodyHandle == ignore.Value));

        public bool AllowTest(CollidableReference collidable, int child) =>
            settings.AllowsCollision(collidable)
            && (includeDynamic || collidable.Mobility == CollidableMobility.Static)
            && (layerMask == -1 || (layerMask & (1 << settings.LayerOfCollidable(collidable, child))) != 0)
            && (!ignore.HasValue || !(collidable.Mobility != CollidableMobility.Static && collidable.BodyHandle == ignore.Value));

        public void OnHit(ref float maximumT, float t, in NVector3 hitLocation, in NVector3 hitNormal, CollidableReference collidable)
        {
            if (NVector3.Dot(hitNormal, supportDirection) < minimumSupportDot || t >= T)
                return;

            T = t;
            Normal = hitNormal;
            Position = hitLocation;
            Hit = true;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            StartedIntersecting = true;
        }
    }

    private sealed class ClosestSweepHitHandler(BodyHandle? ignore, PhysicsBodySettings settings, int layerMask, bool includeDynamic) : ISweepHitHandler
    {
        public bool Hit;
        public bool StartedIntersecting;
        public float T = float.MaxValue;
        public NVector3 Normal;
        public NVector3 Position;

        public bool AllowTest(CollidableReference collidable) =>
            settings.AllowsCollision(collidable)
            && (includeDynamic || collidable.Mobility == CollidableMobility.Static)
            && (layerMask == -1 || (layerMask & (1 << settings.LayerOfCollidable(collidable))) != 0)
            && (!ignore.HasValue || !(collidable.Mobility != CollidableMobility.Static && collidable.BodyHandle == ignore.Value));

        public bool AllowTest(CollidableReference collidable, int child) =>
            settings.AllowsCollision(collidable)
            && (includeDynamic || collidable.Mobility == CollidableMobility.Static)
            && (layerMask == -1 || (layerMask & (1 << settings.LayerOfCollidable(collidable, child))) != 0)
            && (!ignore.HasValue || !(collidable.Mobility != CollidableMobility.Static && collidable.BodyHandle == ignore.Value));

        public void OnHit(ref float maximumT, float t, in NVector3 hitLocation, in NVector3 hitNormal, CollidableReference collidable)
        {
            if (t >= T)
                return;
            T = t;
            Normal = hitNormal;
            Position = hitLocation;
            Hit = true;
            maximumT = t;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            Hit = true;
            StartedIntersecting = true;
            T = 0f;
        }
    }

    private static NVector3 ToSystem(Vector3 value) => new(value.X, value.Y, value.Z);

    private static NQuaternion ToSystemQuaternion(Quaternion value) => new(value.X, value.Y, value.Z, value.W);

    private static Vector3 ToEngine(NVector3 value) => new(value.X, value.Y, value.Z);

    private static Quaternion ToEngine(NQuaternion value) => new(value.X, value.Y, value.Z, value.W);

    public void Dispose()
    {
        _dispatcher.Dispose();
        if (_disposed)
            return;
        _disposed = true;
        _simulation.Dispose();
        _bufferPool.Clear();
    }
}
